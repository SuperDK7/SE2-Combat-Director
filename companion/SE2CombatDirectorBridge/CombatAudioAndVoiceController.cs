namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Reflection;
using FMOD;
using FMOD.Studio;
using Keen.Game2.Client.GameSystems.AI;
using Keen.Game2.Client.GameSystems.Explosions;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Simulation.GameSystems.AI.NPC.Dialog;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Characters.Stats;
using Keen.VRage.AI;
using Keen.VRage.Audio;
using Keen.VRage.Audio.Definitions;
using Keen.VRage.Audio.EngineComponents;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Client.Effects.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2CombatDirector.Contracts.Audio;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;

/// <summary>
/// Implements Phase 7 &amp; Phase 8 in-game audio, HUD computer vocals, wind-only pre-ambush silence,
/// 3D night-stalker directional foley, female-weighted 3D NPC squad chatter, and lossless priority cue telemetry
/// (Decisions D7-12, D8-1 through D8-6).
/// </summary>
internal sealed class CombatAudioAndVoiceController
{
    private const int MaxCueBufferSize = 12;
    private const float WindOnlySilenceAltitudeValue = 0.72f;

    private static readonly FieldInfo? MusicControllerField =
        typeof(CombatMusicSessionComponent).GetField("_music", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? LocalAudioEventInstanceField =
        typeof(LocalAudioEffectsSessionComponent).GetField("_audioEventInstance", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? LocalAudioManagerField =
        typeof(LocalAudioEffectsSessionComponent).GetField("_audio", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? ExplosionEffectsAudioManagerField =
        typeof(ExplosionEffectsSessionComponent).GetField("_audioManager", BindingFlags.NonPublic | BindingFlags.Instance);

    private static readonly string[] SurfaceExplosionSfxEvents =
    [
        "event:/SFX/Explosions/ExplosionWarhead50",
        "event:/SFX/Weapons/Frag/FragExplosion",
        "event:/SFX/Explosions/ExpMetalRock",
        "event:/SFX/Weapons/RocketLauncher/RocketLauncherImpactRock"
    ];

    private static readonly string[] SpaceExplosionSfxEvents =
    [
        "event:/SFX/Explosions/ExplosionWarhead50",
        "event:/SFX/Weapons/Frag/FragExplosion",
        "event:/SFX/Weapons/RocketLauncher/RocketLauncherImpactExplosion",
        "event:/SFX/Explosions/ExpMetalMetal"
    ];

    private static PropertyInfo? _cachedAudioManagerListenerTransformProp;
    private static Type? _cachedAudioManagerType;

    private static readonly string[] NightStalkerFoleyEvents =
    [
        "event:/SFX/Character/FootstepsCrouch",
        "event:/SFX/Character/FootstepsCrouch",
        "event:/SFX/Impacts/ImpactCharacterGrass",
        "event:/SFX/Impacts/ImpactCharacterTree",
        "event:/SFX/Impacts/ImpactCharacterGravelPebbles",
        "event:/SFX/Character/CrouchDown"
    ];

    private static readonly string[] NightStalkerFemaleWhisperEvents =
    [
        "event:/Dialog/NPCBarks/SusBarks/Thatdefinitelywasntthewind_Female01",
        "event:/Dialog/NPCBarks/SusBarks/iheardsomething_Female01",
        "event:/Dialog/NPCBarks/SusBarks/waitwhatwasthat_Female01",
        "event:/Dialog/NPCBarks/CautiousBarks/iknowyoureoutthere_Female01",
        "event:/Dialog/NPCBarks/CautiousBarks/staysharp_Female01"
    ];

    private static readonly string[] EnemyFemaleCombatBarkEvents =
    [
        "event:/Dialog/NPCBarks/AlertBarks/Enemycontact_Female01",
        "event:/Dialog/NPCBarks/AlertBarks/nowthefunbegins_Female01",
        "event:/Dialog/NPCBarks/AlertBarks/targetinsight_Female01",
        "event:/Dialog/NPCBarks/AlertBarks/thereiseethem_Female01",
        "event:/Dialog/NPCBarks/AlertBarks/wevegotcompany_Female01",
        "event:/Dialog/NPCBarks/TakingFireBarks/imtakinghits_Female01",
        "event:/Dialog/NPCBarks/TakingFireBarks/imunderfire_Female01",
        "event:/Dialog/NPCBarks/CautiousBarks/theyrestillheresomewhere_Female01"
    ];

    private static readonly string[] EnemyFemaleFragThrowBarkEvents =
    [
        "event:/Dialog/NPCBarks/GrenadeBarks/FragOut_Female01",
        "event:/Dialog/NPCBarks/GrenadeBarks/Throwingfrag_Female01",
        "event:/Dialog/NPCBarks/GrenadeBarks/ThrowingGrenade_Female01"
    ];

    private static readonly string[] EnemyFemaleFlashBlindedBarkEvents =
    [
        "event:/Dialog/NPCBarks/GrenadeBarks/Icantsee_Female01",
        "event:/Dialog/NPCBarks/GrenadeBarks/Ahmyeyes_Female01",
        "event:/Dialog/NPCBarks/GrenadeBarks/ImBlind_Female01"
    ];

    private static readonly string[] JetpackSfxEvents =
    [
        "event:/SFX/Character/JetpackNPC/JetpackNPCLaunch",
        "event:/SFX/Character/JetpackNPC/JetpackNPCSputter",
        "event:/SFX/Character/JetpackNPC/JetpackNPCBoom"
    ];

    private readonly VanillaDefinitionSnapshotStore _snapshots;
    private readonly List<TacticalAudioCueDto> _recentCues = new();
    private readonly Dictionary<string, DateTime> _lastCuePublishedByKeyUtc = new(StringComparer.OrdinalIgnoreCase);

    private TacticalAudioSettings _settings = new();
    private Session? _lastClientSession;
    private long _nextCueSeq = 1;
    private bool _combatThemeActive;
    private DateTime _nextBarkAllowedAtUtc = DateTime.MinValue;
    private DateTime _nextStalkerFoleyAtUtc = DateTime.MinValue;
    private DateTime _lastAnyCuePublishedUtc = DateTime.MinValue;
    private string? _latestCue;
    private DateTime _latestCueExpiresUtc = DateTime.MinValue;

    // Pre-ambush wind-only silence state (D8-4)
    private DateTime _calmSinceUtc = DateTime.UtcNow;
    private bool _preAmbushSilenceActive;
    private DateTime _preAmbushSilenceEndsUtc = DateTime.MinValue;
    private DateTime _lastSilenceEndedUtc = DateTime.MinValue;

    // Suit / world transition tracking
    private bool _wasInCombat;
    private DateTime _combatEndedUtc = DateTime.MinValue;
    private bool _allClearPending;
    private bool _wasNighttime;
    private bool _hasNighttimeBaseline;
    private DateTime _nextSuitHealthWarnUtc = DateTime.MinValue;
    private DateTime _nextSuitHydroWarnUtc = DateTime.MinValue;
    private bool _loggedAmbianceParams;

    public CombatAudioAndVoiceController(VanillaDefinitionSnapshotStore snapshots)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
    }

    public string InCombatMusicState { get; private set; } = "Ambient";

    public string? LatestTacticalEventCue => DateTime.UtcNow <= _latestCueExpiresUtc ? _latestCue : null;

    public IReadOnlyList<TacticalAudioCueDto> RecentTacticalCues => _recentCues.ToArray();

    public event Action? AllClearReached;

    public void Apply(TacticalAudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    public void PublishCue(
        string cueKey,
        TacticalVoicePersona? preferredPersona = null,
        string? customSpokenText = null,
        double stereoPan = 0.0,
        bool isPilotingGrid = false,
        bool bypassCrossCueCooldown = false)
    {
        if (string.IsNullOrWhiteSpace(cueKey)) return;

        var normalizedKey = NormalizeLegacyCueKey(cueKey);
        if (TacticalVocalCatalog.IsOrdnanceCue(normalizedKey) && !_settings.EnableOrdnanceInboundWarnings)
        {
            return;
        }

        if (TacticalVocalCatalog.IsSwatBuddyCue(normalizedKey) && !_settings.EnableSwatWingmanComms)
        {
            return;
        }

        var now = DateTime.UtcNow;
        var resolved = TacticalVocalCatalog.Resolve(
            normalizedKey,
            _settings.RadioVoiceStyle,
            isPilotingGrid,
            preferredPersona,
            customSpokenText);

        var minCooldownSec = string.Equals(resolved.CueKey, TacticalVocalCatalog.CueKeys.GrenadeInbound, StringComparison.OrdinalIgnoreCase)
            ? Math.Max(22.0, _settings.RadioCalloutCooldownSeconds * 6.0)
            : resolved.Priority switch
            {
                TacticalCuePriority.CriticalOrdnance => Math.Max(2.0, Math.Min(3.5, _settings.RadioCalloutCooldownSeconds * 0.6)),
                TacticalCuePriority.HighAlert => Math.Max(4.0, _settings.RadioCalloutCooldownSeconds * 1.4),
                _ => Math.Max(5.0, _settings.RadioCalloutCooldownSeconds * 1.8)
            };

        if (_lastCuePublishedByKeyUtc.TryGetValue(resolved.CueKey, out var lastUtc) &&
            (now - lastUtc).TotalSeconds < minCooldownSec)
        {
            return;
        }

        // Prevent different non-critical radio cues from piling up back-to-back on the TTS speech queue,
        // while keeping SWAT buddy banter crisp (1.8 s gap).
        var crossCueGapSec = TacticalVocalCatalog.IsSwatBuddyCue(resolved.CueKey)
            ? Math.Max(1.4, Math.Min(1.8, _settings.RadioCalloutCooldownSeconds * 0.75))
            : Math.Max(3.4, _settings.RadioCalloutCooldownSeconds * 1.25);
        if (!bypassCrossCueCooldown &&
            resolved.Priority != TacticalCuePriority.CriticalOrdnance &&
            (now - _lastAnyCuePublishedUtc).TotalSeconds < crossCueGapSec)
        {
            return;
        }

        _lastCuePublishedByKeyUtc[resolved.CueKey] = now;
        _lastAnyCuePublishedUtc = now;
        _latestCue = resolved.CueKey;
        _latestCueExpiresUtc = now.AddSeconds(10.0);

        _recentCues.Add(new TacticalAudioCueDto
        {
            SequenceId = _nextCueSeq++,
            CueKey = resolved.CueKey,
            Priority = resolved.Priority,
            Persona = resolved.Persona,
            SpokenText = resolved.SpokenText,
            StereoPan = Math.Clamp(stereoPan, -1.0, 1.0),
            IsPilotingGrid = isPilotingGrid
        });

        if (_recentCues.Count > MaxCueBufferSize)
        {
            _recentCues.RemoveAt(0);
        }

        if (_settings.EnableInGameComputerSuitVocals)
        {
            PlayPairedInGameHudEvent(resolved.CueKey);
        }
    }

    public void ProcessRuntimeTick(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        bool isHighIntensityCombat,
        bool isBossOrNemesisActive,
        bool isEvacuationActive,
        bool isNighttime,
        bool hasSolarBaseline,
        bool isNightStealthActive,
        bool isNightOpsEnabled,
        Func<Entity, bool>? isFriendlyWingman,
        Random rng,
        bool suppressAutoAllClear = false)
    {
        var now = DateTime.UtcNow;
        _lastClientSession = clientSession is { IsUnloading: false } ? clientSession : null;
        var combatActive = isHighIntensityCombat || isBossOrNemesisActive || isEvacuationActive;

        InCombatMusicState = isEvacuationActive
            ? "Evacuation"
            : isBossOrNemesisActive
                ? "Boss"
                : isHighIntensityCombat
                    ? "Combat"
                    : _preAmbushSilenceActive
                        ? "Silence"
                        : "Ambient";

        // Detect combat <-> calm transitions for Sector All Clear
        if (combatActive)
        {
            _wasInCombat = true;
            _allClearPending = false;
            _calmSinceUtc = now;
            if (_preAmbushSilenceActive)
            {
                EndPreAmbushWindSilence(clientSession);
            }
        }
        else if (_wasInCombat)
        {
            _wasInCombat = false;
            _combatEndedUtc = now;
            _allClearPending = true;
        }
        else if (_allClearPending && (now - _combatEndedUtc).TotalSeconds >= 12.0)
        {
            _allClearPending = false;
            if (!suppressAutoAllClear)
            {
                AllClearReached?.Invoke();
                PublishCue(TacticalVocalCatalog.CueKeys.SectorAllClear, isPilotingGrid: player.PilotedGrid is not null);
            }
        }

        // Seed initial day/night baseline once solar state is known so loading into dusk/night does not
        // fire a false transition; only announce genuine day -> night transitions when Night Ops is enabled.
        if (hasSolarBaseline && player.PlayerPosition.HasValue)
        {
            if (!_hasNighttimeBaseline)
            {
                _hasNighttimeBaseline = true;
                _wasNighttime = isNighttime;
            }
            else
            {
                if (!_wasNighttime && isNighttime && isNightOpsEnabled)
                {
                    PublishCue(TacticalVocalCatalog.CueKeys.NightOpsTransition, isPilotingGrid: player.PilotedGrid is not null);
                }

                _wasNighttime = isNighttime;
            }
        }

        // Gather nearby hostile entities once per tick for silence & foley checks
        var identities = serverSession is { IsUnloading: false }
            ? Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession)
            : null;
        var hostiles = identities is not null && serverSession is not null
            ? Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities)
            : [];

        TickPreAmbushWindSilence(clientSession, player, hostiles, combatActive, now);
        UpdateInGameCombatMusic(clientSession, combatActive);
        TickNightStalkerSpatialFoley(player, hostiles, isNighttime || isNightStealthActive, isHighIntensityCombat, now, rng);
        TickPeriodicCombatBarks(serverSession, hostiles, isHighIntensityCombat, isFriendlyWingman, rng);
        TickSuitCriticalTelemetry(serverSession, player, combatActive, now);
    }

    public void TriggerBarkOnEntity(Session? serverSession, Entity entity, string barkType = "Alert")
    {
        if (!_settings.EnableEnhancedNpcVoiceBarks || serverSession is null || !Se2DefinitionHelper.IsEntityActive(entity))
        {
            return;
        }

        try
        {
            var ai = Se2WorldContextScanner.TryFindComponent<IAI>(serverSession);
            var dialog = Se2DefinitionHelper.FindComponentOnEntity<NPCDialogComponent>(entity);
            if (ai is null || dialog is null || dialog.IsBarking) return;

            dialog.TryBarkType(ai, StringId.Get(barkType), TimeSpan.FromSeconds(3.5), ignoreOtherSpeakers: false, interruptOnDamage: true);
        }
        catch
        {
        }
    }

    public void PlaySpatialGrenadeOrFlashBark(WorldTransform worldTransform, bool isFlashBlinded, Random rng)
    {
        if (!_settings.EnableEnhancedNpcVoiceBarks) return;
        var list = isFlashBlinded ? EnemyFemaleFlashBlindedBarkEvents : EnemyFemaleFragThrowBarkEvents;
        PlayInGameSpatialEvent(list[rng.Next(list.Length)], worldTransform, 0.85f);
    }

    public void PlaySpatialJetpackAudio(WorldTransform worldTransform, int sfxIndex)
    {
        if (!_settings.EnableEnhancedNpcVoiceBarks) return;
        var idx = Math.Clamp(sfxIndex, 0, JetpackSfxEvents.Length - 1);
        PlayInGameSpatialEvent(JetpackSfxEvents[idx], worldTransform, 0.80f);
    }

    public void PlaySpatialWingmanCombatBark(WorldTransform worldTransform, Random rng)
    {
        if (!_settings.EnableEnhancedNpcVoiceBarks && !_settings.EnableSwatWingmanComms) return;
        PlayInGameSpatialEvent(EnemyFemaleCombatBarkEvents[rng.Next(EnemyFemaleCombatBarkEvents.Length)], worldTransform, 0.90f);
    }

    /// <summary>
    /// Plays authentic 3D spatial explosion audio directly via native FMOD Studio <see cref="EventDescription.createInstance"/>
    /// + <see cref="EventInstance.set3DAttributes"/> + <see cref="EventInstance.release"/>, completely bypassing Keen's
    /// <c>AudioEventOneShotInstance3D</c> pool (<c>_oneshotEvent3DPool</c> <c>MarkDisposeOnStop</c> poisoning and
    /// <c>ExpMetalMetal</c> <c>_eventActiveCount</c> leak) so 360° surround explosions stay audible on every blast.
    /// </summary>
    public bool PlaySpatialExplosionAudio(WorldTransform worldTransform, bool snappedToSurface, Random rng)
    {
        var candidates = snappedToSurface ? SurfaceExplosionSfxEvents : SpaceExplosionSfxEvents;
        var startIdx = rng.Next(candidates.Length);
        for (var offset = 0; offset < candidates.Length; offset++)
        {
            var eventPath = candidates[(startIdx + offset) % candidates.Length];
            if (TryPlayDirectFmodSpatialOneShot(eventPath, worldTransform, volume: 1.0f, explosionIntensity: 1.0f))
            {
                return true;
            }
        }

        // Last-resort distance-attenuated 2D fallback if FMOD 3D description resolution ever fails.
        var audio = TryResolveAudioManager();
        if (audio is IAudioPlayer player && audio.IsLoaded)
        {
            try
            {
                var dist = Math.Max(0.0, audio.GetDistanceToListener(worldTransform));
                var attenVol = (float)Math.Clamp(1.0 / (1.0 + (dist / 22.0)), 0.12, 0.95);
                var evt = audio.GetEventFromPath("event:/SFX/Explosions/ExplosionWarhead50");
                player.PlayOneShot(evt, attenVol, force: true);
                return true;
            }
            catch
            {
            }
        }

        return false;
    }

    public void Reset(Session? clientSession)
    {
        EndPreAmbushWindSilence(clientSession);
        StopInGameCombatMusic(clientSession);
        InCombatMusicState = "Ambient";
        _latestCue = null;
        _recentCues.Clear();
        _lastCuePublishedByKeyUtc.Clear();
        _wasInCombat = false;
        _allClearPending = false;
        _wasNighttime = false;
        _hasNighttimeBaseline = false;
        _lastClientSession = null;
        _calmSinceUtc = DateTime.UtcNow;
    }

    private void TickPreAmbushWindSilence(
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        IReadOnlyList<CharacterLifeComponent> hostiles,
        bool combatActive,
        DateTime now)
    {
        if (_preAmbushSilenceActive)
        {
            if (now >= _preAmbushSilenceEndsUtc || combatActive || !_settings.EnablePreAmbushEerieSilence)
            {
                EndPreAmbushWindSilence(clientSession);
            }

            return;
        }

        if (!_settings.EnablePreAmbushEerieSilence || combatActive || !player.PlayerPosition.HasValue)
        {
            return;
        }

        if ((now - _calmSinceUtc).TotalSeconds < 30.0 || (now - _lastSilenceEndedUtc).TotalSeconds < 90.0)
        {
            return;
        }

        var playerPos = player.PlayerPosition.Value;
        var hasApproachingThreat = false;
        for (var i = 0; i < hostiles.Count; i++)
        {
            var e = hostiles[i].Entity;
            if (e is null || !Se2WorldContextScanner.TryReadWorldTransform(e, out var wt)) continue;
            var dist = Se2DefinitionHelper.DistanceBetween(playerPos, wt.Position);
            if (dist is >= 40.0 and <= 85.0)
            {
                hasApproachingThreat = true;
                break;
            }
        }

        if (!hasApproachingThreat) return;

        StartPreAmbushWindSilence(clientSession, now);
    }

    private void StartPreAmbushWindSilence(Session? clientSession, DateTime now)
    {
        var durationSec = Math.Clamp(_settings.PreAmbushSilenceSeconds, 2.0, 15.0);
        _preAmbushSilenceActive = true;
        _preAmbushSilenceEndsUtc = now.AddSeconds(durationSec);

        // Shift SE2 planetary ambiance "Altitude" parameter to 0.72 so birds/crickets/insects fade out while wind stays audible.
        ApplyPlanetaryAmbianceAltitudeShift(clientSession, WindOnlySilenceAltitudeValue);
        PauseInGameMusic(clientSession, pause: true);

        BridgeDiagnosticsLogger.Info(
            "Audio",
            $"Pre-ambush wind-only silence activated for {durationSec:0.0} s (birds/crickets muted, wind preserved).");
        PublishCue(TacticalVocalCatalog.CueKeys.PreAmbushWindSilence);
    }

    private void EndPreAmbushWindSilence(Session? clientSession)
    {
        if (!_preAmbushSilenceActive) return;
        _preAmbushSilenceActive = false;
        _lastSilenceEndedUtc = DateTime.UtcNow;

        ApplyPlanetaryAmbianceAltitudeShift(clientSession, 0f);
        PauseInGameMusic(clientSession, pause: false);
    }

    private void ApplyPlanetaryAmbianceAltitudeShift(Session? clientSession, float targetAltitudeValue)
    {
        try
        {
            var dm = Singleton<DefinitionManager>.Instance;
            if (dm is not null)
            {
                Guid[] ambianceGuids =
                [
                    Se2DefinitionHelper.VanillaGuids.VerdureAmbianceAudio,
                    Se2DefinitionHelper.VanillaGuids.KemikAmbianceAudio
                ];

                foreach (var guid in ambianceGuids)
                {
                    var def = Se2DefinitionHelper.TryGetDef<Definition>(dm, guid);
                    if (def is not null)
                    {
                        _snapshots.SnapshotAndSet(def, "LowAltitudeValue", targetAltitudeValue);
                    }
                }
            }

            if (clientSession is { IsUnloading: false })
            {
                var localAudio = Se2WorldContextScanner.TryFindComponent<LocalAudioEffectsSessionComponent>(clientSession);
                if (localAudio is not null &&
                    LocalAudioEventInstanceField?.GetValue(localAudio) is IAudioEventInstance audioInst)
                {
                    if (!_loggedAmbianceParams)
                    {
                        _loggedAmbianceParams = true;
                        var names = new List<string>();
                        foreach (var p in audioInst.Parameters)
                        {
                            names.Add(p.ToString() ?? string.Empty);
                        }

                        BridgeDiagnosticsLogger.Info(
                            "Audio",
                            $"LocalAudioEffects active ambiance parameters: [{string.Join(", ", names)}].");
                    }

                    audioInst.TrySetParameterFromString("Altitude", targetAltitudeValue);
                }
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Audio", "Could not shift planetary ambiance Altitude parameter.", ex);
        }
    }

    private void TickNightStalkerSpatialFoley(
        Se2WorldContextScanner.PlayerContextInfo player,
        IReadOnlyList<CharacterLifeComponent> hostiles,
        bool isDarkOrStealth,
        bool inLoudFirefight,
        DateTime now,
        Random rng)
    {
        if (!_settings.EnableNightStalkerSpatialAudio || !isDarkOrStealth || !player.PlayerPosition.HasValue || now < _nextStalkerFoleyAtUtc)
        {
            return;
        }

        if (inLoudFirefight && !_preAmbushSilenceActive)
        {
            return;
        }

        var playerPos = player.PlayerPosition.Value;
        WorldTransform? stalkerTransform = null;
        var stalkerDist = double.PositiveInfinity;

        for (var i = 0; i < hostiles.Count; i++)
        {
            var e = hostiles[i].Entity;
            if (e is null || !Se2WorldContextScanner.TryReadWorldTransform(e, out var wt)) continue;
            var dist = Se2DefinitionHelper.DistanceBetween(playerPos, wt.Position);
            if (dist is >= 14.0 and <= 48.0 && dist < stalkerDist)
            {
                stalkerDist = dist;
                stalkerTransform = wt;
            }
        }

        if (!stalkerTransform.HasValue) return;

        var useWhisper = stalkerDist <= 24.0 && rng.NextDouble() < 0.30;
        var eventPath = useWhisper
            ? NightStalkerFemaleWhisperEvents[rng.Next(NightStalkerFemaleWhisperEvents.Length)]
            : NightStalkerFoleyEvents[rng.Next(NightStalkerFoleyEvents.Length)];

        var volume = useWhisper ? 0.55f : (float)(0.40 + rng.NextDouble() * 0.18);
        PlayInGameSpatialEvent(eventPath, stalkerTransform.Value, volume);

        if (stalkerDist <= 34.0 && rng.NextDouble() < 0.35)
        {
            PublishCue(TacticalVocalCatalog.CueKeys.NightStalkerAnomaly, isPilotingGrid: player.PilotedGrid is not null);
        }

        _nextStalkerFoleyAtUtc = now.AddSeconds(9.0 + rng.NextDouble() * 8.0);
    }

    private void TickPeriodicCombatBarks(
        Session? serverSession,
        IReadOnlyList<CharacterLifeComponent> hostiles,
        bool inCombat,
        Func<Entity, bool>? isFriendlyWingman,
        Random rng)
    {
        if (!_settings.EnableEnhancedNpcVoiceBarks || !inCombat || serverSession is null || serverSession.IsUnloading)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (now < _nextBarkAllowedAtUtc || hostiles.Count == 0) return;

        Entity? speaker = null;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var candidate = hostiles[rng.Next(hostiles.Count)].Entity;
            if (candidate is not null && (isFriendlyWingman is null || !isFriendlyWingman(candidate)))
            {
                speaker = candidate;
                break;
            }
        }

        if (speaker is not null)
        {
            // Weight >= 50% of ambient enemy combat vocalizations toward female 3D FMOD combat barks so combat isn't male-only.
            if (rng.NextDouble() < 0.50 && Se2WorldContextScanner.TryReadWorldTransform(speaker, out var speakerWt))
            {
                var femaleEvent = EnemyFemaleCombatBarkEvents[rng.Next(EnemyFemaleCombatBarkEvents.Length)];
                PlayInGameSpatialEvent(femaleEvent, speakerWt, 0.78f);
            }
            else
            {
                string[] barks = ["Alert", "Cautious", "TakingFire"];
                TriggerBarkOnEntity(serverSession, speaker, barks[rng.Next(barks.Length)]);
            }
        }

        _nextBarkAllowedAtUtc = now.AddSeconds(13.0 + rng.NextDouble() * 9.0);
    }

    private void TickSuitCriticalTelemetry(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        bool combatActive,
        DateTime now)
    {
        if (!combatActive || serverSession is null || !player.PlayerPosition.HasValue) return;

        var playerEntity = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition);
        if (playerEntity is null) return;

        if (now >= _nextSuitHealthWarnUtc)
        {
            var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(playerEntity);
            if (life is not null && life.IsAlive && life.MaxHealth > 1f && (life.Health / life.MaxHealth) <= 0.28f)
            {
                _nextSuitHealthWarnUtc = now.AddSeconds(45.0);
                PublishCue(TacticalVocalCatalog.CueKeys.SuitCriticalHealth, isPilotingGrid: player.PilotedGrid is not null);
            }
        }

        if (now >= _nextSuitHydroWarnUtc)
        {
            var dm = Singleton<DefinitionManager>.Instance;
            var stats = Se2DefinitionHelper.FindComponentOnEntity<StatCollectionComponent>(playerEntity);
            var hydroDef = dm is not null ? Se2DefinitionHelper.TryGetDef<StatDefinition>(dm, Se2DefinitionHelper.VanillaGuids.HydrogenStat) : null;
            if (stats is not null && hydroDef is not null && stats.TryGetStat(hydroDef) is { } stat && hydroDef.MaxValue > 1f)
            {
                if ((stat.Value / hydroDef.MaxValue) <= 0.15f)
                {
                    _nextSuitHydroWarnUtc = now.AddSeconds(50.0);
                    PublishCue(TacticalVocalCatalog.CueKeys.SuitLowHydrogen, isPilotingGrid: player.PilotedGrid is not null);
                }
            }
        }
    }

