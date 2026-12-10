using System.IO;
using System.Windows.Media;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Audio;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// Optional desktop companion music, wind-only pre-ambush ambience, and multi-persona tactical radio voice deck
/// (Decisions D7-12, D8-1 through D8-6, Phase 10 OneCore upgrade). Uses built-in WPF <see cref="MediaPlayer"/>
/// and <see cref="ITacticalSpeechSynthesizer"/> with zero external NuGet dependencies.
/// </summary>
public interface ITacticalAudioService : IDisposable
{
    string CurrentPlaybackState { get; }

    string DetectedVoiceCastSummary { get; }

    void Configure(TacticalAudioSettings settings);

    void UpdateFromTelemetry(
        string musicState,
        string? tacticalCue,
        IReadOnlyList<TacticalAudioCueDto>? recentCues = null,
        bool isWarDemoActive = false);

    void PlayTestMusicSample();

    void PlayTestRadioCallout(string message = "Combat Director Tactical Radio Check. All channels nominal.");

    void PlayTestPersonaCallout(TacticalVoicePersona persona, string cueKey, double stereoPan = 0.0);

    void PlayTestWindSilenceSample();
}

/// <summary>
/// No-op tactical audio implementation for unit tests and <c>--smoke-test</c> runs.
/// </summary>
public sealed class NullTacticalAudioService : ITacticalAudioService
{
    public static NullTacticalAudioService Instance { get; } = new();

    public string CurrentPlaybackState => "Disabled (Test/Smoke)";

    public string DetectedVoiceCastSummary => "Disabled (Test/Smoke)";

    public void Configure(TacticalAudioSettings settings) { }

    public void UpdateFromTelemetry(
        string musicState,
        string? tacticalCue,
        IReadOnlyList<TacticalAudioCueDto>? recentCues = null,
        bool isWarDemoActive = false) { }

    public void PlayTestMusicSample() { }

    public void PlayTestRadioCallout(string message = "") { }

    public void PlayTestPersonaCallout(TacticalVoicePersona persona, string cueKey, double stereoPan = 0.0) { }

    public void PlayTestWindSilenceSample() { }

    public void Dispose() { }
}

/// <summary>
/// WPF <see cref="MediaPlayer"/> + injected <see cref="ITacticalSpeechSynthesizer"/> implementation delivering
/// distinct 44.1 kHz Windows OneCore female-forward radio personas (Athena, Valkyrie-1, Artemis, Reaper-2),
/// military PTT squelch DSP, stereo SWAT buddy panning, priority-queued custom clip overrides, and wind-only soundscapes.
/// </summary>
public sealed class WpfTacticalAudioService : ITacticalAudioService
{
    private const int WavCacheSlotCount = 8;

    private readonly ITacticalSpeechSynthesizer _speechSynthesizer;
    private readonly bool _ownsSynthesizer;
    private readonly MediaPlayer _musicPlayer = new();
    private readonly MediaPlayer _commsPlayer = new();
    private readonly MediaPlayer _ambientWindPlayer = new();
    private readonly Random _rng = new();
    private readonly object _queueGate = new();
    private readonly List<PendingRadioTransmission> _pendingQueue = new();
    private readonly SemaphoreSlim _workerSignal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _speechWorkerTask;

    private TacticalAudioSettings _settings = new();
    private string _currentState = "Ambient";
    private string? _activeMusicPath;
    private string? _lastLegacyCuePlayed;
    private DateTime _lastLegacyCueAtUtc = DateTime.MinValue;
    private long _lastProcessedCueSequenceId;
    private volatile bool _commsPlaying;
    private long _commsBusyUntilTicksUtc;
    private volatile bool _isWarDemoActive;
    private int _wavCacheSlot;
    private bool _windLoopActive;
    private bool _disposed;

    public WpfTacticalAudioService()
        : this(
            OperatingSystem.IsWindows()
                ? new WindowsOneCoreSpeechSynthesizer()
                : NullTacticalSpeechSynthesizer.Instance,
            ownsSynthesizer: true)
    {
    }

