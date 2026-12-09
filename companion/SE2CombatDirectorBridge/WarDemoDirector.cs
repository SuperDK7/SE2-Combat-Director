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
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Serialization;

/// <summary>
/// Guided 5-wave "WAR DEMO — Operation: Shock &amp; Awe" showcase director (<c>F-01</c>).
/// Runs strictly on <c>VRageCore.UpdateQueue</c>:
/// - <c>T-15s</c> Prep: clears old plugin NPCs/weather, equips the player with Rifle + Ammo + Medkits, heals to 650 HP,
///   and deploys talkative SPERA Buddy <c>Valkyrie-1</c>.
/// - 5 Showcase Waves (<c>2 minutes</c> active per wave, strictly <c>&lt;= 10</c> NPCs max) separated by a full
///   <c>1-minute</c> clear &amp; resupply cooldown cycle between waves.
/// - Announces the exact incoming threat <c>6 seconds</c> before each wave spawns so the player hears what is coming
///   and then clearly sees that capability in action.
/// - Weather &amp; fog stay 100% clear during early waves (1–2) and roll randomly per wave (50% chance) only in later
///   waves (3–5), clearing completely back to crisp visibility as soon as that wave ends.
/// </summary>
internal sealed class WarDemoDirector
{
    public const int TotalStages = 5;
    public const double WaveActiveDurationSeconds = 120.0;
    public const double CooldownDurationSeconds = 60.0;
    private const double CycleStrideSeconds = WaveActiveDurationSeconds + CooldownDurationSeconds; // 180 s per wave+cooldown cycle
    private const double ThreatPreviewLeadSeconds = 6.0;
    private const double WeatherRollLeadSeconds = 9.0;
    private const double LaterWaveWeatherChance = 0.50;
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
    private double _nextWaveExplosionAtOffsetSec = 16.0;
    private bool _activeWaveHasWeather;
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

    public event Action<string, TacticalVoicePersona?>? DemoCueRaised;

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
        _wingmanController.SuppressGenericChatterForSeconds(clampedCountdown + 4.0);

        _isActive = true;
        _isInCooldown = true;
        _goTimeUtc = DateTime.UtcNow.AddSeconds(clampedCountdown);
        _activeWaveNumber = 0;
        _previewAnnouncedForWave = 0;
        _weatherEvaluatedForWave = 0;
        _cooldownEnteredAfterWave = 0;
        _nextWaveExplosionAtOffsetSec = 16.0;
        _activeWaveHasWeather = false;
        _countdownSecondsRemaining = clampedCountdown;
        _statusText = $"WAR DEMO T-{clampedCountdown}s — Rifle & Medkits ready! Equip weapon!";

        RaiseDemoCue(TacticalVocalCatalog.CueKeys.WingmanWarDemoReady);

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

        // Total runtime across 5 waves:
        // Wave 1:   0..120s | Cooldown 1: 120..180s
        // Wave 2: 180..300s | Cooldown 2: 300..360s
        // Wave 3: 360..480s | Cooldown 3: 480..540s
        // Wave 4: 540..660s | Cooldown 4: 660..720s
        // Wave 5: 720..840s | Complete at 840s
        var totalDemoDurationSeconds = ((TotalStages - 1) * CycleStrideSeconds) + WaveActiveDurationSeconds;
        if (elapsed >= totalDemoDurationSeconds)
        {
            CompleteDemo(serverSession);
            return;
        }

        var cycleIndex = Math.Clamp((int)Math.Floor(elapsed / CycleStrideSeconds), 0, TotalStages - 1);
        var currentWave = cycleIndex + 1;
        var offsetInCycle = elapsed - (cycleIndex * CycleStrideSeconds);

