namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Lightweight in-process Windows SAPI multi-persona voice controller for standalone (<c>se2pl.dev</c>) play
/// when the external WPF Control Panel is not connected. Speaks Male Wave Announcer cues with the best
/// installed male voice (e.g. David/Mark/George) and Valkyrie-1 / Athena SWAT &amp; ship-AI cues with the best
/// installed female voice (e.g. Zira/Susan/Hazel) on a single dedicated STA background thread — zero child
/// processes, zero extra NuGet packages, and safely no-ops on Linux.
/// </summary>
internal sealed class StandaloneAnnouncerVoiceController : IDisposable
{
    private const int MaxQueuedLines = 8;
    private const int SvsFlagsDefault = 0;

    private static readonly string[] PreferredMaleVoiceHints =
    [
        "Mark",
        "George",
        "David",
        "Richard",
        "Sean",
        "James",
        "Ryan",
        "Guy"
    ];

    private static readonly string[] PreferredFemaleVoiceHints =
    [
        "Zira",
        "Susan",
        "Hazel",
        "Eva",
        "Catherine",
        "Linda",
        "Aria",
        "Jenny"
    ];

    private readonly BlockingCollection<QueuedSpeechLine> _queue = new(MaxQueuedLines);
    private readonly object _workerGate = new();
    private Thread? _staThread;
    private int _disposed;

