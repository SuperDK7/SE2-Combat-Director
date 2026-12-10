using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// Metadata for an installed Windows OneCore or SAPI5 voice discovered on the local machine.
/// </summary>
public sealed record InstalledVoiceSummary(
    string Name,
    string RegistryPath,
    bool IsFemale,
    bool IsOneCore,
    string Culture);

/// <summary>
/// Result of synthesizing a tactical voice line before radio DSP post-processing.
/// </summary>
public sealed record SynthesizedSpeechResult(
    byte[] WavBytes,
    string VoiceName,
    bool HasDistinctPersonaVoice);

/// <summary>
/// Abstraction for in-process tactical speech synthesis (SOLID / DI).
/// Eliminates external <c>powershell.exe</c> subprocesses and unlocks modern Windows 10/11 OneCore voices.
/// </summary>
public interface ITacticalSpeechSynthesizer : IDisposable
{
    IReadOnlyList<InstalledVoiceSummary> DiscoveredVoices { get; }

    string BuildPersonaVoiceMappingSummary();

    Task<SynthesizedSpeechResult?> SynthesizeWavAsync(
        string text,
        TacticalVoicePersona persona,
        CancellationToken cancellationToken = default,
        bool useBriskDemoCadence = false);
}

/// <summary>
/// No-op speech synthesizer for <c>--smoke-test</c> runs and deterministic unit tests.
/// </summary>
public sealed class NullTacticalSpeechSynthesizer : ITacticalSpeechSynthesizer
{
    public static NullTacticalSpeechSynthesizer Instance { get; } = new();

    public IReadOnlyList<InstalledVoiceSummary> DiscoveredVoices { get; } = [];

    public string BuildPersonaVoiceMappingSummary() => "Disabled (Test/Smoke)";

    public Task<SynthesizedSpeechResult?> SynthesizeWavAsync(
        string text,
        TacticalVoicePersona persona,
        CancellationToken cancellationToken = default,
        bool useBriskDemoCadence = false) =>
        Task.FromResult<SynthesizedSpeechResult?>(null);

    public void Dispose()
    {
    }
}