    public WpfTacticalAudioService(ITacticalSpeechSynthesizer speechSynthesizer)
        : this(speechSynthesizer, ownsSynthesizer: false)
    {
    }

    private WpfTacticalAudioService(ITacticalSpeechSynthesizer speechSynthesizer, bool ownsSynthesizer)
    {
        _speechSynthesizer = speechSynthesizer ?? throw new ArgumentNullException(nameof(speechSynthesizer));
        _ownsSynthesizer = ownsSynthesizer;

        _musicPlayer.MediaEnded += (_, _) =>
        {
            if (_disposed) return;
            _musicPlayer.Position = TimeSpan.Zero;
            _musicPlayer.Play();
        };

        _ambientWindPlayer.MediaEnded += (_, _) =>
        {
            if (_disposed || !_windLoopActive) return;
            _ambientWindPlayer.Position = TimeSpan.Zero;
            _ambientWindPlayer.Play();
        };

        _commsPlayer.MediaEnded += (_, _) =>
        {
            if (_disposed) return;
            _commsPlaying = false;
            Volatile.Write(ref _commsBusyUntilTicksUtc, 0L);
            TrySignalWorker();
        };

        _commsPlayer.MediaFailed += (_, _) =>
        {
            if (_disposed) return;
            _commsPlaying = false;
            Volatile.Write(ref _commsBusyUntilTicksUtc, 0L);
            TrySignalWorker();
        };

        _speechWorkerTask = Task.Run(() => RunSpeechSynthesisWorkerAsync(_cts.Token));
    }

    public string CurrentPlaybackState { get; private set; } = "Idle";

    public string DetectedVoiceCastSummary => _speechSynthesizer.BuildPersonaVoiceMappingSummary();