    public void EnqueueSpeak(string? text, TacticalVoicePersona persona = TacticalVoicePersona.WarAnnouncerMale)
    {
        if (!OperatingSystem.IsWindows() || Volatile.Read(ref _disposed) != 0 || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var disableFlag = Environment.GetEnvironmentVariable("SE2_COMBAT_DIRECTOR_DISABLE_STANDALONE_VOICE");
        if (string.Equals(disableFlag, "1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(disableFlag, "true", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var clean = text.Trim();
        if (clean.Length > 240)
        {
            clean = clean[..240];
        }

        EnsureWorkerStarted();

        var item = new QueuedSpeechLine(clean, persona);
        try
        {
            // Keep tactical callouts fresh: if the queue is full, drop the oldest waiting line first.
            if (!_queue.TryAdd(item))
            {
                _queue.TryTake(out _);
                _queue.TryAdd(item);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _queue.CompleteAdding();
        }
        catch
        {
        }

        Thread? worker;
        lock (_workerGate)
        {
            worker = _staThread;
        }

        var workerExited = true;
        if (worker is not null)
        {
            try
            {
                workerExited = worker.Join(millisecondsTimeout: 600);
            }
            catch
            {
                workerExited = false;
            }
        }

        if (workerExited)
        {
            DisposeQueueSafe();
        }
    }

    [SupportedOSPlatform("windows")]
    private void EnsureWorkerStarted()
    {
        lock (_workerGate)
        {
            if (Volatile.Read(ref _disposed) != 0 || _staThread is not null)
            {
                return;
            }

            var thread = new Thread(RunStaVoiceLoop)
            {
                Name = "SE2CD-StandaloneVoice-STA",
                IsBackground = true
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            _staThread = thread;
        }
    }

    [SupportedOSPlatform("windows")]
    private void RunStaVoiceLoop()
    {
        object? spVoice = null;
        object? maleToken = null;
        object? femaleToken = null;
        try
        {
            var voiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (voiceType is null)
            {
                BridgeDiagnosticsLogger.Info("Announcer", "SAPI.SpVoice unavailable; standalone mode will use on-screen HUD banners only.");
                return;
            }

            spVoice = Activator.CreateInstance(voiceType);
            if (spVoice is null)
            {
                return;
            }

            (maleToken, femaleToken) = DiscoverBestMaleAndFemaleTokens(spVoice);
            TrySetComProperty(spVoice, "Volume", 95);

            foreach (var item in _queue.GetConsumingEnumerable())
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    break;
                }

                try
                {
                    var useFemale = item.Persona is TacticalVoicePersona.ValkyrieFemaleSwat
                        or TacticalVoicePersona.AthenaShipAi
                        or TacticalVoicePersona.ArtemisOverwatch;
                    var chosenToken = useFemale ? (femaleToken ?? maleToken) : (maleToken ?? femaleToken);
                    if (chosenToken is not null)
                    {
                        TrySetComProperty(spVoice, "Voice", chosenToken);
                    }

                    // Crisp SWAT cadence for Valkyrie-1 / Reaper-2; steady broadcaster rate for Male Announcer.
                    var rate = item.Persona is TacticalVoicePersona.ValkyrieFemaleSwat or TacticalVoicePersona.ReaperMaleSwat ? 2 : 1;
                    TrySetComProperty(spVoice, "Rate", rate);

                    spVoice.GetType().InvokeMember(
                        "Speak",
                        BindingFlags.InvokeMethod,
                        binder: null,
                        target: spVoice,
                        args: [item.Text, SvsFlagsDefault]);
                }
                catch (Exception ex)
                {
                    BridgeDiagnosticsLogger.Warn("Announcer", "Standalone SAPI Speak failed.", ex);
                }
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Announcer", "Standalone voice STA worker stopped.", ex);
        }
        finally
        {
            ReleaseComObjectSafe(maleToken);
            ReleaseComObjectSafe(femaleToken);
            ReleaseComObjectSafe(spVoice);
            if (Volatile.Read(ref _disposed) != 0)
            {
                DisposeQueueSafe();
            }
        }
    }

    private void DisposeQueueSafe()
    {
        try
        {
            _queue.Dispose();
        }
        catch
        {
        }
    }

    [SupportedOSPlatform("windows")]
    private static (object? MaleToken, object? FemaleToken) DiscoverBestMaleAndFemaleTokens(object spVoice)
    {
        object? tokens = null;
        object? bestMale = null;
        object? bestFemale = null;
        var bestMaleScore = int.MinValue;
        var bestFemaleScore = int.MinValue;
        string? maleName = null;
        string? femaleName = null;

        try
        {
            tokens = spVoice.GetType().InvokeMember(
                "GetVoices",
                BindingFlags.InvokeMethod,
                binder: null,
                target: spVoice,
                args: ["", ""]);
            if (tokens is null)
            {
                return (null, null);
            }

            var countObj = tokens.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, tokens, null);
            var count = countObj is int c ? c : 0;

            for (var i = 0; i < count; i++)
            {
                object? token = null;
                try
                {
                    token = tokens.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, tokens, [i]);
                    if (token is null)
                    {
                        continue;
                    }

                    var desc = token.GetType().InvokeMember("GetDescription", BindingFlags.InvokeMethod, null, token, [0]) as string ?? string.Empty;
                    var gender = TryGetTokenAttribute(token, "Gender");
                    var maleScore = ScoreVoice(desc, gender, preferFemale: false);
                    var femaleScore = ScoreVoice(desc, gender, preferFemale: true);

                    var keptForMale = false;
                    if (maleScore > bestMaleScore)
                    {
                        if (!ReferenceEquals(bestMale, bestFemale))
                        {
                            ReleaseComObjectSafe(bestMale);
                        }

                        bestMale = token;
                        bestMaleScore = maleScore;
                        maleName = desc;
                        keptForMale = true;
                    }

                    var keptForFemale = false;
                    if (femaleScore > bestFemaleScore)
                    {
                        if (!ReferenceEquals(bestFemale, bestMale))
                        {
                            ReleaseComObjectSafe(bestFemale);
                        }

                        bestFemale = token;
                        bestFemaleScore = femaleScore;
                        femaleName = desc;
                        keptForFemale = true;
                    }

                    if (keptForMale || keptForFemale)
                    {
                        token = null;
                    }
                }
                finally
                {
                    ReleaseComObjectSafe(token);
                }
            }

            BridgeDiagnosticsLogger.Info(
                "Announcer",
                $"Standalone voices ready — Male: '{maleName ?? "Default"}', Female (Valkyrie-1): '{femaleName ?? "Default"}'.");
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Announcer", "Could not enumerate SAPI voices; using Windows default voice.", ex);
        }
        finally
        {
            ReleaseComObjectSafe(tokens);
        }

        return (bestMale, bestFemale);
    }

    [SupportedOSPlatform("windows")]
    private static string TryGetTokenAttribute(object token, string attrName)
    {
        try
        {
            return token.GetType().InvokeMember("GetAttribute", BindingFlags.InvokeMethod, null, token, [attrName]) as string
                   ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static int ScoreVoice(string description, string gender, bool preferFemale)
    {
        var score = 0;
        var targetGender = preferFemale ? "Female" : "Male";
        var otherGender = preferFemale ? "Male" : "Female";

        if (gender.Equals(targetGender, StringComparison.OrdinalIgnoreCase))
        {
            score += 60;
        }
        else if (gender.Equals(otherGender, StringComparison.OrdinalIgnoreCase))
        {
            score -= 60;
        }

        var preferredHints = preferFemale ? PreferredFemaleVoiceHints : PreferredMaleVoiceHints;
        var oppositeHints = preferFemale ? PreferredMaleVoiceHints : PreferredFemaleVoiceHints;

        for (var i = 0; i < preferredHints.Length; i++)
        {
            if (description.Contains(preferredHints[i], StringComparison.OrdinalIgnoreCase))
            {
                score += 100 - (i * 5);
                break;
            }
        }

        for (var i = 0; i < oppositeHints.Length; i++)
        {
            if (description.Contains(oppositeHints[i], StringComparison.OrdinalIgnoreCase))
            {
                score -= 80;
                break;
            }
        }

        return score;
    }

    [SupportedOSPlatform("windows")]
    private static void TrySetComProperty(object target, string propertyName, object value)
    {
        try
        {
            target.GetType().InvokeMember(propertyName, BindingFlags.SetProperty, null, target, [value]);
        }
        catch
        {
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReleaseComObjectSafe(object? comObj)
    {
        if (comObj is not null && Marshal.IsComObject(comObj))
        {
            try
            {
                Marshal.ReleaseComObject(comObj);
            }
            catch
            {
            }
        }
    }

    private sealed record QueuedSpeechLine(string Text, TacticalVoicePersona Persona);
}