        // Active 2-minute showcase wave window (0..120s of cycle)
        if (offsetInCycle < WaveActiveDurationSeconds)
        {
            _isInCooldown = false;
            _countdownSecondsRemaining = null;

            if (_activeWaveNumber < currentWave)
            {
                _activeWaveNumber = currentWave;
                _nextWaveExplosionAtOffsetSec = 15.0 + (rng.NextDouble() * 6.0);
                LaunchShowcaseWave(currentWave, serverSession, clientSession, player, activeProfile, rng);
            }

            // Fire periodic random battlefield frag/mortar explosions every ~16-24s throughout each active showcase wave
            // so the firefight features live 3D FMOD explosion audio and shrapnel bursts without damaging terrain or player grids.
            if (offsetInCycle >= _nextWaveExplosionAtOffsetSec && offsetInCycle <= WaveActiveDurationSeconds - 8.0)
            {
                _nextWaveExplosionAtOffsetSec = offsetInCycle + 16.0 + (rng.NextDouble() * 8.0);
                _grenadeSupport.TriggerGrenadeExplosionAction(serverSession, clientSession, player, activeProfile, rng);
            }

            var waveSecLeft = Math.Max(1, (int)Math.Ceiling(WaveActiveDurationSeconds - offsetInCycle));
            var weatherTag = _activeWaveHasWeather ? " · Storm/Fog Active" : string.Empty;
            _statusText = $"Wave {currentWave}/{TotalStages} ({FormatMmSs(waveSecLeft)} left) — {GetWaveLabel(currentWave)}{weatherTag}";
            return;
        }

        // Full 1-minute clear & cooldown breather between waves (120..180s of cycle, waves 1..4)
        _isInCooldown = true;
        var cooldownRemaining = CycleStrideSeconds - offsetInCycle;
        var cooldownSecLeft = Math.Max(1, (int)Math.Ceiling(cooldownRemaining));
        _countdownSecondsRemaining = cooldownSecLeft;

