using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.Contracts.Validation;

/// <summary>
/// Result of sanitizing a <see cref="CombatDirectorProfile"/>, including any technical safety adjustments applied.
/// </summary>
public sealed record SanitizationResult(CombatDirectorProfile Profile, IReadOnlyList<string> Warnings);

/// <summary>
/// Enforces technical safety invariants only (D7: no gameplay hard caps; D5: runtime performance bounds;
/// Phase 0 <c>P0-15</c>: frag-grenade explosion substitute forced off).
/// </summary>
public static class CombatProfileSanitizer
{
    public static CombatDirectorProfile Sanitize(CombatDirectorProfile profile) =>
        SanitizeWithReport(profile).Profile;

    public static SanitizationResult SanitizeWithReport(CombatDirectorProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var warnings = new List<string>();
        var defaults = new CombatDirectorProfile();

        var npcSrc = profile.Npc ?? defaults.Npc;
        var sniperSrc = npcSrc.GhostSnipers ?? defaults.Npc.GhostSnipers;
        var playerSrc = profile.Player ?? defaults.Player;
        var rifleSrc = profile.SniperRifle ?? defaults.SniperRifle;
        var lootSrc = profile.Loot ?? defaults.Loot;
        var smokeSrc = profile.SmokeAndWeather ?? defaults.SmokeAndWeather;
        var grenadeSrc = profile.Grenades ?? defaults.Grenades;
        var modesSrc = profile.Modes ?? defaults.Modes;
        var wavesSrc = modesSrc.Waves ?? defaults.Modes.Waves;
        var ambushSrc = modesSrc.Ambush ?? defaults.Modes.Ambush;
        var paraSrc = modesSrc.Paratroopers ?? defaults.Modes.Paratroopers;
        var bossSrc = modesSrc.Boss ?? defaults.Modes.Boss;
        var chaosSrc = modesSrc.Chaos ?? defaults.Modes.Chaos;
        var supplySrc = modesSrc.SupplyDrops ?? defaults.Modes.SupplyDrops;
        var opsSrc = profile.Operations ?? defaults.Operations;
        var campaignSrc = profile.Campaign ?? defaults.Campaign;
        var audioSrc = profile.Audio ?? defaults.Audio;
        var safetySrc = profile.Safety ?? defaults.Safety;

        var npc = npcSrc with
        {
            SightRangeMeters = SanitizeStat(npcSrc.SightRangeMeters, 60.0, 0.0, null, "Npc.SightRangeMeters", warnings),
            EngagementRangeMeters = SanitizeStat(npcSrc.EngagementRangeMeters, 60.0, 0.0, null, "Npc.EngagementRangeMeters", warnings),
            FieldOfViewDegrees = SanitizeStat(npcSrc.FieldOfViewDegrees, 90.0, 0.0, 360.0, "Npc.FieldOfViewDegrees", warnings),
            HearingRangeMeters = SanitizeStat(npcSrc.HearingRangeMeters, 100.0, 0.0, null, "Npc.HearingRangeMeters", warnings),
            ReactionTimeSeconds = SanitizeStat(npcSrc.ReactionTimeSeconds, 0.3, 0.05, null, "Npc.ReactionTimeSeconds", warnings),
            AccuracyMultiplier = SanitizeStat(npcSrc.AccuracyMultiplier, 1.0, 0.0, null, "Npc.AccuracyMultiplier", warnings),
            HealthMultiplier = SanitizeStat(npcSrc.HealthMultiplier, 1.0, 0.05, null, "Npc.HealthMultiplier", warnings),
            MoveSpeedMultiplier = SanitizeStat(npcSrc.MoveSpeedMultiplier, 1.0, 0.1, null, "Npc.MoveSpeedMultiplier", warnings),
            SquadAlertRadiusMeters = SanitizeStat(npcSrc.SquadAlertRadiusMeters, 15.0, 0.0, null, "Npc.SquadAlertRadiusMeters", warnings),
            SquadSize = SanitizeStat(npcSrc.SquadSize, 3.0, 1.0, null, "Npc.SquadSize", warnings),
            BoatmanRatioPercent = SanitizeStat(npcSrc.BoatmanRatioPercent, 0.0, 0.0, 100.0, "Npc.BoatmanRatioPercent", warnings),
            JetpackRatioPercent = SanitizeStat(npcSrc.JetpackRatioPercent, 0.0, 0.0, 100.0, "Npc.JetpackRatioPercent", warnings),
            JetpackThrustMultiplier = SanitizeStat(npcSrc.JetpackThrustMultiplier, 1.0, 0.25, 4.0, "Npc.JetpackThrustMultiplier", warnings),
            BackpackWeakSpotHealthMultiplier = SanitizeStat(npcSrc.BackpackWeakSpotHealthMultiplier, 1.0, 0.25, 10.0, "Npc.BackpackWeakSpotHealthMultiplier", warnings),
            CoverWaitMultiplier = SanitizeStat(npcSrc.CoverWaitMultiplier, 1.0, 0.05, null, "Npc.CoverWaitMultiplier", warnings),
            MaxVisibleEngagementMeters = SanitizeDouble(npcSrc.MaxVisibleEngagementMeters, 165.0, 40.0, 1000.0, "Npc.MaxVisibleEngagementMeters", warnings),
            TargetPriorities = npcSrc.TargetPriorities ?? new NpcTargetPrioritySettings(),
            GhostSnipers = sniperSrc with
            {
                SniperSharePercent = SanitizeStat(sniperSrc.SniperSharePercent, 20.0, 0.0, 100.0, "Npc.GhostSnipers.SniperSharePercent", warnings),
                SightRangeMeters = SanitizeStat(sniperSrc.SightRangeMeters, 300.0, 0.0, null, "Npc.GhostSnipers.SightRangeMeters", warnings),
                EngagementRangeMeters = SanitizeStat(sniperSrc.EngagementRangeMeters, 250.0, 0.0, null, "Npc.GhostSnipers.EngagementRangeMeters", warnings),
                AccuracyMultiplier = SanitizeStat(sniperSrc.AccuracyMultiplier, 1.75, 0.0, null, "Npc.GhostSnipers.AccuracyMultiplier", warnings)
            }
        };

        var loadoutSrc = playerSrc.Loadout ?? defaults.Player.Loadout;
        var player = playerSrc with
        {
            MaxHealth = SanitizeStat(playerSrc.MaxHealth, 100.0, 1.0, null, "Player.MaxHealth", warnings),
            DamageTakenMultiplier = SanitizeStat(playerSrc.DamageTakenMultiplier, 1.0, 0.0, null, "Player.DamageTakenMultiplier", warnings),
            BulletDamageVsNpcMultiplier = SanitizeStat(playerSrc.BulletDamageVsNpcMultiplier, 1.0, 0.0, null, "Player.BulletDamageVsNpcMultiplier", warnings),
            MedkitHealAmount = SanitizeStat(playerSrc.MedkitHealAmount, 100.0, 0.0, null, "Player.MedkitHealAmount", warnings),
            MedkitCooldownSeconds = SanitizeStat(playerSrc.MedkitCooldownSeconds, 10.0, 0.0, null, "Player.MedkitCooldownSeconds", warnings),
            MedkitDurationSeconds = SanitizeStat(playerSrc.MedkitDurationSeconds, 5.0, 0.1, null, "Player.MedkitDurationSeconds", warnings),
            JetpackFuelRestoreAmount = SanitizeStat(playerSrc.JetpackFuelRestoreAmount, 100.0, 0.0, null, "Player.JetpackFuelRestoreAmount", warnings),
            JetpackFuelCapacity = SanitizeStat(playerSrc.JetpackFuelCapacity, 100.0, 1.0, null, "Player.JetpackFuelCapacity", warnings),
            OxygenCapacityMultiplier = SanitizeStat(playerSrc.OxygenCapacityMultiplier, 1.0, 0.1, null, "Player.OxygenCapacityMultiplier", warnings),
            SuitEnergyCapacityMultiplier = SanitizeStat(playerSrc.SuitEnergyCapacityMultiplier, 1.0, 0.1, null, "Player.SuitEnergyCapacityMultiplier", warnings),
            HealthRegenPerSecond = SanitizeStat(playerSrc.HealthRegenPerSecond, 0.0, 0.0, null, "Player.HealthRegenPerSecond", warnings),
            MoveSpeedMultiplier = SanitizeStat(playerSrc.MoveSpeedMultiplier, 1.0, 0.1, null, "Player.MoveSpeedMultiplier", warnings),
            Loadout = loadoutSrc with
            {
                RifleAmmoCount = SanitizeInt(loadoutSrc.RifleAmmoCount, 0, 30, "Player.Loadout.RifleAmmoCount", warnings),
                PistolAmmoCount = SanitizeInt(loadoutSrc.PistolAmmoCount, 0, 30, "Player.Loadout.PistolAmmoCount", warnings),
                RocketAmmoCount = SanitizeInt(loadoutSrc.RocketAmmoCount, 0, 15, "Player.Loadout.RocketAmmoCount", warnings),
                FragGrenadeCount = SanitizeInt(loadoutSrc.FragGrenadeCount, 0, 10, "Player.Loadout.FragGrenadeCount", warnings),
                FlashbangCount = SanitizeInt(loadoutSrc.FlashbangCount, 0, 10, "Player.Loadout.FlashbangCount", warnings),
                MedkitCount = SanitizeInt(loadoutSrc.MedkitCount, 0, 20, "Player.Loadout.MedkitCount", warnings),
                SuitBatteryCount = SanitizeInt(loadoutSrc.SuitBatteryCount, 0, 20, "Player.Loadout.SuitBatteryCount", warnings),
                JetpackFuelCount = SanitizeInt(loadoutSrc.JetpackFuelCount, 0, 20, "Player.Loadout.JetpackFuelCount", warnings)
            }
        };

        var rifle = rifleSrc with
        {
            RangeMeters = SanitizeStat(rifleSrc.RangeMeters, 60.0, 1.0, null, "SniperRifle.RangeMeters", warnings),
            AdsDeviationRadians = SanitizeStat(rifleSrc.AdsDeviationRadians, 0.0232, 0.0, null, "SniperRifle.AdsDeviationRadians", warnings),
            MinDeviationRadians = SanitizeStat(rifleSrc.MinDeviationRadians, 0.0309, 0.0, null, "SniperRifle.MinDeviationRadians", warnings),
            RoundsPerMinute = SanitizeStat(rifleSrc.RoundsPerMinute, 600.0, 1.0, null, "SniperRifle.RoundsPerMinute", warnings),
            ScopeZoomMultiplier = SanitizeStat(rifleSrc.ScopeZoomMultiplier, 1.5, 1.0, null, "SniperRifle.ScopeZoomMultiplier", warnings)
        };

        var (ammoMin, ammoMax) = SanitizeIntPair(lootSrc.AmmoMinStack, lootSrc.AmmoMaxStack, 0, "Loot.AmmoStack", warnings);
        var (picksMin, picksMax) = SanitizeIntPair(lootSrc.ConsumableMinPicks, lootSrc.ConsumableMaxPicks, 0, "Loot.ConsumablePicks", warnings);
        var (medMin, medMax) = SanitizeIntPair(lootSrc.MedkitMinStack, lootSrc.MedkitMaxStack, 0, "Loot.MedkitStack", warnings);
        var (fuelMin, fuelMax) = SanitizeIntPair(lootSrc.JetpackFuelMinStack, lootSrc.JetpackFuelMaxStack, 0, "Loot.JetpackFuelStack", warnings);
        var (batMin, batMax) = SanitizeIntPair(lootSrc.SuitBatteryMinStack, lootSrc.SuitBatteryMaxStack, 0, "Loot.SuitBatteryStack", warnings);

        var loot = lootSrc with
        {
            AmmoMinStack = ammoMin,
            AmmoMaxStack = ammoMax,
            ConsumableNoItemProbability = SanitizeDouble(lootSrc.ConsumableNoItemProbability, 0.7, 0.0, 1.0, "Loot.ConsumableNoItemProbability", warnings),
            ConsumableMinPicks = picksMin,
            ConsumableMaxPicks = picksMax,
            MedkitWeight = SanitizeDouble(lootSrc.MedkitWeight, 1.0, 0.0, null, "Loot.MedkitWeight", warnings),
            MedkitMinStack = medMin,
            MedkitMaxStack = medMax,
            JetpackFuelWeight = SanitizeDouble(lootSrc.JetpackFuelWeight, 1.0, 0.0, null, "Loot.JetpackFuelWeight", warnings),
            JetpackFuelMinStack = fuelMin,
            JetpackFuelMaxStack = fuelMax,
            SuitBatteryWeight = SanitizeDouble(lootSrc.SuitBatteryWeight, 1.0, 0.0, null, "Loot.SuitBatteryWeight", warnings),
            SuitBatteryMinStack = batMin,
            SuitBatteryMaxStack = batMax,
            FloatingAutoPickupRadiusMeters = SanitizeDouble(lootSrc.FloatingAutoPickupRadiusMeters, 0.0, 0.0, null, "Loot.FloatingAutoPickupRadiusMeters", warnings),
            FragGrenadeLootMaxStack = SanitizeInt(lootSrc.FragGrenadeLootMaxStack, 0, 10, "Loot.FragGrenadeLootMaxStack", warnings),
            FlashbangLootMaxStack = SanitizeInt(lootSrc.FlashbangLootMaxStack, 0, 10, "Loot.FlashbangLootMaxStack", warnings),
            BlockSchematicRewardChancePercent = SanitizeDouble(lootSrc.BlockSchematicRewardChancePercent, 25.0, 0.0, 100.0, "Loot.BlockSchematicRewardChancePercent", warnings)
        };

        var smoke = smokeSrc with
        {
            SmokeDurationSeconds = SanitizeStat(smokeSrc.SmokeDurationSeconds, 20.0, 1.0, null, "SmokeAndWeather.SmokeDurationSeconds", warnings),
            SmokeRadiusMeters = SanitizeStat(smokeSrc.SmokeRadiusMeters, 8.0, 0.5, null, "SmokeAndWeather.SmokeRadiusMeters", warnings),
            SmokeParticleScale = SanitizeStat(smokeSrc.SmokeParticleScale, 2.5, 0.1, null, "SmokeAndWeather.SmokeParticleScale", warnings),
            WeatherDurationMinutes = SanitizeStat(smokeSrc.WeatherDurationMinutes, 5.0, 0.25, null, "SmokeAndWeather.WeatherDurationMinutes", warnings),
            FogDensityMultiplier = SanitizeStat(smokeSrc.FogDensityMultiplier, 1.0, 0.0, null, "SmokeAndWeather.FogDensityMultiplier", warnings)
        };

        if (grenadeSrc.EnableNpcFragSubstitute)
        {
            warnings.Add("Grenades.EnableNpcFragSubstitute was reset to false: " + BridgeProtocolConstants.NpcFragSubstituteDisabledReason);
        }

        var grenades = grenadeSrc with
        {
            EnableNpcFragSubstitute = false,
            GrenadeFrequencySeconds = SanitizeStat(grenadeSrc.GrenadeFrequencySeconds, 25.0, 1.0, null, "Grenades.GrenadeFrequencySeconds", warnings),
            GrenadeFuseSeconds = SanitizeStat(grenadeSrc.GrenadeFuseSeconds, 3.0, 0.1, null, "Grenades.GrenadeFuseSeconds", warnings),
            GrenadeDamageMultiplier = SanitizeStat(grenadeSrc.GrenadeDamageMultiplier, 1.0, 0.0, null, "Grenades.GrenadeDamageMultiplier", warnings),
            FlashbangDurationSeconds = SanitizeStat(grenadeSrc.FlashbangDurationSeconds, 3.0, 0.5, null, "Grenades.FlashbangDurationSeconds", warnings),
            FlashbangRadiusMeters = SanitizeStat(grenadeSrc.FlashbangRadiusMeters, 8.0, 0.5, null, "Grenades.FlashbangRadiusMeters", warnings),
            SimulatedExplosionScatterMeters = SanitizeStat(grenadeSrc.SimulatedExplosionScatterMeters, 6.0, 1.5, 40.0, "Grenades.SimulatedExplosionScatterMeters", warnings),
            MaxGrenadesPerNpc = SanitizeInt(grenadeSrc.MaxGrenadesPerNpc, 1, 20, "Grenades.MaxGrenadesPerNpc", warnings),
            SimulatedGrenadeExplosionRadiusMeters = SanitizeDouble(grenadeSrc.SimulatedGrenadeExplosionRadiusMeters, 1.5, 0.5, 4.0, "Grenades.SimulatedGrenadeExplosionRadiusMeters", warnings),
            GrenadeMaxVoxelHardness = SanitizeInt(grenadeSrc.GrenadeMaxVoxelHardness, 0, 10, "Grenades.GrenadeMaxVoxelHardness", warnings),
            NpcNativeFlashbangSharePercent = SanitizeDouble(grenadeSrc.NpcNativeFlashbangSharePercent, 25.0, 0.0, 100.0, "Grenades.NpcNativeFlashbangSharePercent", warnings),
            ExplosionRadiusScale = SanitizeDouble(grenadeSrc.ExplosionRadiusScale, 1.0, 0.10, 1.50, "Grenades.ExplosionRadiusScale", warnings),
            MaxRocketVoxelHardness = SanitizeInt(grenadeSrc.MaxRocketVoxelHardness, 0, 10, "Grenades.MaxRocketVoxelHardness", warnings),
            SurroundExplosionTestIntervalSeconds = SanitizeStat(
                grenadeSrc.SurroundExplosionTestIntervalSeconds ?? StatSetting.Random(0.5, 3.0),
                1.75,
                0.5,
                15.0,
                "Grenades.SurroundExplosionTestIntervalSeconds",
                warnings)
        };

        var (waveRadiusMin, waveRadiusMax) = SanitizeDoublePair(
            wavesSrc.SpawnMinRadiusMeters,
            wavesSrc.SpawnMaxRadiusMeters,
            80.0,
            130.0,
            10.0,
            "Modes.Waves.SpawnRadiusMeters",
            warnings);

        var waves = wavesSrc with
        {
            IntervalMinutes = SanitizeStat(wavesSrc.IntervalMinutes, 5.0, 0.25, null, "Modes.Waves.IntervalMinutes", warnings),
            SpawnMinRadiusMeters = waveRadiusMin,
            SpawnMaxRadiusMeters = waveRadiusMax,
            EscalationPercentPerWave = SanitizeDouble(wavesSrc.EscalationPercentPerWave, 15.0, 0.0, null, "Modes.Waves.EscalationPercentPerWave", warnings)
        };

        var ambush = ambushSrc with
        {
            LingerMinutes = SanitizeStat(ambushSrc.LingerMinutes, 5.0, 0.25, null, "Modes.Ambush.LingerMinutes", warnings),
            SquadSize = SanitizeStat(ambushSrc.SquadSize, 4.0, 1.0, null, "Modes.Ambush.SquadSize", warnings)
        };

        var paratroopers = paraSrc with
        {
            DropHeightMeters = SanitizeStat(paraSrc.DropHeightMeters, 35.0, 5.0, null, "Modes.Paratroopers.DropHeightMeters", warnings),
            SquadSize = SanitizeStat(paraSrc.SquadSize, 4.0, 1.0, null, "Modes.Paratroopers.SquadSize", warnings),
            JetpackTrooperSharePercent = SanitizeDouble(paraSrc.JetpackTrooperSharePercent, 60.0, 0.0, 100.0, "Modes.Paratroopers.JetpackTrooperSharePercent", warnings)
        };

        var boss = bossSrc with
        {
            BossHealth = SanitizeStat(bossSrc.BossHealth, 3300.0, 1.0, null, "Modes.Boss.BossHealth", warnings),
            BossSightRangeMeters = SanitizeStat(bossSrc.BossSightRangeMeters, 120.0, 0.0, null, "Modes.Boss.BossSightRangeMeters", warnings),
            BossAccuracyMultiplier = SanitizeStat(bossSrc.BossAccuracyMultiplier, 1.6, 0.0, null, "Modes.Boss.BossAccuracyMultiplier", warnings),
            BossSpeedMultiplier = SanitizeStat(bossSrc.BossSpeedMultiplier, 1.25, 0.1, null, "Modes.Boss.BossSpeedMultiplier", warnings),
            EscortGuardCount = SanitizeStat(bossSrc.EscortGuardCount, 2.0, 0.0, null, "Modes.Boss.EscortGuardCount", warnings),
            RocketCooldownSeconds = SanitizeStat(bossSrc.RocketCooldownSeconds, 3.8, 1.5, 30.0, "Modes.Boss.RocketCooldownSeconds", warnings),
            JetpackEscortSharePercent = SanitizeDouble(bossSrc.JetpackEscortSharePercent, 50.0, 0.0, 100.0, "Modes.Boss.JetpackEscortSharePercent", warnings)
        };

        var (supplyDistMin, supplyDistMax) = SanitizeDoublePair(
            supplySrc.DropMinDistanceMeters,
            supplySrc.DropMaxDistanceMeters,
            45.0,
            95.0,
            10.0,
            "Modes.SupplyDrops.DropDistanceMeters",
            warnings);

        var supplyDrops = supplySrc with
        {
            IntervalMinutes = SanitizeStat(supplySrc.IntervalMinutes, 6.0, 0.25, null, "Modes.SupplyDrops.IntervalMinutes", warnings),
            SignalHoverHeightMeters = SanitizeDouble(supplySrc.SignalHoverHeightMeters, 3.5, 1.0, 25.0, "Modes.SupplyDrops.SignalHoverHeightMeters", warnings),
            NpcContestRadiusMeters = SanitizeDouble(supplySrc.NpcContestRadiusMeters, 85.0, 0.0, 350.0, "Modes.SupplyDrops.NpcContestRadiusMeters", warnings),
            DropMinDistanceMeters = supplyDistMin,
            DropMaxDistanceMeters = supplyDistMax,
            FireBurnDurationSeconds = SanitizeDouble(supplySrc.FireBurnDurationSeconds, 90.0, 10.0, 600.0, "Modes.SupplyDrops.FireBurnDurationSeconds", warnings)
        };

        var modes = modesSrc with
        {
            Waves = waves,
            Ambush = ambush,
            Paratroopers = paratroopers,
            Boss = boss,
            Chaos = chaosSrc,
            SupplyDrops = supplyDrops
        };

        var maxNpcs = Math.Clamp(
            safetySrc.MaxActivePluginNpcs,
            BridgeProtocolConstants.MinActiveNpcCap,
            BridgeProtocolConstants.MaxActiveNpcCap);
        if (maxNpcs != safetySrc.MaxActivePluginNpcs)
        {
            warnings.Add($"Safety.MaxActivePluginNpcs clamped from {safetySrc.MaxActivePluginNpcs} to [{BridgeProtocolConstants.MinActiveNpcCap}, {BridgeProtocolConstants.MaxActiveNpcCap}].");
        }

        var despawnDist = SanitizeDouble(
            safetySrc.AutoDespawnDistanceMeters,
            BridgeProtocolConstants.DefaultAutoDespawnDistanceMeters,
            BridgeProtocolConstants.MinAutoDespawnDistanceMeters,
            BridgeProtocolConstants.MaxAutoDespawnDistanceMeters,
            "Safety.AutoDespawnDistanceMeters",
            warnings);

        var spawnsPerFrame = Math.Clamp(safetySrc.MaxSpawnsPerFrame, 1, BridgeProtocolConstants.MaxSpawnsPerFrame);
        if (spawnsPerFrame != safetySrc.MaxSpawnsPerFrame)
        {
            warnings.Add($"Safety.MaxSpawnsPerFrame clamped from {safetySrc.MaxSpawnsPerFrame} to [1, {BridgeProtocolConstants.MaxSpawnsPerFrame}].");
        }

        var baseRadius = SanitizeDouble(
            safetySrc.BaseDetectionRadiusMeters,
            BridgeProtocolConstants.DefaultBaseDetectionRadiusMeters,
            50.0,
            null,
            "Safety.BaseDetectionRadiusMeters",
            warnings);

        var deadNpcCleanup = Enum.IsDefined(safetySrc.DeadNpcCleanup)
            ? safetySrc.DeadNpcCleanup
            : DeadNpcCleanupMode.Every30Seconds;
        if (deadNpcCleanup != safetySrc.DeadNpcCleanup)
        {
            warnings.Add($"Safety.DeadNpcCleanup: invalid mode '{safetySrc.DeadNpcCleanup}' reset to {DeadNpcCleanupMode.Every30Seconds}.");
        }

        var safety = safetySrc with
        {
            MaxActivePluginNpcs = maxNpcs,
            AutoDespawnDistanceMeters = despawnDist,
            MaxSpawnsPerFrame = spawnsPerFrame,
            BaseDetectionRadiusMeters = baseRadius,
            DeadNpcCleanup = deadNpcCleanup
        };

        var expSrc = opsSrc.ExpeditionDrops ?? defaults.Operations.ExpeditionDrops;
        var capSrc = opsSrc.GridCapture ?? defaults.Operations.GridCapture;
        var convoySrc = opsSrc.Convoys ?? defaults.Operations.Convoys;
        var bunkerSrc = opsSrc.EnemyBunkers ?? defaults.Operations.EnemyBunkers;
        var evacSrc = opsSrc.Evacuation ?? defaults.Operations.Evacuation;
        var vipSrc = opsSrc.VipRescue ?? defaults.Operations.VipRescue;
        var landingSrc = opsSrc.LandingEncounters ?? defaults.Operations.LandingEncounters;
        var escSrc = opsSrc.BaseEscalation ?? defaults.Operations.BaseEscalation;
        var nightSrc = opsSrc.NightStealth ?? defaults.Operations.NightStealth;

        var operations = opsSrc with
        {
            ExpeditionDrops = expSrc with
            {
                IntervalMinutes = SanitizeStat(expSrc.IntervalMinutes, 12.0, 0.5, null, "Operations.ExpeditionDrops.IntervalMinutes", warnings),
                DistanceKilometers = SanitizeStat(expSrc.DistanceKilometers, 2.2, 0.2, 15.0, "Operations.ExpeditionDrops.DistanceKilometers", warnings),
                SalvageCountdownMinutes = SanitizeStat(expSrc.SalvageCountdownMinutes, 5.0, 0.5, 30.0, "Operations.ExpeditionDrops.SalvageCountdownMinutes", warnings),
                SalvageSquadSize = SanitizeStat(expSrc.SalvageSquadSize, 4.0, 1.0, 20.0, "Operations.ExpeditionDrops.SalvageSquadSize", warnings)
            },
            GridCapture = capSrc with
            {
                CaptureHoldSeconds = SanitizeStat(capSrc.CaptureHoldSeconds, 25.0, 3.0, 180.0, "Operations.GridCapture.CaptureHoldSeconds", warnings),
                CaptureRadiusMeters = SanitizeDouble(capSrc.CaptureRadiusMeters, 6.5, 2.0, 30.0, "Operations.GridCapture.CaptureRadiusMeters", warnings),
                EnemyAntennaHackSeconds = SanitizeStat(capSrc.EnemyAntennaHackSeconds, 30.0, 5.0, 300.0, "Operations.GridCapture.EnemyAntennaHackSeconds", warnings)
            },
            Convoys = convoySrc with
            {
                IntervalMinutes = SanitizeStat(convoySrc.IntervalMinutes, 15.0, 1.0, null, "Operations.Convoys.IntervalMinutes", warnings),
                RouteLengthKilometers = SanitizeStat(convoySrc.RouteLengthKilometers, 2.4, 0.4, 15.0, "Operations.Convoys.RouteLengthKilometers", warnings),
                ConvoySpeedMetersPerSecond = SanitizeStat(convoySrc.ConvoySpeedMetersPerSecond, 10.0, 2.0, 35.0, "Operations.Convoys.ConvoySpeedMetersPerSecond", warnings),
                EscortGuardCount = SanitizeStat(convoySrc.EscortGuardCount, 4.0, 0.0, 16.0, "Operations.Convoys.EscortGuardCount", warnings)
            },
            EnemyBunkers = bunkerSrc with
            {
                MaxActiveBunkers = Math.Clamp(bunkerSrc.MaxActiveBunkers, 1, 5),
                SpawnDistanceMeters = SanitizeStat(bunkerSrc.SpawnDistanceMeters, 1300.0, 200.0, 6000.0, "Operations.EnemyBunkers.SpawnDistanceMeters", warnings),
                ScoutIntervalMinutes = SanitizeStat(bunkerSrc.ScoutIntervalMinutes, 6.0, 0.5, null, "Operations.EnemyBunkers.ScoutIntervalMinutes", warnings)
            },
            Evacuation = evacSrc with
            {
                CountdownMinutes = SanitizeStat(evacSrc.CountdownMinutes, 10.0, 1.0, 60.0, "Operations.Evacuation.CountdownMinutes", warnings),
                ExtractionDistanceKilometers = SanitizeStat(evacSrc.ExtractionDistanceKilometers, 2.5, 0.3, 15.0, "Operations.Evacuation.ExtractionDistanceKilometers", warnings),
                MeltdownBlastRadiusMeters = SanitizeDouble(evacSrc.MeltdownBlastRadiusMeters, 45.0, 15.0, 80.0, "Operations.Evacuation.MeltdownBlastRadiusMeters", warnings),
                DetonationPlacement = Enum.IsDefined(evacSrc.DetonationPlacement)
                    ? evacSrc.DetonationPlacement
                    : MeltdownDetonationPlacement.BelowGround,
                SubsurfaceDepthMeters = SanitizeDouble(evacSrc.SubsurfaceDepthMeters, 4.0, 1.0, 15.0, "Operations.Evacuation.SubsurfaceDepthMeters", warnings),
                CoreCenterMode = Enum.IsDefined(evacSrc.CoreCenterMode)
                    ? evacSrc.CoreCenterMode
                    : MeltdownCenterMode.PlayerActivationPosition
            },
            VipRescue = vipSrc with
            {
                IntervalMinutes = SanitizeStat(vipSrc.IntervalMinutes, 18.0, 1.0, null, "Operations.VipRescue.IntervalMinutes", warnings),
                CrashDistanceKilometers = SanitizeStat(vipSrc.CrashDistanceKilometers, 1.8, 0.25, 12.0, "Operations.VipRescue.CrashDistanceKilometers", warnings)
            },
            LandingEncounters = landingSrc with
            {
                IntervalMinutes = SanitizeStat(landingSrc.IntervalMinutes, 14.0, 0.5, null, "Operations.LandingEncounters.IntervalMinutes", warnings),
                SquadSize = SanitizeStat(landingSrc.SquadSize, 4.0, 1.0, 16.0, "Operations.LandingEncounters.SquadSize", warnings)
            },
            BaseEscalation = escSrc,
            NightStealth = nightSrc with
            {
                NightAmbushHoldFireMeters = SanitizeStat(nightSrc.NightAmbushHoldFireMeters, 15.0, 3.0, 100.0, "Operations.NightStealth.NightAmbushHoldFireMeters", warnings),
                NightStalkSpeedMultiplier = SanitizeStat(nightSrc.NightStalkSpeedMultiplier, 0.42, 0.15, 1.5, "Operations.NightStealth.NightStalkSpeedMultiplier", warnings),
                GuardFlashlightConeDegrees = SanitizeStat(nightSrc.GuardFlashlightConeDegrees, 38.0, 10.0, 150.0, "Operations.NightStealth.GuardFlashlightConeDegrees", warnings),
                GuardFlashlightRangeMeters = SanitizeStat(nightSrc.GuardFlashlightRangeMeters, 32.0, 5.0, 150.0, "Operations.NightStealth.GuardFlashlightRangeMeters", warnings),
                PlayerLightsOnDetectionMeters = SanitizeStat(nightSrc.PlayerLightsOnDetectionMeters, 95.0, 10.0, 300.0, "Operations.NightStealth.PlayerLightsOnDetectionMeters", warnings)
            }
        };

        var wingSrc = campaignSrc.Wingman ?? defaults.Campaign.Wingman;
        var nemSrc = campaignSrc.Nemesis ?? defaults.Campaign.Nemesis;
        var cleanCallsign = string.IsNullOrWhiteSpace(wingSrc.Callsign)
            ? "Valkyrie-1"
            : wingSrc.Callsign.Trim();
        if (cleanCallsign.Length > 28)
        {
            cleanCallsign = cleanCallsign[..28];
        }

        var campaign = campaignSrc with
        {
            Wingman = wingSrc with
            {
                Callsign = cleanCallsign,
                HealthMultiplier = SanitizeStat(wingSrc.HealthMultiplier, 3.0, 0.5, 50.0, "Campaign.Wingman.HealthMultiplier", warnings),
                AccuracyMultiplier = SanitizeStat(wingSrc.AccuracyMultiplier, 1.35, 0.25, 3.0, "Campaign.Wingman.AccuracyMultiplier", warnings),
                RespawnCooldownSeconds = SanitizeStat(wingSrc.RespawnCooldownSeconds, 90.0, 5.0, 600.0, "Campaign.Wingman.RespawnCooldownSeconds", warnings)
            },
            Nemesis = nemSrc with
            {
                RetreatHealthThresholdPercent = SanitizeDouble(nemSrc.RetreatHealthThresholdPercent, 18.0, 5.0, 50.0, "Campaign.Nemesis.RetreatHealthThresholdPercent", warnings),
                LegendaryLootMultiplier = SanitizeStat(nemSrc.LegendaryLootMultiplier, 3.0, 1.0, 15.0, "Campaign.Nemesis.LegendaryLootMultiplier", warnings)
            }
        };

        var audio = audioSrc with
        {
            CompanionMusicVolumePercent = SanitizeDouble(audioSrc.CompanionMusicVolumePercent, 65.0, 0.0, 100.0, "Audio.CompanionMusicVolumePercent", warnings),
            CompanionCommsVolumePercent = SanitizeDouble(audioSrc.CompanionCommsVolumePercent, 80.0, 0.0, 100.0, "Audio.CompanionCommsVolumePercent", warnings),
            CustomMusicFolderPath = string.IsNullOrWhiteSpace(audioSrc.CustomMusicFolderPath) ? null : audioSrc.CustomMusicFolderPath.Trim(),
            CustomCommsFolderPath = string.IsNullOrWhiteSpace(audioSrc.CustomCommsFolderPath) ? null : audioSrc.CustomCommsFolderPath.Trim(),
            PreAmbushSilenceSeconds = SanitizeDouble(audioSrc.PreAmbushSilenceSeconds, 5.5, 2.0, 15.0, "Audio.PreAmbushSilenceSeconds", warnings),
            RadioCalloutCooldownSeconds = SanitizeDouble(audioSrc.RadioCalloutCooldownSeconds, 4.0, 1.5, 30.0, "Audio.RadioCalloutCooldownSeconds", warnings)
        };

        var sanitized = profile with
        {
            SchemaVersion = profile.SchemaVersion <= 0 ? CombatDirectorProfile.CurrentSchemaVersion : profile.SchemaVersion,
            PresetId = string.IsNullOrWhiteSpace(profile.PresetId) ? "custom" : profile.PresetId.Trim(),
            ProfileName = string.IsNullOrWhiteSpace(profile.ProfileName) ? "Custom Profile" : profile.ProfileName.Trim(),
            Npc = npc,
            Player = player,
            SniperRifle = rifle,
            Loot = loot,
            SmokeAndWeather = smoke,
            Grenades = grenades,
            Modes = modes,
            Operations = operations,
            Campaign = campaign,
            Audio = audio,
            Safety = safety
        };

        return new SanitizationResult(sanitized, warnings);
    }

