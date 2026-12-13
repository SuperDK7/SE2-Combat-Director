namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.FloatingObjects;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2CombatDirector.Contracts.Audio;
using SE2CombatDirector.Contracts.Calculations;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Serialization;

/// <summary>
/// Guided 5-wave "WAR DEMO — Operation: Shock &amp; Awe" showcase director (<c>F-01</c>).
/// Runs strictly on <c>VRageCore.UpdateQueue</c>:
/// - <c>T-15s</c> Prep: clears old plugin NPCs/weather, equips the player with Rifle + Ammo + Medkits, heals to 650 HP,
///   deploys talkative SPERA Buddy <c>Valkyrie-1</c>, and triggers the Male Wave Announcer briefing.
/// - 5 Showcase Waves (<c>1 minute</c> active per wave, strictly <c>&lt;= 12</c> NPCs max) separated by a
///   <c>30-second</c> clear &amp; resupply cooldown cycle between waves.
/// - Weather &amp; fog stay 100% clear during early waves (1–2) and roll randomly per wave (50% chance) only in later
///   waves (3–5), clearing completely back to crisp visibility as soon as that wave ends.
/// </summary>
internal sealed class WarDemoDirector
{
    public const int TotalStages = 5;
    public const double WaveActiveDurationSeconds = 60.0;
    public const double CooldownDurationSeconds = 30.0;
    private const double CycleStrideSeconds = WaveActiveDurationSeconds + CooldownDurationSeconds; // 90 s per wave+cooldown cycle
    private const double ThreatPreviewLeadSeconds = 6.0;
    private const double WeatherRollLeadSeconds = 9.0;
    private const double LaterWaveWeatherChance = 0.50;
    private const double WaveSurroundExplosionChance = 0.50;
    private const double SurroundAnnouncementDelaySeconds = 3.2;
    private const float LaterWaveFogMultiplier = 1.28f;

    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly SmokeAndWeatherDirector _smokeAndWeather;
    private readonly GrenadeSupport _grenadeSupport;
    private readonly WaveDirector _waveDirector;
    private readonly ParatrooperController _paratrooperController;
    private readonly SupplyDropController _supplyDropController;
    private readonly BossController _bossController;
    private readonly WingmanCompanionController _wingmanController;

    private bool _isActive;
    private bool _isInCooldown;
    private DateTime _goTimeUtc;
    private int _activeWaveNumber;
    private int _previewAnnouncedForWave;
    private int _weatherEvaluatedForWave;
    private int _cooldownEnteredAfterWave;
    private double _nextWaveExplosionAtOffsetSec = 10.0;
    private bool _activeWaveHasWeather;
    private bool _activeWaveHasSurroundExplosions;
    private bool _anyWaveHadSurroundExplosions;
    private bool _surroundAnnouncementPending;
    private int? _countdownSecondsRemaining;
    private string? _statusText;
    private Entity? _starterCrateEntity;

    public WarDemoDirector(
        NpcDefinitionPatcher npcPatcher,
        SmokeAndWeatherDirector smokeAndWeather,
        GrenadeSupport grenadeSupport,
        WaveDirector waveDirector,
        ParatrooperController paratrooperController,
        SupplyDropController supplyDropController,
        BossController bossController,
        WingmanCompanionController wingmanController)
    {
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
        _smokeAndWeather = smokeAndWeather ?? throw new ArgumentNullException(nameof(smokeAndWeather));
        _grenadeSupport = grenadeSupport ?? throw new ArgumentNullException(nameof(grenadeSupport));
        _waveDirector = waveDirector ?? throw new ArgumentNullException(nameof(waveDirector));
        _paratrooperController = paratrooperController ?? throw new ArgumentNullException(nameof(paratrooperController));
        _supplyDropController = supplyDropController ?? throw new ArgumentNullException(nameof(supplyDropController));
        _bossController = bossController ?? throw new ArgumentNullException(nameof(bossController));
        _wingmanController = wingmanController ?? throw new ArgumentNullException(nameof(wingmanController));
    }

    public bool IsActive => _isActive;

    public bool IsInCooldownPhase => _isActive && _isInCooldown;

    public int CurrentStage => _activeWaveNumber;

    public int? CountdownSecondsRemaining => _isActive ? _countdownSecondsRemaining : null;

    public string? StatusText => _isActive ? _statusText : null;

    public event Action<string, TacticalVoicePersona?, string?>? DemoCueRaised;

    public event Action<Session>? DemoSequenceCompleted;

    public (bool Ok, string Message) Start(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile demoProfile,
        int countdownSeconds,
        Random rng)
    {
        ArgumentNullException.ThrowIfNull(demoProfile);

        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Load into a Space Engineers 2 world first before starting WAR DEMO.");
        }

        CloseStarterCrate(serverSession);
        _smokeAndWeather.ClearWeather(serverSession);