        if (_cooldownEnteredAfterWave < currentWave)
        {
            _cooldownEnteredAfterWave = currentWave;
            EnterCooldownAndResupply(currentWave, serverSession, player);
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
        _wingmanController.SuppressGenericChatterForSeconds(8.0);

        switch (waveNumber)
        {
            case 1:
            {
                // Wave 1 (Clear skies, 8 NPCs total): 6 close-range Pincer riflemen (32..50m) + strictly 2 standoff semi-auto Ghost Snipers (82..102m)
                var waveArgs = BuildJsonArgs(new
                {
                    count = 6,
                    formation = "Pincer",
                    target = "Player",
                    minRadiusMeters = 32.0,
                    maxRadiusMeters = 50.0,
                    allowGhostSnipers = false
                });
                _waveDirector.TriggerWaveNow(serverSession, clientSession, player, activeProfile, waveArgs, rng);
                var snipersQueued = EnqueueDedicatedStandoffGhostSnipers(serverSession, player, sniperCount: 2, minDistanceMeters: 82.0, maxDistanceMeters: 102.0, rng);
                _grenadeSupport.TriggerGrenadeExplosionAction(serverSession, clientSession, player, activeProfile, rng);
                BridgeDiagnosticsLogger.Info("WarDemo", $"Wave 1/5 (2m, clear skies): Launched 6 close Pincer Riflemen (32..50m) + {snipersQueued} Standoff Semi-Auto Ghost Snipers (82..102m).");
                break;
            }
            case 2:
            {
                // Wave 2 (Clear skies, 8 NPCs total): 8 High-Altitude Airborne Paratroopers at ~105m altitude in a visible sky ring (26..52m radius), slowly gliding to the ground
                var dropArgs = BuildJsonArgs(new
                {
                    count = 8,
                    target = "Player",
                    pattern = "PerimeterCircle",
                    dropHeight = 105.0,
                    minRadiusMeters = 26.0,
                    maxRadiusMeters = 52.0
                });
                _paratrooperController.SpawnParatroopersNow(serverSession, clientSession, player, activeProfile, dropArgs, rng);
                BridgeDiagnosticsLogger.Info("WarDemo", "Wave 2/5 (2m, clear skies): Launched 8 High-Altitude (~105m) Slow-Descent Paratroopers in visible sky ring.");
                break;
            }
            case 3:
            {
                // Wave 3 (Later wave, random storm/fog, 8 NPCs total): Close Contested Supply Air-Drop (22..34m ahead) + 8 Close Raiders (34..52m) + Battlefield Grenades
                var supplyArgs = BuildJsonArgs(new { minDistanceMeters = 22.0, maxDistanceMeters = 34.0 });
                _supplyDropController.SpawnSupplyDropNow(serverSession, clientSession, player, activeProfile, supplyArgs, rng);
                var waveArgs = BuildJsonArgs(new
                {
                    count = 8,
                    formation = "Line",
                    target = "Player",
                    minRadiusMeters = 34.0,
                    maxRadiusMeters = 52.0,
                    allowGhostSnipers = false
                });
                _waveDirector.TriggerWaveNow(serverSession, clientSession, player, activeProfile, waveArgs, rng);
                _grenadeSupport.TriggerGrenadeExplosionAction(serverSession, clientSession, player, activeProfile, rng);
                BridgeDiagnosticsLogger.Info("WarDemo", $"Wave 3/5 (2m, weather={_activeWaveHasWeather}): Launched Contested Supply Air-Drop (26..40m) + 8 Raiders (34..52m).");
                break;
            }
            case 4:
            {
                // Wave 4 (Later wave, random storm/fog, 9 NPCs total): Orbital Smoke Screen + 9 Close Armored Boatman Jetpack Squad (30..48m)
                SpawnPerimeterSmokeRing(serverSession, clientSession, player, rng);
                var waveArgs = BuildJsonArgs(new
                {
                    count = 9,
                    formation = "Surround",
                    target = "Player",
                    minRadiusMeters = 30.0,
                    maxRadiusMeters = 48.0,
                    allowGhostSnipers = false
                });
                _waveDirector.TriggerWaveNow(serverSession, clientSession, player, activeProfile, waveArgs, rng);
                _grenadeSupport.TriggerGrenadeExplosionAction(serverSession, clientSession, player, activeProfile, rng);
                BridgeDiagnosticsLogger.Info("WarDemo", $"Wave 4/5 (2m, weather={_activeWaveHasWeather}): Launched Orbital Smoke Screen + 9 Boatman Jetpack Squad (30..48m).");
                break;
            }
            case 5:
            {
                // Wave 5 Finale (Later wave, random storm/fog, 5 NPCs total): Heavy Boatman Vanguard Boss + 4 Jetpack Escorts at ~46m
                var bossArgs = BuildJsonArgs(new { escorts = 4, spawnDistanceMeters = 46.0 });
                _bossController.UnleashRamboNow(serverSession, player, activeProfile, bossArgs, rng);
                _grenadeSupport.TriggerGrenadeExplosionAction(serverSession, clientSession, player, activeProfile, rng);
                BridgeDiagnosticsLogger.Info("WarDemo", $"Wave 5/5 (2m, weather={_activeWaveHasWeather}): Launched Heavy Boatman Commander + 4 Jetpack Escorts (~46m).");
                break;
            }
        }
    }

    private void EnterCooldownAndResupply(
        int completedWave,
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player)
    {
        var clearedNpcs = _npcPatcher.DespawnPluginNpcs(serverSession);
        _supplyDropController.ClearActiveDrops(serverSession);
        _smokeAndWeather.ClearWeather(serverSession);
        _smokeAndWeather.RemoveAllSmokeAndEffects(serverSession);
        _activeWaveHasWeather = false;

        var serverPlayerChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition)
                               ?? player.CharacterEntity;
        HealPlayerToFull(serverPlayerChar);
        TopUpPlayerBetweenWaves(serverPlayerChar);