    public static StatSetting SanitizeStat(
        StatSetting? setting,
        double defaultValue,
        double minValue = 0.0,
        double? maxValue = null) =>
        SanitizeStat(setting, defaultValue, minValue, maxValue, statName: null, warnings: null);

    private static StatSetting SanitizeStat(
        StatSetting? setting,
        double defaultValue,
        double minValue,
        double? maxValue,
        string? statName,
        List<string>? warnings)
    {
        var fallback = ClampDomain(double.IsFinite(defaultValue) ? defaultValue : minValue, minValue, maxValue);
        if (setting is null)
        {
            return StatSetting.Fixed(fallback);
        }

        var value = ClampAndRecord(setting.Value, fallback, minValue, maxValue, statName is null ? null : $"{statName}.Value", warnings);
        var min = ClampAndRecord(setting.Min, fallback, minValue, maxValue, statName is null ? null : $"{statName}.Min", warnings);
        var max = ClampAndRecord(setting.Max, fallback, minValue, maxValue, statName is null ? null : $"{statName}.Max", warnings);

        if (min > max)
        {
            (min, max) = (max, min);
            if (statName is not null)
            {
                warnings?.Add($"{statName}: swapped inverted Min/Max bounds.");
            }
        }

        if (setting.Mode == StatSettingMode.Random)
        {
            value = Math.Clamp(value, min, max);
        }
        else
        {
            // Keep Min <= Max valid when switching Fixed -> Random in the UI without altering the Fixed Value.
            min = Math.Min(min, value);
            max = Math.Max(max, value);
        }

        return setting with
        {
            Value = value,
            Min = min,
            Max = max
        };
    }