    private void PlayPairedInGameHudEvent(string cueKey)
    {
        switch (cueKey)
        {
            case TacticalVocalCatalog.CueKeys.ArtilleryInbound:
            case TacticalVocalCatalog.CueKeys.RequisitionArtillerySplash:
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlockAlert_0505_6", 0.65f);
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlock_voc_WarningWarheadActivated", 0.72f);
                break;
            case TacticalVocalCatalog.CueKeys.EvacuationFailed:
            case TacticalVocalCatalog.CueKeys.EvacuationCountdown30:
            case TacticalVocalCatalog.CueKeys.EvacuationCountdown10:
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlockAlert_0505_8", 0.75f);
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlock_voc_WarningWarheadActivated", 0.78f);
                break;
            case TacticalVocalCatalog.CueKeys.EvacuationCountdown120:
            case TacticalVocalCatalog.CueKeys.EvacuationCountdown60:
                PlayInGameHudEvent("event:/UI/SoundBlock/Warning", 0.70f);
                break;
            case TacticalVocalCatalog.CueKeys.RocketsInbound:
            case TacticalVocalCatalog.CueKeys.ShipCombatEvasive:
                PlayInGameHudEvent("event:/UI/SoundBlock/Warning", 0.68f);
                break;
            case TacticalVocalCatalog.CueKeys.GrenadeInbound:
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlockAlert_0505_3", 0.65f);
                break;
            case TacticalVocalCatalog.CueKeys.JetpackHostileInbound:
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlockAlert_0505_5", 0.65f);
                break;
            case TacticalVocalCatalog.CueKeys.BackpackMalfunction:
                PlayInGameHudEvent("event:/UI/gps_create", 0.58f);
                break;
            case TacticalVocalCatalog.CueKeys.RedAlertBattleStations:
            case TacticalVocalCatalog.CueKeys.EvacuationStarted:
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlockAlert_0505_7", 0.65f);
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlock_voc_HostileTargetDetected", 0.75f);
                break;
            case TacticalVocalCatalog.CueKeys.BogiesApproaching:
            case TacticalVocalCatalog.CueKeys.ReconScoutSpotted:
            case TacticalVocalCatalog.CueKeys.NemesisArrived:
                PlayInGameHudEvent("event:/UI/gps_create", 0.60f);
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlock_voc_HostileTargetDetected", 0.72f);
                break;
            case TacticalVocalCatalog.CueKeys.DropPodsAndAirborne:
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlockAlert_0505_4", 0.65f);
                break;
            case TacticalVocalCatalog.CueKeys.SabotageAndAntennaHack:
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlock_voc_UnauthorizedAccessDetected", 0.75f);
                break;
            case TacticalVocalCatalog.CueKeys.TurretsEngaging:
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlock_voc_TurretsOnline", 0.65f);
                break;
            case TacticalVocalCatalog.CueKeys.TurretsOffline:
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlock_voc_TurretsOffline", 0.70f);
                break;
            case TacticalVocalCatalog.CueKeys.SuitLowHydrogen:
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlock_voc_HydrogenLow", 0.70f);
                break;
            case TacticalVocalCatalog.CueKeys.WingmanDeployed:
            case TacticalVocalCatalog.CueKeys.RequisitionWingman:
            case TacticalVocalCatalog.CueKeys.VipBoarded:
                PlayInGameHudEvent("event:/UI/SoundBlock/SoundBlock_voc_FriendlyTargetDetected", 0.65f);
                break;
            case TacticalVocalCatalog.CueKeys.VipRescued:
            case TacticalVocalCatalog.CueKeys.EvacuationSucceeded:
            case TacticalVocalCatalog.CueKeys.RequisitionSupplyDrop:
            case TacticalVocalCatalog.CueKeys.RequisitionOrbitalSmoke:
                PlayInGameHudEvent("event:/UI/gps_create", 0.58f);
                break;
            case TacticalVocalCatalog.CueKeys.SectorAllClear:
                // Intentionally omit SoundBlock_voc_ConnectionEstablished here so SectorAllClear never sounds like a delayed companion link message.
                break;
        }
    }