        var clampedCountdown = Math.Clamp(countdownSeconds, 8, 30);
        var serverPlayerChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition)
                               ?? player.CharacterEntity;

        // 1. Heal player to full 650 HP and stock Rifle, Ammo, Medkits, Fuel, Batteries & Grenades before combat begins.
        HealPlayerToFull(serverPlayerChar);
        var loadoutSummary = ProvisionStarterLoadout(serverSession, player, serverPlayerChar);

        // 2. Deploy Valkyrie-1 immediately beside the player without duplicate deploy chatter.
        _wingmanController.DespawnWingmenNow(serverSession);
        var (wingOk, _) = _wingmanController.SpawnWingmanNow(
            serverSession,
            clientSession,
            player,
            demoProfile.Campaign.Wingman,
            rng,
            suppressDeployCue: true);
        _wingmanController.SuppressGenericChatterForSeconds(3.5);

        // 2b. Drop a pre-Wave-1 Supply Air-Drop pod right in the player's forward view during the prep countdown.
        _supplyDropController.ClearActiveDrops(serverSession);
        var prepPos = player.PlayerPosition.Value;
        var prepUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, prepPos, player);
        var prepSheltered = Se2DefinitionHelper.HasOverheadCover(serverSession, prepPos, prepUp);
        var prepSupplyArgs = BuildJsonArgs(new
        {
            minDistanceMeters = prepSheltered ? 14.0 : 18.0,
            maxDistanceMeters = prepSheltered ? 22.0 : 28.0
        });
        _supplyDropController.SpawnSupplyDropNow(serverSession, clientSession, player, demoProfile, prepSupplyArgs, rng);

        _isActive = true;
        _isInCooldown = true;
        _goTimeUtc = DateTime.UtcNow.AddSeconds(clampedCountdown);
        _activeWaveNumber = 0;
        _previewAnnouncedForWave = 0;
        _weatherEvaluatedForWave = 0;
        _cooldownEnteredAfterWave = 0;
        _nextWaveExplosionAtOffsetSec = 10.0;
        _activeWaveHasWeather = false;
        _activeWaveHasSurroundExplosions = false;
        _anyWaveHadSurroundExplosions = false;
        _surroundAnnouncementPending = false;
        _countdownSecondsRemaining = clampedCountdown;
        _statusText = $"WAR DEMO T-{clampedCountdown}s — Rifle & Medkits ready! Equip weapon!";

        RaiseDemoCue(TacticalVocalCatalog.CueKeys.WarDemoAnnouncePrep, TacticalVoicePersona.WarAnnouncerMale);

        var summary = wingOk
            ? $"WAR DEMO armed ({clampedCountdown}s prep). {loadoutSummary} Valkyrie-1 deployed — Alt+Tab into SE2 and equip your Rifle!"
            : $"WAR DEMO armed ({clampedCountdown}s prep). {loadoutSummary} Alt+Tab into SE2 and equip your Rifle!";
        BridgeDiagnosticsLogger.Info("WarDemo", summary);
        return (true, summary);
    }

    public (bool Ok, string Message) Stop(Session? serverSession = null)
    {
        if (!_isActive)
        {
            return (true, "No active WAR DEMO sequence running.");
        }

        _grenadeSupport.StopSurroundExplosionTest();
        _smokeAndWeather.ClearWeather(serverSession);
        _smokeAndWeather.RemoveAllSmokeAndEffects(serverSession);
        _supplyDropController.ClearActiveDrops(serverSession);
        _npcPatcher.DespawnPluginNpcs(serverSession);
        CloseStarterCrate(serverSession);
        Reset();
        BridgeDiagnosticsLogger.Info("WarDemo", "WAR DEMO sequence stopped by user; cleared active demo NPCs and weather.");
        return (true, "Stopped active WAR DEMO sequence and cleared demo battlefield.");
    }

    public void Reset()
    {
        _isActive = false;
        _isInCooldown = false;
        _activeWaveNumber = 0;
        _previewAnnouncedForWave = 0;
        _weatherEvaluatedForWave = 0;
        _cooldownEnteredAfterWave = 0;
        _nextWaveExplosionAtOffsetSec = 16.0;
        _activeWaveHasWeather = false;
        _activeWaveHasSurroundExplosions = false;
        _anyWaveHadSurroundExplosions = false;
        _surroundAnnouncementPending = false;
        _countdownSecondsRemaining = null;
        _statusText = null;
        _starterCrateEntity = null;
    }

    public void ProcessRuntimeTick(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile activeProfile,
        Random rng)
    {
        if (!_isActive || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return;
        }

        var elapsed = (DateTime.UtcNow - _goTimeUtc).TotalSeconds;

        // Phase 0: 15-second pre-combat prep & equip window (T-15s -> T-0s)
        if (elapsed < 0.0)
        {
            _isInCooldown = true;
            var rem = Math.Max(1, (int)Math.Ceiling(-elapsed));
            _countdownSecondsRemaining = rem;
            _statusText = $"PREP T-{rem}s — Equip Rifle! Next: Ghost Snipers & Pincer Squad";

            if (_previewAnnouncedForWave < 1 && elapsed >= -ThreatPreviewLeadSeconds)
            {
                _previewAnnouncedForWave = 1;
                AnnounceIncomingWaveThreat(upcomingWave: 1);
            }

            return;
        }

        // Total runtime across 5 waves (60 s active + 30 s cooldown = 90 s/cycle):
        // Wave 1:   0.. 60s | Cooldown 1:  60.. 90s
        // Wave 2:  90..150s | Cooldown 2: 150..180s
        // Wave 3: 180..240s | Cooldown 3: 240..270s
        // Wave 4: 270..330s | Cooldown 4: 330..360s
        // Wave 5: 360..420s | Complete at 420s
        var totalDemoDurationSeconds = ((TotalStages - 1) * CycleStrideSeconds) + WaveActiveDurationSeconds;
        if (elapsed >= totalDemoDurationSeconds)
        {
            CompleteDemo(serverSession);
            return;
        }

        var cycleIndex = Math.Clamp((int)Math.Floor(elapsed / CycleStrideSeconds), 0, TotalStages - 1);
        var currentWave = cycleIndex + 1;
        var offsetInCycle = elapsed - (cycleIndex * CycleStrideSeconds);

        // Active 1-minute showcase wave window (0..60s of cycle)
        if (offsetInCycle < WaveActiveDurationSeconds)
        {
            _isInCooldown = false;
            _countdownSecondsRemaining = null;

            if (_activeWaveNumber < currentWave)
            {
                _activeWaveNumber = currentWave;
                _nextWaveExplosionAtOffsetSec = 8.0 + (rng.NextDouble() * 5.0);
                LaunchShowcaseWave(currentWave, serverSession, clientSession, player, activeProfile, rng);
            }

            if (_surroundAnnouncementPending && offsetInCycle >= SurroundAnnouncementDelaySeconds)
            {
                _surroundAnnouncementPending = false;
                _wingmanController.SuppressGenericChatterForSeconds(3.5);
                RaiseDemoCue(
                    TacticalVocalCatalog.CueKeys.WarDemoAnnounceSurroundExplosions,
                    TacticalVoicePersona.WarAnnouncerMale);
            }

            // Fire periodic downward rocket strikes every ~11-16s throughout active waves that do NOT have
            // 360-degree surround explosions enabled (avoids RocketExplosion singleton override contention).
            if (!_activeWaveHasSurroundExplosions &&
                offsetInCycle >= _nextWaveExplosionAtOffsetSec &&
                offsetInCycle <= WaveActiveDurationSeconds - 6.0)
            {
                _nextWaveExplosionAtOffsetSec = offsetInCycle + 11.0 + (rng.NextDouble() * 5.0);
                _grenadeSupport.TriggerDownwardRocketExplosionAction(serverSession, clientSession, player, activeProfile, rng, announceInbound: false);
            }

            var waveSecLeft = Math.Max(1, (int)Math.Ceiling(WaveActiveDurationSeconds - offsetInCycle));
            var weatherTag = _activeWaveHasWeather ? " · Storm/Fog" : string.Empty;
            var surroundTag = _activeWaveHasSurroundExplosions ? " · 360° Blasts" : string.Empty;
            _statusText = $"Wave {currentWave}/{TotalStages} ({FormatMmSs(waveSecLeft)} left) — {GetWaveLabel(currentWave)}{weatherTag}{surroundTag}";
            return;
        }

        // 30-second clear & cooldown breather between waves (60..90s of cycle, waves 1..4)
        _isInCooldown = true;
        var cooldownRemaining = CycleStrideSeconds - offsetInCycle;
        var cooldownSecLeft = Math.Max(1, (int)Math.Ceiling(cooldownRemaining));
        _countdownSecondsRemaining = cooldownSecLeft;

        if (_cooldownEnteredAfterWave < currentWave)
        {
            _cooldownEnteredAfterWave = currentWave;
            EnterCooldownAndResupply(currentWave, serverSession, clientSession, player, activeProfile, rng);
        }

        var nextWave = currentWave + 1;
        _statusText = $"Cooldown ({cooldownSecLeft}s) — Area Cleared · Next: Wave {nextWave} {GetWaveLabel(nextWave)}";

        // Later waves only (Waves 3, 4, 5): randomly decide per wave whether storm + fog rolls in for that 2-minute wave!
        if (nextWave >= 3 && _weatherEvaluatedForWave < nextWave && cooldownRemaining <= WeatherRollLeadSeconds)
        {
            _weatherEvaluatedForWave = nextWave;
            EvaluateRandomLaterWaveWeather(nextWave, serverSession, player, rng);
        }

        // 6 seconds before the next wave spawns: clearly announce what incoming threat is about to appear!
        if (_previewAnnouncedForWave < nextWave && cooldownRemaining <= ThreatPreviewLeadSeconds)
        {
            _previewAnnouncedForWave = nextWave;
            AnnounceIncomingWaveThreat(nextWave);
        }
    }

    private void LaunchShowcaseWave(
        int waveNumber,
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile activeProfile,
        Random rng)
    {
        var serverPlayerChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition)
                               ?? player.CharacterEntity;
        HealPlayerToFull(serverPlayerChar);
        _wingmanController.SuppressGenericChatterForSeconds(3.5);

        var announceCue = waveNumber switch
        {
            1 => TacticalVocalCatalog.CueKeys.WarDemoAnnounceWave1,
            2 => TacticalVocalCatalog.CueKeys.WarDemoAnnounceWave2,
            3 => TacticalVocalCatalog.CueKeys.WarDemoAnnounceWave3,
            4 => TacticalVocalCatalog.CueKeys.WarDemoAnnounceWave4,
            _ => TacticalVocalCatalog.CueKeys.WarDemoAnnounceWave5
        };
        RaiseDemoCue(announceCue, TacticalVoicePersona.WarAnnouncerMale);

        // Randomly enable zero-crater, grid-safe 360-degree surround explosions on showcase waves
        // (50% chance per wave, guaranteed at least once by Wave 4 so players always experience it).
        _grenadeSupport.StopSurroundExplosionTest();
        var rollSurround = rng.NextDouble() < WaveSurroundExplosionChance ||
                           (waveNumber == 4 && !_anyWaveHadSurroundExplosions);
        _activeWaveHasSurroundExplosions = false;
        _surroundAnnouncementPending = false;

        var playerPos = player.PlayerPosition!.Value;
        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, playerPos, player);
        var isSheltered = Se2DefinitionHelper.HasOverheadCover(serverSession, playerPos, localUp);

        switch (waveNumber)
        {
            case 1:
            {
                var minR = isSheltered ? 16.0 : 36.0;
                var maxR = isSheltered ? 28.0 : 56.0;
                var sniperMin = isSheltered ? 26.0 : 75.0;
                var sniperMax = isSheltered ? 38.0 : 100.0;
                var waveArgs = BuildJsonArgs(new
                {
                    count = 7,
                    formation = "Pincer",
                    target = "Player",
                    minRadiusMeters = minR,
                    maxRadiusMeters = maxR,
                    allowGhostSnipers = false
                });
                _waveDirector.TriggerWaveNow(serverSession, clientSession, player, activeProfile, waveArgs, rng);
                var snipersQueued = EnqueueDedicatedStandoffGhostSnipers(serverSession, player, sniperCount: 3, minDistanceMeters: sniperMin, maxDistanceMeters: sniperMax, rng);
                if (!rollSurround)
                {
                    _grenadeSupport.TriggerDownwardRocketExplosionAction(serverSession, clientSession, player, activeProfile, rng, announceInbound: false);
                }
                BridgeDiagnosticsLogger.Info("WarDemo", $"Wave 1/5 (60s, clear skies, sheltered={isSheltered}): Launched 7 Pincer Riflemen ({minR:F0}..{maxR:F0}m) + {snipersQueued} Ghost Snipers ({sniperMin:F0}..{sniperMax:F0}m).");
                break;
            }
            case 2:
            {
                if (isSheltered)
                {
                    // Underground/cave fallback: breach directly along the cave (16..28m) instead of dropping on the mountain roof overhead.
                    var breachArgs = BuildJsonArgs(new
                    {
                        count = 10,
                        formation = "Pincer",
                        target = "Player",
                        minRadiusMeters = 16.0,
                        maxRadiusMeters = 28.0,
                        allowGhostSnipers = false
                    });
                    _waveDirector.TriggerWaveNow(serverSession, clientSession, player, activeProfile, breachArgs, rng);
                    BridgeDiagnosticsLogger.Info("WarDemo", "Wave 2/5 (60s, cave/overhead shelter detected): Launched 10 close-quarters Breach Assault Troopers (16..28m).");
                }
                else
                {
                    // Wave 2 (Open sky, 10 NPCs total): 10 Airborne Paratroopers at ~85m altitude in a visible ring (32..54m radius)
                    var dropArgs = BuildJsonArgs(new
                    {
                        count = 10,
                        target = "Player",
                        pattern = "PerimeterCircle",
                        dropHeight = 85.0,
                        minRadiusMeters = 32.0,
                        maxRadiusMeters = 54.0
                    });
                    _paratrooperController.SpawnParatroopersNow(serverSession, clientSession, player, activeProfile, dropArgs, rng);
                    BridgeDiagnosticsLogger.Info("WarDemo", "Wave 2/5 (60s, clear skies): Launched 10 Airborne (~85m) Slow-Descent Paratroopers (32..54m).");
                }
                break;
            }
            case 3:
            {
                var supplyMin = isSheltered ? 14.0 : 24.0;
                var supplyMax = isSheltered ? 22.0 : 36.0;
                var minR = isSheltered ? 16.0 : 38.0;
                var maxR = isSheltered ? 28.0 : 58.0;
                var supplyArgs = BuildJsonArgs(new { minDistanceMeters = supplyMin, maxDistanceMeters = supplyMax });
                _supplyDropController.SpawnSupplyDropNow(serverSession, clientSession, player, activeProfile, supplyArgs, rng);
                var waveArgs = BuildJsonArgs(new
                {
                    count = 10,
                    formation = "Line",
                    target = "Player",
                    minRadiusMeters = minR,
                    maxRadiusMeters = maxR,
                    allowGhostSnipers = false
                });
                _waveDirector.TriggerWaveNow(serverSession, clientSession, player, activeProfile, waveArgs, rng);
                if (!rollSurround)
                {
                    _grenadeSupport.TriggerDownwardRocketExplosionAction(serverSession, clientSession, player, activeProfile, rng, announceInbound: false);
                }
                BridgeDiagnosticsLogger.Info("WarDemo", $"Wave 3/5 (60s, weather={_activeWaveHasWeather}, sheltered={isSheltered}): Launched Contested Supply Air-Drop ({supplyMin:F0}..{supplyMax:F0}m) + 10 Raiders ({minR:F0}..{maxR:F0}m).");
                break;
            }
            case 4:
            {
                var minR = isSheltered ? 16.0 : 36.0;
                var maxR = isSheltered ? 28.0 : 54.0;
                var boatmenQueued = EnqueueMixedBoatmenSquad(serverSession, player, groundCount: 5, jetpackCount: 5, minRadiusMeters: minR, maxRadiusMeters: maxR, rng);
                if (!rollSurround)
                {
                    _grenadeSupport.TriggerDownwardRocketExplosionAction(serverSession, clientSession, player, activeProfile, rng, announceInbound: false);
                }
                BridgeDiagnosticsLogger.Info("WarDemo", $"Wave 4/5 (60s, weather={_activeWaveHasWeather}, sheltered={isSheltered}): Launched {boatmenQueued} Armored Boatmen (5 Ground + 5 Jetpack, {minR:F0}..{maxR:F0}m) + downward rocket strike.");
                break;
            }
            case 5:
            {
                var bossDist = isSheltered ? 22.0 : 48.0;
                var bossArgs = BuildJsonArgs(new { escorts = 6, spawnDistanceMeters = bossDist });
                _bossController.UnleashRamboNow(serverSession, player, activeProfile, bossArgs, rng);
                if (!rollSurround)
                {
                    _grenadeSupport.TriggerDownwardRocketExplosionAction(serverSession, clientSession, player, activeProfile, rng, announceInbound: false);
                }
                BridgeDiagnosticsLogger.Info("WarDemo", $"Wave 5/5 (60s, weather={_activeWaveHasWeather}, sheltered={isSheltered}): Launched Heavy Boatman Commander + 6 Jetpack Escorts (~{bossDist:F0}m).");
                break;
            }
        }

        if (rollSurround)
        {
            var (ok, surroundMsg) = _grenadeSupport.TriggerSurroundExplosionTestAction(serverSession, clientSession, player, rng);
            if (ok)
            {
                _activeWaveHasSurroundExplosions = true;
                _anyWaveHadSurroundExplosions = true;
                _surroundAnnouncementPending = true;
                BridgeDiagnosticsLogger.Info("WarDemo", $"Wave {waveNumber}/5 random 360-degree explosions ACTIVATED: {surroundMsg}");
            }
        }
    }

    private void EnterCooldownAndResupply(
        int completedWave,
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile activeProfile,
        Random rng)
    {
        var clearedNpcs = _npcPatcher.DespawnPluginNpcs(serverSession);
        _grenadeSupport.StopSurroundExplosionTest();
        _supplyDropController.ClearActiveDrops(serverSession);
        _smokeAndWeather.ClearWeather(serverSession);
        _smokeAndWeather.RemoveAllSmokeAndEffects(serverSession);
        _activeWaveHasWeather = false;
        _activeWaveHasSurroundExplosions = false;
        _surroundAnnouncementPending = false;

        var serverPlayerChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition)
                               ?? player.CharacterEntity;
        HealPlayerToFull(serverPlayerChar);
        TopUpPlayerBetweenWaves(serverPlayerChar);

        // Drop a fresh between-waves Supply Air-Drop pod right ahead of the player during the 30s breather.
        if (player.PlayerPosition is { } pPos)
        {
            var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, pPos, player);
            var sheltered = Se2DefinitionHelper.HasOverheadCover(serverSession, pPos, localUp);
            var resupplyArgs = BuildJsonArgs(new
            {
                minDistanceMeters = sheltered ? 14.0 : 18.0,
                maxDistanceMeters = sheltered ? 22.0 : 28.0
            });
            _supplyDropController.SpawnSupplyDropNow(serverSession, clientSession, player, activeProfile, resupplyArgs, rng);
        }

        _wingmanController.SuppressGenericChatterForSeconds(3.5);
        var nextWave = Math.Min(TotalStages, completedWave + 1);
        var spokenCooldown = $"Wave {completedWave} clear! Thirty-second cooldown, supply drop inbound. Next up: wave {nextWave}, {GetAnnouncerWaveSummary(nextWave)}.";
        RaiseDemoCue(TacticalVocalCatalog.CueKeys.WarDemoAnnounceCooldown, TacticalVoicePersona.WarAnnouncerMale, spokenCooldown);
        BridgeDiagnosticsLogger.Info(
            "WarDemo",
            $"Wave {completedWave}/5 finished -> entering 30s clear/cooldown (cleared {clearedNpcs} straggler NPCs, cleared weather/fog, topped up ammo & medkits, dropped resupply pod).");
    }

    private void EvaluateRandomLaterWaveWeather(
        int upcomingWave,
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        // Random per-wave roll (only in later waves 3..5): 50% chance of a 60-second storm + fog for this wave only.
        if (rng.NextDouble() >= LaterWaveWeatherChance)
        {
            _activeWaveHasWeather = false;
            _smokeAndWeather.ClearWeather(serverSession);
            BridgeDiagnosticsLogger.Info("WarDemo", $"Wave {upcomingWave}/5 random weather roll: CLEAR SKIES.");
            return;
        }

        _activeWaveHasWeather = _smokeAndWeather.TriggerTemporaryWeatherShowcase(
            serverSession,
            player,
            durationSeconds: WaveActiveDurationSeconds,
            fogMultiplier: LaterWaveFogMultiplier,
            rng);

        if (_activeWaveHasWeather)
        {
            _wingmanController.SuppressGenericChatterForSeconds(3.5);
            RaiseDemoCue(TacticalVocalCatalog.CueKeys.WingmanStormCallout);
            BridgeDiagnosticsLogger.Info("WarDemo", $"Wave {upcomingWave}/5 random weather roll: STORM & FOG ON (60s, auto-clears on cooldown).");
        }
    }

    private void AnnounceIncomingWaveThreat(int upcomingWave)
    {
        _wingmanController.SuppressGenericChatterForSeconds(3.5);
        var cue = upcomingWave switch
        {
            1 => TacticalVocalCatalog.CueKeys.WingmanSniperCallout,
            2 => TacticalVocalCatalog.CueKeys.WingmanParatrooperCallout,
            3 => TacticalVocalCatalog.CueKeys.WingmanSupplyCallout,
            4 => TacticalVocalCatalog.CueKeys.WingmanGrenadeCallout,
            _ => TacticalVocalCatalog.CueKeys.WingmanBossCallout
        };
        RaiseDemoCue(cue);
    }

    private void CompleteDemo(Session serverSession)
    {
        var clearedNpcs = _npcPatcher.DespawnPluginNpcs(serverSession);
        _grenadeSupport.StopSurroundExplosionTest();
        _supplyDropController.ClearActiveDrops(serverSession);
        _smokeAndWeather.ClearWeather(serverSession);
        _smokeAndWeather.RemoveAllSmokeAndEffects(serverSession);
        CloseStarterCrate(serverSession);

        _activeWaveHasWeather = false;
        _activeWaveHasSurroundExplosions = false;
        _surroundAnnouncementPending = false;
        _isInCooldown = false;
        _countdownSecondsRemaining = null;
        _statusText = "WAR DEMO Complete — Sector Secured!";
        _isActive = false;

        RaiseDemoCue(TacticalVocalCatalog.CueKeys.WarDemoAnnounceComplete, TacticalVoicePersona.WarAnnouncerMale);
        BridgeDiagnosticsLogger.Info("WarDemo", $"WAR DEMO completed all 5 showcase waves (cleared {clearedNpcs} remaining NPCs and restored clear skies).");
        DemoSequenceCompleted?.Invoke(serverSession);
    }

    private string ProvisionStarterLoadout(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Entity? serverPlayerChar)
    {
        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null)
        {
            return "Loadout pending DefinitionManager.";
        }

        var hasRifle = Se2DefinitionHelper.EnsureMinimumInventoryItemCount(serverPlayerChar, dm, Se2DefinitionHelper.VanillaGuids.RifleWeaponItem, 1);
        var hasAmmo = Se2DefinitionHelper.EnsureMinimumInventoryItemCount(serverPlayerChar, dm, Se2DefinitionHelper.VanillaGuids.RifleAmmoItem, 10);
        var hasMedkits = Se2DefinitionHelper.EnsureMinimumInventoryItemCount(serverPlayerChar, dm, Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall, 5);
        _ = Se2DefinitionHelper.EnsureMinimumInventoryItemCount(serverPlayerChar, dm, Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank, 3);
        _ = Se2DefinitionHelper.EnsureMinimumInventoryItemCount(serverPlayerChar, dm, Se2DefinitionHelper.VanillaGuids.ConsumableSuitBattery, 3);
        _ = Se2DefinitionHelper.EnsureMinimumInventoryItemCount(serverPlayerChar, dm, Se2DefinitionHelper.VanillaGuids.FragGrenadeItemDef, 2);
        _ = Se2DefinitionHelper.EnsureMinimumInventoryItemCount(serverPlayerChar, dm, Se2DefinitionHelper.VanillaGuids.FlashGrenadeItemDef, 2);

        if (hasRifle && hasAmmo && hasMedkits)
        {
            BridgeDiagnosticsLogger.Info("WarDemo", "Provisioned starter Rifle, 10x Rifle Ammo, and 5x Medkits directly into player inventory.");
            return "Rifle, 10x Ammo & 5x Medkits stocked in your inventory.";
        }

        // Fallback when player's backpack is full of ore/components: drop a Starter Armory Kit 2.5 m directly in front of them!
        if (TrySpawnStarterArmoryCrateInFrontOfPlayer(serverSession, dm, player))
        {
            BridgeDiagnosticsLogger.Info("WarDemo", "Player inventory was full; dropped Starter Armory Crate 2.5 m in front of player.");
            return "Inventory full — dropped Starter Rifle/Ammo/Medkit Crate 2.5 m in front of you!";
        }

        return "Starter combat buffs applied.";
    }

    private static void TopUpPlayerBetweenWaves(Entity? serverPlayerChar)
    {
        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null || !Se2DefinitionHelper.IsEntityActive(serverPlayerChar))
        {
            return;
        }

        _ = Se2DefinitionHelper.EnsureMinimumInventoryItemCount(serverPlayerChar, dm, Se2DefinitionHelper.VanillaGuids.RifleWeaponItem, 1);
        _ = Se2DefinitionHelper.EnsureMinimumInventoryItemCount(serverPlayerChar, dm, Se2DefinitionHelper.VanillaGuids.RifleAmmoItem, 6);
        _ = Se2DefinitionHelper.EnsureMinimumInventoryItemCount(serverPlayerChar, dm, Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall, 3);
        _ = Se2DefinitionHelper.EnsureMinimumInventoryItemCount(serverPlayerChar, dm, Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank, 2);
        _ = Se2DefinitionHelper.EnsureMinimumInventoryItemCount(serverPlayerChar, dm, Se2DefinitionHelper.VanillaGuids.ConsumableSuitBattery, 2);
    }

    private bool TrySpawnStarterArmoryCrateInFrontOfPlayer(
        Session serverSession,
        DefinitionManager dm,
        Se2WorldContextScanner.PlayerContextInfo player)
    {
        if (!player.PlayerPosition.HasValue) return false;
        var floatingSpawner = Se2WorldContextScanner.TryFindComponent<FloatingObjectSpawnerSessionComponent>(serverSession);
        if (floatingSpawner is null) return false;

        var stacks = new List<InventoryObjectBuilder.ItemStackSerializable>();
        TryAddSerializableStack(stacks, dm, Se2DefinitionHelper.VanillaGuids.RifleWeaponItem, 1);
        TryAddSerializableStack(stacks, dm, Se2DefinitionHelper.VanillaGuids.RifleAmmoItem, 10);
        TryAddSerializableStack(stacks, dm, Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall, 5);
        TryAddSerializableStack(stacks, dm, Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank, 3);
        TryAddSerializableStack(stacks, dm, Se2DefinitionHelper.VanillaGuids.ConsumableSuitBattery, 3);
        if (stacks.Count == 0) return false;

        var origin = player.PlayerPosition.Value;
        var crateTransform = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
            serverSession,
            player,
            origin,
            origin,
            offsetX: 2.5,
            offsetZ: 0.0,
            heightAboveSurface: 0.45);

        try
        {
            _starterCrateEntity = floatingSpawner.TrySpawnContainer(new IFloatingObjectSpawner.ContainerParameters
            {
                Items = stacks,
                Transform = crateTransform,
                ContainerName = "WAR DEMO Armory Kit",
                OverrideDespawnTime = TimeSpan.FromSeconds(240.0)
            });
            return Se2DefinitionHelper.IsEntityActive(_starterCrateEntity);
        }
        catch
        {
            return false;
        }
    }

    private void CloseStarterCrate(Session? serverSession)
    {
        if (serverSession is not null && Se2DefinitionHelper.IsEntityActive(_starterCrateEntity))
        {
            try
            {
                var inv = Se2DefinitionHelper.FindComponentOnEntity<InventoryComponent>(_starterCrateEntity!);
                inv?.RemoveAllItems();
                Se2DefinitionHelper.SafeCloseServerEntity(serverSession, _starterCrateEntity);
            }
            catch
            {
            }
        }

        _starterCrateEntity = null;
    }

    private static void TryAddSerializableStack(
        List<InventoryObjectBuilder.ItemStackSerializable> target,
        DefinitionManager dm,
        Guid itemGuid,
        int count)
    {
        if (count <= 0) return;
        if (Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, itemGuid) is { } def)
        {
            var stack = new ItemStack(def, FixedPoint.MultiplySafe(FixedPoint.One, count));
            target.Add(new InventoryObjectBuilder.ItemStackSerializable(stack));
        }
    }

    private void RaiseDemoCue(
        string cueKey,
        TacticalVoicePersona persona = TacticalVoicePersona.ValkyrieFemaleSwat,
        string? customSpokenText = null) =>
        DemoCueRaised?.Invoke(cueKey, persona, customSpokenText);

    private static JsonElement BuildJsonArgs<T>(T payload) =>
        JsonSerializer.SerializeToElement(payload, CombatJsonOptions.Compact);

    private static string GetWaveLabel(int waveNumber) => waveNumber switch
    {
        1 => "Ghost Snipers & Pincer Squad",
        2 => "Airborne Jetpack Paratroopers",
        3 => "Contested Supply Drop & Raiders",
        4 => "Ground & Jetpack Boatmen Assault",
        _ => "Heavy Boatman Commander Finale"
    };

    private static string GetAnnouncerWaveSummary(int waveNumber) => waveNumber switch
    {
        1 => "pincer riflemen and three Ghost Snipers",
        2 => "ten airborne paratroopers",
        3 => "contested supply air-drop and ten raiders",
        4 => "heavy ground and jetpack Boatmen",
        _ => "heavy Boatman Commander and six escort guards"
    };

    private static string FormatMmSs(int totalSeconds)
    {
        var mins = totalSeconds / 60;
        var secs = totalSeconds % 60;
        return $"{mins}:{secs:00}";
    }

    private int EnqueueMixedBoatmenSquad(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        int groundCount,
        int jetpackCount,
        double minRadiusMeters,
        double maxRadiusMeters,
        Random rng)
    {
        if (!player.PlayerPosition.HasValue)
        {
            return 0;
        }

        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null)
        {
            return 0;
        }

        var total = Math.Max(0, groundCount) + Math.Max(0, jetpackCount);
        if (total == 0)
        {
            return 0;
        }

        var origin = player.PlayerPosition.Value;
        var offsets = CombatDirectorMath.ComputeWaveSpawnOffsets(
            WaveFormationMode.Surround360,
            total,
            minRadiusMeters,
            maxRadiusMeters,
            rng.NextDouble() * (2.0 * Math.PI),
            rng);

        var requests = new List<DirectedSpawnRequest>(offsets.Count);
        for (var i = 0; i < offsets.Count; i++)
        {
            var isJetpack = i < jetpackCount;
            var prefab = isJetpack
                ? _npcPatcher.PickNativeJetpackPrefab(dm, rng, preferBoatman: true)
                : _npcPatcher.PickNativeBoatmanGroundPrefab(dm, rng);
            var bt = _npcPatcher.ResolveDefaultTreeForPrefab(dm, prefab, explicitTree: null);
            var off = offsets[i];
            var transform = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
                serverSession,
                player,
                origin,
                origin,
                off.X,
                off.Z,
                heightAboveSurface: 0.45);

            requests.Add(new DirectedSpawnRequest(
                Transform: transform,
                Category: PluginSpawnCategory.Wave,
                DebugName: isJetpack ? $"CD_WarDemo_BoatmanJetpack_{i + 1}" : $"CD_WarDemo_BoatmanGround_{i + 1}",
                NpcPrefab: prefab,
                BehaviorTree: bt,
                InitialThreatPosition: origin,
                InitialThreatDurationSeconds: 12.0,
                OverrideGhostSniperRole: false));
        }

        var enqueued = _npcPatcher.EnqueueDirectedSpawns(requests, serverSession, evictAmbientIfFull: true);
        _npcPatcher.TriggerImmediateDrain(serverSession, player, rng);
        return enqueued;
    }

    private int EnqueueDedicatedStandoffGhostSnipers(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        int sniperCount,
        double minDistanceMeters,
        double maxDistanceMeters,
        Random rng)
    {
        if (!player.PlayerPosition.HasValue || sniperCount <= 0)
        {
            return 0;
        }

        var origin = player.PlayerPosition.Value;
        var count = Math.Clamp(sniperCount, 1, 3);
        var requests = new List<DirectedSpawnRequest>(count);

        for (var i = 0; i < count; i++)
        {
            // Spread up to 3 snipers across left (-38 deg), right (+38 deg), and center overwatch (0 deg) at 82..102m.
            var bearingOffset = i switch
            {
                0 => -0.66,
                1 => 0.66,
                _ => 0.0
            };
            var angle = bearingOffset + ((rng.NextDouble() - 0.5) * 0.14);
            var dist = minDistanceMeters + (rng.NextDouble() * Math.Max(4.0, maxDistanceMeters - minDistanceMeters));
            var offsetX = Math.Cos(angle) * dist;
            var offsetZ = Math.Sin(angle) * dist;
            var transform = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
                serverSession,
                player,
                origin,
                origin,
                offsetX,
                offsetZ,
                heightAboveSurface: 0.45);

            requests.Add(new DirectedSpawnRequest(
                Transform: transform,
                Category: PluginSpawnCategory.Wave,
                DebugName: $"CD_WarDemo_GhostSniper_{i + 1}",
                InitialThreatPosition: origin,
                InitialThreatDurationSeconds: 10.0,
                OverrideGhostSniperRole: true));
        }

        var enqueued = _npcPatcher.EnqueueDirectedSpawns(requests, serverSession, evictAmbientIfFull: true);
        _npcPatcher.TriggerImmediateDrain(serverSession, player, rng);
        return enqueued;
    }

    private static void HealPlayerToFull(Entity? playerEntity)
    {
        if (playerEntity is null) return;
        try
        {
            var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(playerEntity);
            if (life is { IsAlive: true } && life.MaxHealth > life.Health)
            {
                life.Heal(life.MaxHealth - life.Health);
            }
        }
        catch
        {
        }
    }
}