    private static double SanitizeDouble(
        double candidate,
        double fallback,
        double minValue,
        double? maxValue,
        string fieldName,
        List<string> warnings) =>
        ClampAndRecord(candidate, ClampDomain(fallback, minValue, maxValue), minValue, maxValue, fieldName, warnings);

    private static int SanitizeInt(
        int candidate,
        int minValue,
        int maxValue,
        string fieldName,
        List<string> warnings)
    {
        var clamped = Math.Clamp(candidate, minValue, maxValue);
        if (clamped != candidate)
        {
            warnings.Add($"{fieldName}: adjusted from {candidate} to {clamped} for technical safety.");
        }

        return clamped;
    }

    private static double ClampAndRecord(
        double candidate,
        double fallback,
        double minValue,
        double? maxValue,
        string? fieldName,
        List<string>? warnings)
    {
        if (!double.IsFinite(candidate))
        {
            if (fieldName is not null)
            {
                warnings?.Add($"{fieldName}: non-finite value replaced with {fallback}.");
            }

            return fallback;
        }

        var clamped = ClampDomain(candidate, minValue, maxValue);
        if (Math.Abs(clamped - candidate) > 1e-12 && fieldName is not null)
        {
            warnings?.Add($"{fieldName}: adjusted from {candidate} to {clamped} for technical safety.");
        }

        return clamped;
    }