    private IAudioManager? TryResolveAudioManager()
    {
        var client = TryResolveLiveClientSession();
        if (client is null) return null;

        var direct = Se2WorldContextScanner.TryFindComponent<IAudioManager>(client);
        if (direct is not null) return direct;

        var localAudio = Se2WorldContextScanner.TryFindComponent<LocalAudioEffectsSessionComponent>(client);
        if (localAudio is not null && LocalAudioManagerField?.GetValue(localAudio) is IAudioManager localMgr)
        {
            return localMgr;
        }

        var expEffects = Se2WorldContextScanner.TryFindComponent<ExplosionEffectsSessionComponent>(client);
        return expEffects is not null ? ExplosionEffectsAudioManagerField?.GetValue(expEffects) as IAudioManager : null;
    }

    private Session? TryResolveLiveClientSession()
    {
        var client = _lastClientSession;
        if (client is null || client.IsUnloading)
        {
            client = Se2WorldContextScanner.TryGetActiveClientSession(Se2WorldContextScanner.TryResolveGameCoreScene());
            if (client is { IsUnloading: false })
            {
                _lastClientSession = client;
            }
        }

        return client is { IsUnloading: false } ? client : null;
    }

    private WorldTransform ResolveAudioListenerTransform(IAudioManager audio)
    {
        try
        {
            var mgrType = audio.GetType();
            if (!ReferenceEquals(_cachedAudioManagerType, mgrType))
            {
                _cachedAudioManagerType = mgrType;
                _cachedAudioManagerListenerTransformProp = mgrType.GetProperty(
                    "ListenerTransform",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            }

            if (_cachedAudioManagerListenerTransformProp?.GetValue(audio) is WorldTransform listenerWt)
            {
                return listenerWt;
            }
        }
        catch
        {
        }

        var client = TryResolveLiveClientSession();
        if (client is not null)
        {
            try
            {
                var clientPlayers = Se2WorldContextScanner.TryFindComponent<ClientPlayersSessionComponent>(client);
                var camEntity = clientPlayers?.LocalPlayerController?.CameraSystem?.RenderCameraEntity;
                if (camEntity is not null && Se2WorldContextScanner.TryReadWorldTransform(camEntity, out var camWt))
                {
                    return camWt;
                }
            }
            catch
            {
            }
        }

        return WorldTransform.Identity;
    }

    private bool TryPlayDirectFmodSpatialOneShot(
        string eventPath,
        WorldTransform worldTransform,
        float volume,
        float? explosionIntensity = null)
    {
        try
        {
            var audio = TryResolveAudioManager();
            if (audio is null || !audio.IsLoaded) return false;

            var evt = audio.GetEventFromPath(eventPath);
            var descNullable = audio.GetEventDescription(evt);
            if (!descNullable.HasValue || !descNullable.Value.isValid())
            {
                return false;
            }

            var desc = descNullable.Value;
            if (desc.createInstance(out var inst) != RESULT.OK || !inst.isValid())
            {
                return false;
            }

            try
            {
                var listenerWt = ResolveAudioListenerTransform(audio);
                var rel = WorldTransform.GetRelativeTransform(worldTransform, listenerWt);
                var fwd = rel.Orientation.GetForward();
                var up = rel.Orientation.GetUp();

                if (fwd.LengthSquared() < 1e-4f)
                {
                    fwd = new Vector3(0f, 0f, -1f);
                }
                else
                {
                    fwd = Vector3.Normalize(fwd);
                }

                up -= fwd * Vector3.Dot(up, fwd);
                if (up.LengthSquared() < 1e-4f)
                {
                    var refAxis = MathF.Abs(fwd.Y) < 0.9f ? Vector3.Up : Vector3.Right;
                    up = Vector3.Normalize(refAxis - (fwd * Vector3.Dot(refAxis, fwd)));
                }
                else
                {
                    up = Vector3.Normalize(up);
                }

                var attrs = new ATTRIBUTES_3D
                {
                    position = new VECTOR
                    {
                        x = (float)rel.Position.X,
                        y = (float)rel.Position.Y,
                        z = (float)rel.Position.Z
                    },
                    velocity = default,
                    forward = new VECTOR { x = fwd.X, y = fwd.Y, z = fwd.Z },
                    up = new VECTOR { x = up.X, y = up.Y, z = up.Z }
                };

                _ = inst.set3DAttributes(attrs);
                var distMeters = (float)rel.Position.Length();
                _ = inst.setParameterByName("Distance", distMeters, ignoreseekspeed: true);
                if (explosionIntensity.HasValue)
                {
                    _ = inst.setParameterByName("ExplosionIntensity", explosionIntensity.Value, ignoreseekspeed: true);
                }

                _ = inst.setVolume(Math.Clamp(volume, 0.05f, 1.5f));
                return inst.start() == RESULT.OK;
            }
            finally
            {
                _ = inst.release();
            }
        }
        catch
        {
            return false;
        }
    }

    private void PlayInGameHudEvent(string eventPath, float volume)
    {
        try
        {
            var audio = TryResolveAudioManager();
            if (audio is null || !audio.IsLoaded) return;
            var evt = audio.GetEventFromPath(eventPath);
            if (audio is IAudioPlayer player)
            {
                player.PlayOneShot(evt, Math.Clamp(volume, 0.05f, 1.0f), force: true);
            }
        }
        catch
        {
        }
    }

    private void PlayInGameSpatialEvent(string eventPath, WorldTransform worldTransform, float volume)
    {
        if (TryPlayDirectFmodSpatialOneShot(eventPath, worldTransform, Math.Clamp(volume, 0.05f, 1.0f)))
        {
            return;
        }

        try
        {
            var audio = TryResolveAudioManager();
            if (audio is null || !audio.IsLoaded) return;
            var evt = audio.GetEventFromPath(eventPath);
            if (audio is ISpatialAudioPlayer spatial)
            {
                spatial.Play(evt, worldTransform, Math.Clamp(volume, 0.05f, 1.0f));
            }
        }
        catch
        {
        }
    }

    private static string NormalizeLegacyCueKey(string cueKey) => cueKey.Trim() switch
    {
        "PowerSaboteurs" => TacticalVocalCatalog.CueKeys.SabotageAndAntennaHack,
        "AntennaHack" => TacticalVocalCatalog.CueKeys.SabotageAndAntennaHack,
        "frag-throw" => TacticalVocalCatalog.CueKeys.GrenadeInbound,
        "DropPod" or "DropPodInbound" => TacticalVocalCatalog.CueKeys.DropPodsAndAirborne,
        "NightAmbush" => TacticalVocalCatalog.CueKeys.NightStalkerAnomaly,
        "NemesisRetreated" => TacticalVocalCatalog.CueKeys.NemesisRetreating,
        "Requisition_OrbitalSmokeScreen" => TacticalVocalCatalog.CueKeys.RequisitionOrbitalSmoke,
        "Requisition_AlliedSupplyDrop" => TacticalVocalCatalog.CueKeys.RequisitionSupplyDrop,
        "Requisition_WingmanReinforcement" => TacticalVocalCatalog.CueKeys.RequisitionWingman,
        "Requisition_DangerCloseArtillery" => TacticalVocalCatalog.CueKeys.RequisitionArtillerySplash,
        _ => cueKey.Trim()
    };

    private void UpdateInGameCombatMusic(Session? clientSession, bool wantCombatTheme)
    {
        var shouldForceInGame = _settings.MusicMode is CombatMusicMode.ForceInGameCombatTheme or CombatMusicMode.HybridBoth;
        if (!shouldForceInGame)
        {
            if (_combatThemeActive)
            {
                StopInGameCombatMusic(clientSession);
            }

            return;
        }

        if (clientSession is null || clientSession.IsUnloading) return;

        try
        {
            var dm = Singleton<DefinitionManager>.Instance;
            var playlist = Se2DefinitionHelper.TryGetDef<MusicPlaylistDefinition>(dm, Se2DefinitionHelper.VanillaGuids.CombatMusicPlaylist);
            var combatMusicComp = Se2WorldContextScanner.TryFindComponent<CombatMusicSessionComponent>(clientSession);
            var musicController = combatMusicComp is not null
                ? MusicControllerField?.GetValue(combatMusicComp) as IMusicController
                : null;

            if (playlist is null || musicController is null) return;

            if (wantCombatTheme && !_combatThemeActive)
            {
                musicController.PlayMusic(playlist, amount: 1.0f, fastTransition: true);
                _combatThemeActive = true;
            }
            else if (!wantCombatTheme && _combatThemeActive)
            {
                musicController.FinishMusic(playlist, "Intensity", "None");
                _combatThemeActive = false;
            }
        }
        catch
        {
        }
    }

    private static void PauseInGameMusic(Session? clientSession, bool pause)
    {
        if (clientSession is null || clientSession.IsUnloading) return;
        try
        {
            var combatMusicComp = Se2WorldContextScanner.TryFindComponent<CombatMusicSessionComponent>(clientSession);
            var musicController = combatMusicComp is not null
                ? MusicControllerField?.GetValue(combatMusicComp) as IMusicController
                : null;
            if (musicController is null) return;

            if (pause)
            {
                musicController.PauseMusic();
            }
            else
            {
                musicController.ResumeMusic();
            }
        }
        catch
        {
        }
    }

    private void StopInGameCombatMusic(Session? clientSession)
    {
        if (!_combatThemeActive) return;
        _combatThemeActive = false;

        if (clientSession is null) return;
        try
        {
            var dm = Singleton<DefinitionManager>.Instance;
            var playlist = Se2DefinitionHelper.TryGetDef<MusicPlaylistDefinition>(dm, Se2DefinitionHelper.VanillaGuids.CombatMusicPlaylist);
            var combatMusicComp = Se2WorldContextScanner.TryFindComponent<CombatMusicSessionComponent>(clientSession);
            var musicController = combatMusicComp is not null
                ? MusicControllerField?.GetValue(combatMusicComp) as IMusicController
                : null;
            if (playlist is not null && musicController is not null)
            {
                musicController.FinishMusic(playlist, "Intensity", "None");
            }
        }
        catch
        {
        }
    }
}