/// <summary>
/// In-process Windows 10/11 OneCore + SAPI5 speech synthesizer running on a dedicated background STA thread.
/// Discovers modern <c>Speech_OneCore</c> voices (<c>Zira</c>, <c>Susan</c>, <c>Hazel</c>, <c>Mark</c>, <c>George</c>, <c>David</c>, etc.)
/// and synthesizes <c>44,100 Hz</c> 16-bit PCM directly into memory via COM (<c>SAFT44kHz16BitMono</c>) with zero child processes
/// and zero external NuGet dependencies.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsOneCoreSpeechSynthesizer : ITacticalSpeechSynthesizer
{
    private const int Saft44kHz16BitMono = 34;
    private const int SvsFlagsDefault = 0;
    private const string OneCoreTokensSubKey = @"SOFTWARE\Microsoft\Speech_OneCore\Voices\Tokens";
    private const string LegacySapiTokensSubKey = @"SOFTWARE\Microsoft\Speech\Voices\Tokens";

    private readonly IReadOnlyList<InstalledVoiceSummary> _allVoices;
    private readonly IReadOnlyList<InstalledVoiceSummary> _femaleVoices;
    private readonly IReadOnlyList<InstalledVoiceSummary> _maleVoices;
    private readonly Dictionary<TacticalVoicePersona, PersonaVoiceBinding> _personaBindings;
    private readonly BlockingCollection<SpeechWorkItem> _workQueue = new(boundedCapacity: 16);
    private readonly object _workerStartGate = new();
    private Thread? _staThread;
    private int _disposed;
    private int _workQueueDisposed;

    public WindowsOneCoreSpeechSynthesizer()
    {
        _allVoices = DiscoverInstalledVoices();
        _femaleVoices = OrderFemaleVoices(_allVoices);
        _maleVoices = OrderMaleVoices(_allVoices);
        _personaBindings = BuildPersonaBindings(_femaleVoices, _maleVoices, _allVoices);
    }

    public IReadOnlyList<InstalledVoiceSummary> DiscoveredVoices => _allVoices;

    public string BuildPersonaVoiceMappingSummary()
    {
        if (_allVoices.Count == 0)
        {
            return "No Windows Speech voices detected (using tactical alert chimes).";
        }

        string FormatVoice(TacticalVoicePersona persona) =>
            _personaBindings.TryGetValue(persona, out var b)
                ? ShortVoiceLabel(b.Voice.Name, b.Voice.IsOneCore)
                : "Default";

        return $"44.1 kHz Voices — Athena: {FormatVoice(TacticalVoicePersona.AthenaShipAi)} · " +
               $"Valkyrie-1: {FormatVoice(TacticalVoicePersona.ValkyrieFemaleSwat)} · " +
               $"Artemis: {FormatVoice(TacticalVoicePersona.ArtemisOverwatch)} · " +
               $"Reaper-2: {FormatVoice(TacticalVoicePersona.ReaperMaleSwat)} · " +
               $"Announcer: {FormatVoice(TacticalVoicePersona.WarAnnouncerMale)}";
    }

    public Task<SynthesizedSpeechResult?> SynthesizeWavAsync(
        string text,
        TacticalVoicePersona persona,
        CancellationToken cancellationToken = default,
        bool useBriskDemoCadence = false)
    {
        if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrWhiteSpace(text) || _allVoices.Count == 0)
        {
            return Task.FromResult<SynthesizedSpeechResult?>(null);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var clean = text.Trim();
        if (clean.Length > 200)
        {
            clean = clean[..200];
        }

        var tcs = new TaskCompletionSource<SynthesizedSpeechResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var item = new SpeechWorkItem(clean, persona, useBriskDemoCadence, cancellationToken, tcs);

        if (!EnsureStaWorkerStarted())
        {
            return Task.FromResult<SynthesizedSpeechResult?>(null);
        }

        try
        {
            if (!_workQueue.TryAdd(item))
            {
                return Task.FromResult<SynthesizedSpeechResult?>(null);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            return Task.FromResult<SynthesizedSpeechResult?>(null);
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            DrainQueueOnUnavailable();
        }

        return tcs.Task;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _workQueue.CompleteAdding();
        }
        catch
        {
        }

        DrainQueueOnUnavailable();

        Thread? thread;
        lock (_workerStartGate)
        {
            thread = _staThread;
        }

        var joined = thread is null;
        if (thread is not null)
        {
            try
            {
                joined = thread.Join(millisecondsTimeout: 1000);
            }
            catch
            {
            }
        }

        if (joined)
        {
            DisposeWorkQueueOnce();
        }
    }

    private bool EnsureStaWorkerStarted()
    {
        if (Volatile.Read(ref _disposed) != 0 || _allVoices.Count == 0)
        {
            return false;
        }

        lock (_workerStartGate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            if (_staThread is null)
            {
                var thread = new Thread(RunStaComLoop)
                {
                    Name = "SE2CD-OneCoreSpeech-STA",
                    IsBackground = true
                };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                _staThread = thread;
            }

            return true;
        }
    }

    private void DisposeWorkQueueOnce()
    {
        if (Interlocked.Exchange(ref _workQueueDisposed, 1) != 0)
        {
            return;
        }

        try
        {
            _workQueue.Dispose();
        }
        catch
        {
        }
    }

    public static IReadOnlyList<InstalledVoiceSummary> DiscoverInstalledVoices()
    {
        var results = new List<InstalledVoiceSummary>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Prefer modern Windows 10/11 OneCore voices first, then fall back to classic SAPI5 tokens.
        ReadVoicesFromHive(OneCoreTokensSubKey, isOneCore: true, results, seenNames);
        ReadVoicesFromHive(LegacySapiTokensSubKey, isOneCore: false, results, seenNames);

        return results;
    }

    private static void ReadVoicesFromHive(
        string subKeyPath,
        bool isOneCore,
        List<InstalledVoiceSummary> destination,
        HashSet<string> seenNames)
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(subKeyPath, writable: false);
            if (root is null)
            {
                return;
            }

            foreach (var childName in root.GetSubKeyNames().OrderBy(static n => n, StringComparer.OrdinalIgnoreCase))
            {
                using var tokenKey = root.OpenSubKey(childName, writable: false);
                if (tokenKey is null)
                {
                    continue;
                }

                using var attrKey = tokenKey.OpenSubKey("Attributes", writable: false);
                var rawName = (attrKey?.GetValue("Name") as string)?.Trim();
                var description = (tokenKey.GetValue(string.Empty) as string)?.Trim();
                var displayName = !string.IsNullOrWhiteSpace(rawName)
                    ? rawName
                    : (!string.IsNullOrWhiteSpace(description) ? description : childName);

                if (!seenNames.Add(displayName))
                {
                    continue;
                }

                var genderRaw = (attrKey?.GetValue("Gender") as string)?.Trim() ?? string.Empty;
                var isFemale = genderRaw.Equals("Female", StringComparison.OrdinalIgnoreCase) ||
                               displayName.Contains("Zira", StringComparison.OrdinalIgnoreCase) ||
                               displayName.Contains("Susan", StringComparison.OrdinalIgnoreCase) ||
                               displayName.Contains("Hazel", StringComparison.OrdinalIgnoreCase) ||
                               displayName.Contains("Eva", StringComparison.OrdinalIgnoreCase) ||
                               displayName.Contains("Catherine", StringComparison.OrdinalIgnoreCase);

                var langHex = (attrKey?.GetValue("Language") as string)?.Trim() ?? "409";
                var culture = ResolveCultureTag(langHex, childName);
                var fullRegistryPath = $@"HKEY_LOCAL_MACHINE\{subKeyPath}\{childName}";

                destination.Add(new InstalledVoiceSummary(
                    Name: displayName,
                    RegistryPath: fullRegistryPath,
                    IsFemale: isFemale,
                    IsOneCore: isOneCore,
                    Culture: culture));
            }
        }
        catch
        {
        }
    }

    private static List<InstalledVoiceSummary> OrderFemaleVoices(IReadOnlyList<InstalledVoiceSummary> all) =>
        all.Where(static v => v.IsFemale)
           .OrderByDescending(static v => v.IsOneCore)
           .ThenBy(static v => GetPreferredFemaleRank(v.Name))
           .ThenBy(static v => v.Name, StringComparer.OrdinalIgnoreCase)
           .ToList();

    private static List<InstalledVoiceSummary> OrderMaleVoices(IReadOnlyList<InstalledVoiceSummary> all) =>
        all.Where(static v => !v.IsFemale)
           .OrderByDescending(static v => v.IsOneCore)
           .ThenBy(static v => GetPreferredMaleRank(v.Name))
           .ThenBy(static v => v.Name, StringComparer.OrdinalIgnoreCase)
           .ToList();

    private static int GetPreferredFemaleRank(string name)
    {
        // Slot 0 (Athena): crisp US AI voice (Eva / Aria / Zira)
        // Slot 1 (Valkyrie-1 SWAT): distinct operator voice (Susan / Catherine)
        // Slot 2 (Artemis Overwatch): composed command contralto (Hazel)
        if (name.Contains("Eva", StringComparison.OrdinalIgnoreCase)) return 0;
        if (name.Contains("Zira", StringComparison.OrdinalIgnoreCase)) return 1;
        if (name.Contains("Susan", StringComparison.OrdinalIgnoreCase)) return 2;
        if (name.Contains("Catherine", StringComparison.OrdinalIgnoreCase)) return 3;
        if (name.Contains("Hazel", StringComparison.OrdinalIgnoreCase)) return 4;
        return 5;
    }

    private static int GetPreferredMaleRank(string name)
    {
        // Microsoft Mark & David (OneCore) provide the clearest commanding baritone delivery; George follows as UK fallback.
        if (name.Contains("Mark", StringComparison.OrdinalIgnoreCase)) return 0;
        if (name.Contains("David", StringComparison.OrdinalIgnoreCase)) return 1;
        if (name.Contains("George", StringComparison.OrdinalIgnoreCase)) return 2;
        return 3;
    }

    private static Dictionary<TacticalVoicePersona, PersonaVoiceBinding> BuildPersonaBindings(
        IReadOnlyList<InstalledVoiceSummary> females,
        IReadOnlyList<InstalledVoiceSummary> males,
        IReadOnlyList<InstalledVoiceSummary> all)
    {
        var map = new Dictionary<TacticalVoicePersona, PersonaVoiceBinding>();
        if (all.Count == 0)
        {
            return map;
        }

        var fallback = females.FirstOrDefault() ?? all[0];
        var athenaVoice = females.Count >= 1 ? females[0] : fallback;
        var valkyrieVoice = females.Count >= 2 ? females[1] : athenaVoice;
        var artemisVoice = females.Count >= 3 ? females[2] : (females.Count >= 2 ? females[1] : athenaVoice);
        var reaperVoice = males.Count >= 1 ? males[0] : fallback;

        map[TacticalVoicePersona.AthenaShipAi] = new PersonaVoiceBinding(
            athenaVoice,
            Rate: 1,
            HasDistinctActor: true);
        map[TacticalVoicePersona.ValkyrieFemaleSwat] = new PersonaVoiceBinding(
            valkyrieVoice,
            Rate: 2,
            HasDistinctActor: !string.Equals(valkyrieVoice.RegistryPath, athenaVoice.RegistryPath, StringComparison.OrdinalIgnoreCase));
        map[TacticalVoicePersona.ArtemisOverwatch] = new PersonaVoiceBinding(
            artemisVoice,
            Rate: 0,
            HasDistinctActor: !string.Equals(artemisVoice.RegistryPath, athenaVoice.RegistryPath, StringComparison.OrdinalIgnoreCase) &&
                              !string.Equals(artemisVoice.RegistryPath, valkyrieVoice.RegistryPath, StringComparison.OrdinalIgnoreCase));
        map[TacticalVoicePersona.ReaperMaleSwat] = new PersonaVoiceBinding(
            reaperVoice,
            Rate: 1,
            HasDistinctActor: !reaperVoice.IsFemale);
        map[TacticalVoicePersona.WarAnnouncerMale] = new PersonaVoiceBinding(
            reaperVoice,
            Rate: 1,
            HasDistinctActor: !reaperVoice.IsFemale);

        return map;
    }

    private void RunStaComLoop()
    {
        object? spVoice = null;
        var tokenCache = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                DrainQueueOnUnavailable();
                return;
            }

            var voiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
            var tokenType = Type.GetTypeFromProgID("SAPI.SpObjectToken");
            var streamType = Type.GetTypeFromProgID("SAPI.SpMemoryStream");

            if (voiceType is null || tokenType is null || streamType is null)
            {
                DrainQueueOnUnavailable();
                return;
            }

            spVoice = Activator.CreateInstance(voiceType);
            if (spVoice is null)
            {
                DrainQueueOnUnavailable();
                return;
            }

            SetComProperty(spVoice, "Volume", 100);

            foreach (var item in _workQueue.GetConsumingEnumerable())
            {
                if (Volatile.Read(ref _disposed) != 0 || item.CancellationToken.IsCancellationRequested)
                {
                    item.Completion.TrySetResult(null);
                    continue;
                }

                object? memStream = null;
                object? audioFormat = null;
                try
                {
                    if (!_personaBindings.TryGetValue(item.Persona, out var binding))
                    {
                        item.Completion.TrySetResult(null);
                        continue;
                    }

                    if (!tokenCache.TryGetValue(binding.Voice.RegistryPath, out var comToken))
                    {
                        var createdToken = Activator.CreateInstance(tokenType);
                        if (createdToken is not null)
                        {
                            InvokeComMethod(createdToken, "SetId", binding.Voice.RegistryPath);
                            comToken = createdToken;
                            tokenCache[binding.Voice.RegistryPath] = comToken;
                        }
                    }

                    if (comToken is not null)
                    {
                        SetComProperty(spVoice, "Voice", comToken);
                    }

                    var maxBriskRate = item.Persona == TacticalVoicePersona.WarAnnouncerMale ? 2 : 7;
                    var effectiveRate = item.UseBriskDemoCadence
                        ? Math.Clamp(Math.Max(binding.Rate + 3, 4), -10, maxBriskRate)
                        : binding.Rate;
                    SetComProperty(spVoice, "Rate", effectiveRate);

                    memStream = Activator.CreateInstance(streamType);
                    if (memStream is null)
                    {
                        item.Completion.TrySetResult(null);
                        continue;
                    }

                    audioFormat = GetComProperty(memStream, "Format");
                    if (audioFormat is not null)
                    {
                        SetComProperty(audioFormat, "Type", Saft44kHz16BitMono);
                    }

                    SetComProperty(spVoice, "AudioOutputStream", memStream);
                    _ = InvokeComMethod(spVoice, "Speak", item.Text, SvsFlagsDefault);
                    SetComProperty(spVoice, "AudioOutputStream", null);

                    var rawPcm = InvokeComMethod(memStream, "GetData") as byte[];
                    if (rawPcm is { Length: > 64 })
                    {
                        var wav = ProceduralAudioSynthesizer.WrapMonoPcm16AsWav(rawPcm, ProceduralAudioSynthesizer.DefaultSampleRate);
                        item.Completion.TrySetResult(new SynthesizedSpeechResult(
                            wav,
                            binding.Voice.Name,
                            binding.HasDistinctActor));
                    }
                    else
                    {
                        item.Completion.TrySetResult(null);
                    }
                }
                catch
                {
                    try { SetComProperty(spVoice, "AudioOutputStream", null); } catch { }
                    item.Completion.TrySetResult(null);
                }
                finally
                {
                    SafeReleaseComObject(audioFormat);
                    SafeReleaseComObject(memStream);
                }
            }
        }
        catch
        {
            DrainQueueOnUnavailable();
        }
        finally
        {
            foreach (var tok in tokenCache.Values)
            {
                SafeReleaseComObject(tok);
            }

            SafeReleaseComObject(spVoice);

            if (Volatile.Read(ref _disposed) != 0)
            {
                DrainQueueOnUnavailable();
                DisposeWorkQueueOnce();
            }
        }
    }

    private void DrainQueueOnUnavailable()
    {
        try
        {
            while (_workQueue.TryTake(out var pending))
            {
                pending.Completion.TrySetResult(null);
            }
        }
        catch
        {
        }
    }

    private static object? InvokeComMethod(object target, string methodName, params object?[] args) =>
        target.GetType().InvokeMember(
            methodName,
            BindingFlags.InvokeMethod,
            binder: null,
            target,
            args,
            CultureInfo.InvariantCulture);

    private static object? GetComProperty(object target, string propertyName) =>
        target.GetType().InvokeMember(
            propertyName,
            BindingFlags.GetProperty,
            binder: null,
            target,
            args: null,
            CultureInfo.InvariantCulture);

    private static void SetComProperty(object target, string propertyName, object? value) =>
        target.GetType().InvokeMember(
            propertyName,
            BindingFlags.SetProperty,
            binder: null,
            target,
            [value],
            CultureInfo.InvariantCulture);

    private static void SafeReleaseComObject(object? comObj)
    {
        if (comObj is not null && Marshal.IsComObject(comObj))
        {
            try
            {
                Marshal.FinalReleaseComObject(comObj);
            }
            catch
            {
            }
        }
    }

    private static string ShortVoiceLabel(string fullName, bool isOneCore)
    {
        var shortName = fullName
            .Replace("Microsoft ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(" Desktop", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim();
        var dash = shortName.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0)
        {
            shortName = shortName[..dash].Trim();
        }

        return isOneCore ? $"{shortName} (OneCore)" : shortName;
    }

    private static string ResolveCultureTag(string langHex, string subKeyName)
    {
        if (subKeyName.Contains("enGB", StringComparison.OrdinalIgnoreCase) ||
            subKeyName.Contains("EN-GB", StringComparison.OrdinalIgnoreCase) ||
            langHex.EndsWith("809", StringComparison.OrdinalIgnoreCase))
        {
            return "en-GB";
        }

        if (subKeyName.Contains("enAU", StringComparison.OrdinalIgnoreCase) ||
            langHex.EndsWith("c09", StringComparison.OrdinalIgnoreCase))
        {
            return "en-AU";
        }

        return "en-US";
    }

    private sealed record PersonaVoiceBinding(
        InstalledVoiceSummary Voice,
        int Rate,
        bool HasDistinctActor);

    private sealed record SpeechWorkItem(
        string Text,
        TacticalVoicePersona Persona,
        bool UseBriskDemoCadence,
        CancellationToken CancellationToken,
        TaskCompletionSource<SynthesizedSpeechResult?> Completion);
}