    private static double ClampDomain(double value, double minValue, double? maxValue)
    {
        var result = Math.Max(minValue, value);
        return maxValue.HasValue ? Math.Min(maxValue.Value, result) : result;
    }

    private static (int Min, int Max) SanitizeIntPair(
        int minCandidate,
        int maxCandidate,
        int minAllowed,
        string fieldName,
        List<string> warnings)
    {
        var min = Math.Max(minAllowed, minCandidate);
        var max = Math.Max(minAllowed, maxCandidate);
        if (min != minCandidate || max != maxCandidate)
        {
            warnings.Add($"{fieldName}: clamped negative stack/pick values to >= {minAllowed}.");
        }

        if (min > max)
        {
            (min, max) = (max, min);
            warnings.Add($"{fieldName}: swapped inverted min/max ({minCandidate}..{maxCandidate}).");
        }

        return (min, max);
    }

    private static (double Min, double Max) SanitizeDoublePair(
        double minCandidate,
        double maxCandidate,
        double fallbackMin,
        double fallbackMax,
        double minAllowed,
        string fieldName,
        List<string> warnings)
    {
        var min = ClampAndRecord(minCandidate, fallbackMin, minAllowed, null, $"{fieldName}.Min", warnings);
        var max = ClampAndRecord(maxCandidate, fallbackMax, minAllowed, null, $"{fieldName}.Max", warnings);
        if (min > max)
        {
            (min, max) = (max, min);
            warnings.Add($"{fieldName}: swapped inverted min/max.");
        }

        return (min, max);
    }
}