    public static string GetDefaultAudioRoot()
    {
        var baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            BridgeProtocolConstants.AppDataFolderName,
            BridgeProtocolConstants.AudioFolderName);
        Directory.CreateDirectory(Path.Combine(baseDir, "music", "ambient"));
        Directory.CreateDirectory(Path.Combine(baseDir, "music", "combat"));
        Directory.CreateDirectory(Path.Combine(baseDir, "music", "boss"));
        Directory.CreateDirectory(Path.Combine(baseDir, "music", "evacuation"));
        Directory.CreateDirectory(Path.Combine(baseDir, "comms"));
        Directory.CreateDirectory(Path.Combine(baseDir, ".cache"));
        return baseDir;
    }

    public void Configure(TacticalAudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        RunOnPlayerDispatcher(() =>
        {
            if (_disposed) return;
            _settings = settings;
            _musicPlayer.Volume = Math.Clamp(settings.CompanionMusicVolumePercent / 100.0, 0.0, 1.0);
            _commsPlayer.Volume = Math.Clamp(settings.CompanionCommsVolumePercent / 100.0, 0.0, 1.0);
            _ambientWindPlayer.Volume = Math.Clamp((settings.CompanionMusicVolumePercent / 100.0) * 0.55, 0.0, 0.65);

            if (settings.MusicMode is not (CombatMusicMode.CompanionCustomSoundtrack or CombatMusicMode.HybridBoth))
            {
                StopMusic();
            }

            if (!settings.EnablePeacefulAmbientSoundscape && _currentState != "Silence")
            {
                StopWindBed();
            }
        });
    }

    public void UpdateFromTelemetry(
        string musicState,
        string? tacticalCue,
        IReadOnlyList<TacticalAudioCueDto>? recentCues = null,
        bool isWarDemoActive = false)
    {
        if (_disposed) return;

        RunOnPlayerDispatcher(() =>
        {
            if (_disposed) return;

            _isWarDemoActive = isWarDemoActive;
            var normalizedState = string.IsNullOrWhiteSpace(musicState) ? "Ambient" : musicState;
            UpdateMusicAndWindState(normalizedState);

            if (recentCues is { Count: > 0 })
            {
                foreach (var cue in recentCues)
                {
                    if (cue.SequenceId <= _lastProcessedCueSequenceId) continue;
                    _lastProcessedCueSequenceId = cue.SequenceId;
                    EnqueueRadioCue(cue, forceSpeak: false);
                }
            }
            else if (!string.IsNullOrWhiteSpace(tacticalCue) &&
                     (!string.Equals(tacticalCue, _lastLegacyCuePlayed, StringComparison.Ordinal) ||
                      (DateTime.UtcNow - _lastLegacyCueAtUtc).TotalSeconds > 10.0))
            {
                _lastLegacyCuePlayed = tacticalCue;
                _lastLegacyCueAtUtc = DateTime.UtcNow;
                var resolved = TacticalVocalCatalog.Resolve(tacticalCue, _settings.RadioVoiceStyle, rng: _rng);
                EnqueueRadioCue(
                    new TacticalAudioCueDto
                    {
                        SequenceId = 0,
                        CueKey = resolved.CueKey,
                        Priority = resolved.Priority,
                        Persona = resolved.Persona,
                        SpokenText = resolved.SpokenText
                    },
                    forceSpeak: false);
            }
        });
    }

    public void PlayTestMusicSample()
    {
        RunOnPlayerDispatcher(() =>
        {
            var root = GetDefaultAudioRoot();
            var folder = string.IsNullOrWhiteSpace(_settings.CustomMusicFolderPath)
                ? Path.Combine(root, "music", "combat")
                : _settings.CustomMusicFolderPath!;

            if (!TryPlayRandomFileFrom(folder, _musicPlayer, out var trackName))
            {
                System.Media.SystemSounds.Asterisk.Play();
                CurrentPlaybackState = $"No .mp3/.wav in '{folder}' (played chime).";
                return;
            }

            _activeMusicPath = trackName;
            CurrentPlaybackState = $"Playing: {Path.GetFileName(trackName)}";
        });
    }

    public void PlayTestRadioCallout(string message = "Combat Director Tactical Radio Check. All channels nominal.")
    {
        CurrentPlaybackState = $"Synthesizing Athena: \"{message}\"";
        EnqueueRadioCue(
            new TacticalAudioCueDto
            {
                CueKey = TacticalVocalCatalog.CueKeys.RedAlertBattleStations,
                Priority = TacticalCuePriority.CriticalOrdnance,
                Persona = TacticalVoicePersona.AthenaShipAi,
                SpokenText = message
            },
            forceSpeak: true);
    }

    public void PlayTestPersonaCallout(TacticalVoicePersona persona, string cueKey, double stereoPan = 0.0)
    {
        var resolved = TacticalVocalCatalog.Resolve(
            cueKey,
            TacticalRadioVoiceStyle.MixedFemaleForwardCrew,
            preferredPersona: persona,
            rng: _rng);

        CurrentPlaybackState = $"Auditioning {persona}: \"{resolved.SpokenText}\"";
        EnqueueRadioCue(
            new TacticalAudioCueDto
            {
                CueKey = resolved.CueKey,
                Priority = TacticalCuePriority.CriticalOrdnance,
                Persona = persona,
                SpokenText = resolved.SpokenText,
                StereoPan = stereoPan
            },
            forceSpeak: true);
    }

    public void PlayTestWindSilenceSample()
    {
        RunOnPlayerDispatcher(() =>
        {
            StartWindBed(durationSeconds: 6.0, loop: false);
            CurrentPlaybackState = "Previewing 44.1 kHz wind-only pre-ambush silence (birds/crickets muted).";
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        TrySignalWorker();

        var workerStopped = false;
        try
        {
            workerStopped = _speechWorkerTask.Wait(millisecondsTimeout: 500);
        }
        catch
        {
            workerStopped = _speechWorkerTask.IsCompleted;
        }

        RunOnPlayerDispatcher(() =>
        {
            try { _musicPlayer.Close(); } catch { }
            try { _commsPlayer.Close(); } catch { }
            try { _ambientWindPlayer.Close(); } catch { }
        });

        if (_ownsSynthesizer)
        {
            _speechSynthesizer.Dispose();
        }

        if (workerStopped)
        {
            try { _cts.Dispose(); } catch { }
            try { _workerSignal.Dispose(); } catch { }
        }
    }

    private void UpdateMusicAndWindState(string normalizedState)
    {
        if (normalizedState.Equals("Silence", StringComparison.OrdinalIgnoreCase))
        {
            if (!_currentState.Equals("Silence", StringComparison.OrdinalIgnoreCase))
            {
                _currentState = "Silence";
                StopMusic();
                StartWindBed(durationSeconds: Math.Clamp(_settings.PreAmbushSilenceSeconds + 1.0, 4.0, 16.0), loop: false);
                CurrentPlaybackState = "Pre-Ambush Wind-Only Silence";
            }

            return;
        }

        if (_currentState.Equals("Silence", StringComparison.OrdinalIgnoreCase) && !_settings.EnablePeacefulAmbientSoundscape)
        {
            StopWindBed();
        }

        if (_settings.MusicMode is CombatMusicMode.CompanionCustomSoundtrack or CombatMusicMode.HybridBoth)
        {
            if (normalizedState.Equals("Ambient", StringComparison.OrdinalIgnoreCase))
            {
                StopMusic();
                if (_settings.EnablePeacefulAmbientSoundscape && !_windLoopActive)
                {
                    StartWindBed(durationSeconds: 10.0, loop: true);
                }
            }
            else if (!string.Equals(_currentState, normalizedState, StringComparison.OrdinalIgnoreCase) || _activeMusicPath is null)
            {
                StopWindBed();
                _currentState = normalizedState;
                TryStartTrackForState(normalizedState);
            }
        }
        else if (normalizedState.Equals("Ambient", StringComparison.OrdinalIgnoreCase))
        {
            _currentState = "Ambient";
            if (_settings.EnablePeacefulAmbientSoundscape && !_windLoopActive)
            {
                StartWindBed(durationSeconds: 10.0, loop: true);
            }
        }
        else
        {
            _currentState = normalizedState;
            StopWindBed();
        }
    }

    private void EnqueueRadioCue(TacticalAudioCueDto cue, bool forceSpeak)
    {
        if (_disposed) return;
        var isWaveAnnouncer = TacticalVocalCatalog.IsWarDemoAnnouncerCue(cue.CueKey);
        if (isWaveAnnouncer && _settings.CompanionCommsVolumePercent <= 0.0)
        {
            return;
        }

        if (!forceSpeak && !isWaveAnnouncer && !_settings.EnableCompanionRadioComms) return;
        if (!forceSpeak && TacticalVocalCatalog.IsOrdnanceCue(cue.CueKey) && !_settings.EnableOrdnanceInboundWarnings) return;
        if (!forceSpeak && TacticalVocalCatalog.IsSwatBuddyCue(cue.CueKey) && !_settings.EnableSwatWingmanComms) return;

        var customClipPath = !forceSpeak && !isWaveAnnouncer ? TryPickCustomCommsClipPath(cue.CueKey) : null;
        if (!forceSpeak && !isWaveAnnouncer && customClipPath is null && !_settings.EnableWindowsTtsRadioAnnouncer)
        {
            return;
        }

        var style = forceSpeak ? TacticalRadioVoiceStyle.MixedFemaleForwardCrew : _settings.RadioVoiceStyle;
        var resolved = TacticalVocalCatalog.Resolve(
            cue.CueKey,
            style,
            cue.IsPilotingGrid,
            preferredPersona: cue.Persona,
            explicitSpokenText: cue.SpokenText,
            rng: _rng);

        var item = new PendingRadioTransmission(
            resolved.CueKey,
            resolved.SpokenText,
            resolved.Persona,
            resolved.Priority,
            resolved.UseRadioSquelch && _settings.AddRadioSquelchFilter,
            cue.StereoPan,
            customClipPath,
            DateTime.UtcNow);

        lock (_queueGate)
        {
            if (isWaveAnnouncer || item.Priority == TacticalCuePriority.CriticalOrdnance)
            {
                // Wave announcements and critical ordnance warnings preempt low-priority chatter without interrupting active playback mid-word.
                _pendingQueue.RemoveAll(static q => q.Priority <= TacticalCuePriority.SquadChatter);
                _pendingQueue.Insert(0, item);
            }
            else
            {
                _pendingQueue.Add(item);
                _pendingQueue.Sort(static (a, b) => b.Priority.CompareTo(a.Priority));
            }

            if (_pendingQueue.Count > 6)
            {
                _pendingQueue.RemoveRange(6, _pendingQueue.Count - 6);
            }
        }

        TrySignalWorker();
    }

    private async Task RunSpeechSynthesisWorkerAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _workerSignal.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                break;
            }

            while (!ct.IsCancellationRequested)
            {
                if (_commsPlaying)
                {
                    if (DateTime.UtcNow.Ticks < Volatile.Read(ref _commsBusyUntilTicksUtc))
                    {
                        await Task.Delay(75, ct).ConfigureAwait(false);
                        continue;
                    }

                    _commsPlaying = false;
                }

                PendingRadioTransmission? next = null;
                lock (_queueGate)
                {
                    var now = DateTime.UtcNow;
                    _pendingQueue.RemoveAll(q => (now - q.EnqueuedUtc).TotalSeconds > 14.0);
                    if (_pendingQueue.Count > 0)
                    {
                        next = _pendingQueue[0];
                        _pendingQueue.RemoveAt(0);
                    }
                }

                if (next is null)
                {
                    break;
                }

                try
                {
                    if (!string.IsNullOrWhiteSpace(next.CustomAudioFilePath) && File.Exists(next.CustomAudioFilePath))
                    {
                        var customDurationSec = ComputeAudioFileDurationSeconds(next.CustomAudioFilePath);
                        Volatile.Write(ref _commsBusyUntilTicksUtc, DateTime.UtcNow.AddSeconds(customDurationSec + 1.25).Ticks);
                        _commsPlaying = true;
                        PlayAudioFileOnComms(next.CustomAudioFilePath, $"Custom Radio ({next.CueKey})");
                        await Task.Delay(120, ct).ConfigureAwait(false);
                        continue;
                    }

                    var briskDemo = _isWarDemoActive;
                    var synth = await _speechSynthesizer
                        .SynthesizeWavAsync(next.SpokenText, next.Persona, ct, useBriskDemoCadence: briskDemo)
                        .ConfigureAwait(false);

                    byte[] finalWav;
                    string label;
                    if (synth is { WavBytes.Length: > 44 })
                    {
                        finalWav = ProceduralAudioSynthesizer.ProcessTacticalSpeechWav(
                            synth.WavBytes,
                            next.Persona,
                            next.UseRadioSquelch,
                            next.StereoPan,
                            synth.HasDistinctPersonaVoice,
                            useBriskDemoCadence: briskDemo);
                        label = $"{next.Persona} [{synth.VoiceName}]: {next.CueKey}";
                    }
                    else
                    {
                        finalWav = ProceduralAudioSynthesizer.GenerateAlertChimeWav();
                        label = $"{next.Persona} [Chime]: {next.CueKey}";
                    }

                    var durationSec = ComputeWavDurationSeconds(finalWav);
                    Volatile.Write(ref _commsBusyUntilTicksUtc, DateTime.UtcNow.AddSeconds(durationSec + 1.25).Ticks);
                    _commsPlaying = true;
                    PlayProcessedWavOnComms(finalWav, label);
                    await Task.Delay(120, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    _commsPlaying = false;
                    Volatile.Write(ref _commsBusyUntilTicksUtc, 0L);
                }
            }
        }
    }

    private static double ComputeWavDurationSeconds(byte[] wavBytes)
    {
        if (wavBytes.Length <= 44)
        {
            return 0.5;
        }

        var byteRate = BitConverter.ToInt32(wavBytes, 28);
        var duration = byteRate > 0
            ? (double)(wavBytes.Length - 44) / byteRate
            : (double)(wavBytes.Length - 44) / (44100.0 * 4.0);
        return Math.Clamp(duration, 0.35, 15.0);
    }

    private static double ComputeAudioFileDurationSeconds(string filePath)
    {
        try
        {
            if (filePath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            {
                using var fs = File.OpenRead(filePath);
                if (fs.Length > 44)
                {
                    Span<byte> header = stackalloc byte[44];
                    if (fs.Read(header) == 44)
                    {
                        var byteRate = BitConverter.ToInt32(header.Slice(28, 4));
                        var duration = byteRate > 0
                            ? (double)(fs.Length - 44) / byteRate
                            : (double)(fs.Length - 44) / (44100.0 * 4.0);
                        return Math.Clamp(duration, 0.35, 15.0);
                    }
                }
            }
        }
        catch
        {
            // Fall back to safe timeout window if header cannot be inspected.
        }

        return 4.0;
    }

    private void PlayProcessedWavOnComms(byte[] wavBytes, string statusLabel)
    {
        var cacheDir = Path.Combine(GetDefaultAudioRoot(), ".cache");
        Directory.CreateDirectory(cacheDir);

        string? writtenPath = null;
        for (var attempt = 0; attempt < WavCacheSlotCount; attempt++)
        {
            var slot = (uint)Interlocked.Increment(ref _wavCacheSlot) % WavCacheSlotCount;
            var candidatePath = Path.Combine(cacheDir, $"radio_slot_{slot}.wav");
            try
            {
                File.WriteAllBytes(candidatePath, wavBytes);
                writtenPath = candidatePath;
                break;
            }
            catch (IOException)
            {
                // Slot still open in MediaPlayer; try the next slot in the 8-file ring buffer.
            }
        }

        if (writtenPath is null)
        {
            _commsPlaying = false;
            Volatile.Write(ref _commsBusyUntilTicksUtc, 0L);
            return;
        }

        PlayAudioFileOnComms(writtenPath, $"Radio ({statusLabel})");
    }

    private void PlayAudioFileOnComms(string filePath, string statusText)
    {
        RunOnPlayerDispatcher(() =>
        {
            if (_disposed)
            {
                _commsPlaying = false;
                Volatile.Write(ref _commsBusyUntilTicksUtc, 0L);
                return;
            }

            try
            {
                _commsPlaying = true;
                _commsPlayer.Stop();
                _commsPlayer.Volume = Math.Clamp(_settings.CompanionCommsVolumePercent / 100.0, 0.0, 1.0);
                _commsPlayer.Open(new Uri(filePath, UriKind.Absolute));
                _commsPlayer.Play();
                CurrentPlaybackState = statusText;
            }
            catch
            {
                _commsPlaying = false;
                Volatile.Write(ref _commsBusyUntilTicksUtc, 0L);
            }
        });
    }

    /// <summary>
    /// Picks a user-provided custom audio clip only when a cue-specific subfolder (<c>comms\&lt;CueKey&gt;\*</c>)
    /// or cue-named file (<c>comms\&lt;CueKey&gt;.wav|.mp3</c>) exists, preventing unrelated root files from overriding all cues.
    /// </summary>
    private string? TryPickCustomCommsClipPath(string cueKey)
    {
        if (string.IsNullOrWhiteSpace(cueKey))
        {
            return null;
        }

        try
        {
            var root = GetDefaultAudioRoot();
            var commsRoot = string.IsNullOrWhiteSpace(_settings.CustomCommsFolderPath)
                ? Path.Combine(root, "comms")
                : _settings.CustomCommsFolderPath!;

            if (!Directory.Exists(commsRoot))
            {
                return null;
            }

            var categoryFolder = Path.Combine(commsRoot, cueKey);
            if (Directory.Exists(categoryFolder))
            {
                var clips = EnumerateSupportedAudioFiles(categoryFolder);
                if (clips.Length > 0)
                {
                    return clips[_rng.Next(clips.Length)];
                }
            }

            foreach (var ext in new[] { ".wav", ".mp3" })
            {
                var exactFile = Path.Combine(commsRoot, cueKey + ext);
                if (File.Exists(exactFile))
                {
                    return exactFile;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private void StartWindBed(double durationSeconds, bool loop)
    {
        try
        {
            var root = GetDefaultAudioRoot();
            var ambientFolder = Path.Combine(root, "music", "ambient");
            if (loop && TryPlayRandomFileFrom(ambientFolder, _ambientWindPlayer, out _))
            {
                _windLoopActive = true;
                return;
            }

            var cachePath = Path.Combine(root, ".cache", loop ? "wind_ambient_loop.wav" : "wind_silence_gust.wav");
            var wav = ProceduralAudioSynthesizer.GenerateSoftWindGustWav(durationSeconds, amplitude: loop ? 0.16 : 0.24);
            File.WriteAllBytes(cachePath, wav);
            _windLoopActive = loop;
            _ambientWindPlayer.Stop();
            _ambientWindPlayer.Volume = Math.Clamp((_settings.CompanionMusicVolumePercent / 100.0) * 0.55, 0.08, 0.65);
            _ambientWindPlayer.Open(new Uri(cachePath, UriKind.Absolute));
            _ambientWindPlayer.Play();
        }
        catch
        {
        }
    }

    private void StopWindBed()
    {
        _windLoopActive = false;
        try { _ambientWindPlayer.Stop(); } catch { }
    }

    private void TrySignalWorker()
    {
        if (_disposed) return;
        try
        {
            _workerSignal.Release();
        }
        catch
        {
        }
    }

    private void RunOnPlayerDispatcher(Action action)
    {
        var dispatcher = _musicPlayer.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
        {
            _ = dispatcher.BeginInvoke(action);
        }
    }

    private void TryStartTrackForState(string state)
    {
        var root = GetDefaultAudioRoot();
        var baseFolder = string.IsNullOrWhiteSpace(_settings.CustomMusicFolderPath)
            ? Path.Combine(root, "music", state.ToLowerInvariant())
            : _settings.CustomMusicFolderPath!;

        if (!Directory.Exists(baseFolder))
        {
            baseFolder = Path.Combine(root, "music", "combat");
        }

        if (TryPlayRandomFileFrom(baseFolder, _musicPlayer, out var picked))
        {
            _activeMusicPath = picked;
            CurrentPlaybackState = $"Playing {state}: {Path.GetFileName(picked)}";
        }
    }

    private void StopMusic()
    {
        if (_activeMusicPath is null) return;
        _activeMusicPath = null;
        _currentState = "Ambient";
        try { _musicPlayer.Stop(); } catch { }
        CurrentPlaybackState = "Idle";
    }

    private static string[] EnumerateSupportedAudioFiles(string folder) =>
        Directory.EnumerateFiles(folder, "*.*", SearchOption.TopDirectoryOnly)
            .Where(static f => f.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            .ToArray();

    private bool TryPlayRandomFileFrom(string folder, MediaPlayer player, out string pickedPath)
    {
        pickedPath = string.Empty;
        try
        {
            if (!Directory.Exists(folder)) return false;
            var files = EnumerateSupportedAudioFiles(folder);
            if (files.Length == 0) return false;

            pickedPath = files[_rng.Next(files.Length)];
            player.Open(new Uri(pickedPath, UriKind.Absolute));
            player.Play();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed record PendingRadioTransmission(
        string CueKey,
        string SpokenText,
        TacticalVoicePersona Persona,
        TacticalCuePriority Priority,
        bool UseRadioSquelch,
        double StereoPan,
        string? CustomAudioFilePath,
        DateTime EnqueuedUtc);
}