        _wingmanController.SuppressGenericChatterForSeconds(10.0);
        RaiseDemoCue(TacticalVocalCatalog.CueKeys.WingmanCooldownClear);
        BridgeDiagnosticsLogger.Info(
            "WarDemo",
            $"Wave {completedWave}/5 finished -> entering full 60s clear/cooldown (cleared {clearedNpcs} straggler NPCs, cleared weather/fog, topped up ammo & medkits).");
    }

    private void EvaluateRandomLaterWaveWeather(
        int upcomingWave,
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        // Random per-wave roll (only in later waves 3..5): 50% chance of a 2-minute storm + fog for this wave only.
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
            _wingmanController.SuppressGenericChatterForSeconds(8.0);
            RaiseDemoCue(TacticalVocalCatalog.CueKeys.WingmanStormCallout);
            BridgeDiagnosticsLogger.Info("WarDemo", $"Wave {upcomingWave}/5 random weather roll: STORM & FOG ON (2.0 min, auto-clears on cooldown).");
        }
    }

    private void AnnounceIncomingWaveThreat(int upcomingWave)
    {
        _wingmanController.SuppressGenericChatterForSeconds(9.0);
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
        _supplyDropController.ClearActiveDrops(serverSession);
        _smokeAndWeather.ClearWeather(serverSession);
        _smokeAndWeather.RemoveAllSmokeAndEffects(serverSession);
        CloseStarterCrate(serverSession);

        _activeWaveHasWeather = false;
        _isInCooldown = false;
        _countdownSecondsRemaining = null;
        _statusText = "WAR DEMO Complete — Sector Secured!";
        _isActive = false;

        DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.SectorAllClear, TacticalVoicePersona.AthenaShipAi);
        BridgeDiagnosticsLogger.Info("WarDemo", $"WAR DEMO completed all 5 showcase waves (cleared {clearedNpcs} remaining NPCs and restored clear skies).");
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

    private void RaiseDemoCue(string cueKey) =>
        DemoCueRaised?.Invoke(cueKey, TacticalVoicePersona.ValkyrieFemaleSwat);

    private static JsonElement BuildJsonArgs<T>(T payload) =>
        JsonSerializer.SerializeToElement(payload, CombatJsonOptions.Compact);

    private static string GetWaveLabel(int waveNumber) => waveNumber switch
    {
        1 => "Ghost Snipers & Pincer Squad",
        2 => "Airborne Jetpack Paratroopers",
        3 => "Contested Supply Drop & Raiders",
        4 => "Smoke Screen & Boatman Jetpacks",
        _ => "Heavy Boatman Commander Finale"
    };

    private static string FormatMmSs(int totalSeconds)
    {
        var mins = totalSeconds / 60;
        var secs = totalSeconds % 60;
        return $"{mins}:{secs:00}";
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
        var count = Math.Clamp(sniperCount, 1, 2);
        var requests = new List<DirectedSpawnRequest>(count);

        for (var i = 0; i < count; i++)
        {
            // Place the 1..2 snipers on forward-flank overwatch bearings (~-38 deg and +38 deg ahead of player) at 82..102m.
            var sideSign = i == 0 ? -1.0 : 1.0;
            var angle = (sideSign * (0.58 + (rng.NextDouble() * 0.24))) + ((rng.NextDouble() - 0.5) * 0.12);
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

    private void SpawnPerimeterSmokeRing(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (clientSession is null || !player.PlayerPosition.HasValue) return;
        var origin = player.PlayerPosition.Value;
        for (var i = 0; i < 3; i++)
        {
            var angle = (Math.PI * 2.0 * i / 3.0) + rng.NextDouble() * 0.5;
            var offsetX = Math.Cos(angle) * 22.0;
            var offsetZ = Math.Sin(angle) * 22.0;
            var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, origin, origin, offsetX, offsetZ, 0.4);
            _smokeAndWeather.SpawnSmokeCloud(clientSession, wt.Position, wt.Orientation, 26.0, 9.0, 2.6f, "CD_WarDemoSmoke");
        }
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
