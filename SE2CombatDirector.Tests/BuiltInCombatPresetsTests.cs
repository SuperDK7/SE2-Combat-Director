using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Validation;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class BuiltInCombatPresetsTests
{
    [Fact]
    public void AllBuiltInPresets_AreCompleteUniqueAndPassSanitizerWithZeroWarnings()
    {
        Assert.Equal(12, BuiltInCombatPresets.All.Count);
        Assert.Equal(12, BuiltInCombatPresets.All.Select(p => p.PresetId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(12, BuiltInCombatPresets.All.Select(p => p.ProfileName).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        foreach (var preset in BuiltInCombatPresets.All)
        {
            var report = CombatProfileSanitizer.SanitizeWithReport(preset);
            Assert.Empty(report.Warnings);
            Assert.Equal(preset, report.Profile);
        }
    }

    [Fact]
    public void BuiltInPresets_MatchMasterPlanSpecifications()
    {
        var vanilla = BuiltInCombatPresets.VanillaStandard;
        Assert.Equal(60.0, vanilla.Npc.SightRangeMeters.Value);
        Assert.Equal(60.0, vanilla.Npc.EngagementRangeMeters.Value);
        Assert.Equal(1.0, vanilla.Npc.HealthMultiplier.Value);
        Assert.False(vanilla.SniperRifle.Enabled);
        Assert.Equal(LootPresetMode.Vanilla, vanilla.Loot.PresetMode);
        Assert.False(vanilla.Grenades.EnableNpcFlashbangSubstitute);
        Assert.Equal(1.0, vanilla.Grenades.ExplosionRadiusScale);
        Assert.False(vanilla.Grenades.DisableVoxelCraterDamage);
        Assert.Equal(10, vanilla.Grenades.MaxRocketVoxelHardness);
        Assert.False(vanilla.Audio.EnableCompanionRadioComms);
        Assert.False(vanilla.Audio.EnableWindowsTtsRadioAnnouncer);
        Assert.False(vanilla.Audio.EnableInGameComputerSuitVocals);
        Assert.False(vanilla.Audio.EnablePreAmbushEerieSilence);
        Assert.False(vanilla.Audio.EnableNightStalkerSpatialAudio);

        var eagle = BuiltInCombatPresets.EagleEyePatrol;
        Assert.Equal(85.0, eagle.Npc.SightRangeMeters.Value);
        Assert.Equal(60.0, eagle.Npc.SquadAlertRadiusMeters.Value);
        Assert.True(eagle.Npc.SmarterTactics);
        Assert.Equal(LootPresetMode.Generous, eagle.Loot.PresetMode);

        var parity = BuiltInCombatPresets.RifleParityMax;
        Assert.Equal(150.0, parity.Npc.SightRangeMeters.Value);
        Assert.Equal(150.0, parity.Npc.EngagementRangeMeters.Value);
        Assert.True(parity.Npc.UseGridSizeScaling);
        Assert.Equal(150.0, parity.Player.MaxHealth.Value);
        Assert.True(parity.Modes.Ambush.Enabled);

        var ghost = BuiltInCombatPresets.GhostReconOverwatch;
        Assert.Equal(200.0, ghost.Npc.SightRangeMeters.Value);
        Assert.Equal(80.0, ghost.Npc.EngagementRangeMeters.Value);
        Assert.True(ghost.Npc.GhostSnipers.Enabled);
        Assert.Equal(300.0, ghost.Npc.GhostSnipers.SightRangeMeters.Value);
        Assert.Equal(250.0, ghost.Npc.GhostSnipers.EngagementRangeMeters.Value);
        Assert.True(ghost.SniperRifle.Enabled);
        Assert.Equal(250.0, ghost.SniperRifle.RangeMeters.Value);
        Assert.Equal(4.0, ghost.SniperRifle.ScopeZoomMultiplier.Value);

        var shock = BuiltInCombatPresets.BoatmanShockBattalion;
        Assert.Equal(50.0, shock.Npc.BoatmanRatioPercent.Value);
        Assert.Equal(200.0, shock.Player.MaxHealth.Value);
        Assert.Equal(0.75, shock.Player.DamageTakenMultiplier.Value);
        Assert.True(shock.Modes.Paratroopers.Enabled);

        var siege = BuiltInCombatPresets.VerdureSiegeProtocol;
        Assert.Equal(StatSettingMode.Random, siege.Npc.SightRangeMeters.Mode);
        Assert.Equal(120.0, siege.Npc.SightRangeMeters.Min);
        Assert.Equal(250.0, siege.Npc.SightRangeMeters.Max);
        Assert.Equal(5.0, siege.Player.MedkitCooldownSeconds.Value);
        Assert.True(siege.Modes.Waves.Enabled);
        Assert.Equal(5.0, siege.Modes.Waves.IntervalMinutes.Value);

        var rambo = BuiltInCombatPresets.ProtocolRambo;
        Assert.True(rambo.Modes.Boss.Enabled);
        Assert.Equal(3300.0, rambo.Modes.Boss.BossHealth.Value);
        Assert.Equal(RamboWeaponMode.HeavyRifle, rambo.Modes.Boss.WeaponMode);
        Assert.True(rambo.Modes.Boss.RocketsOnlyAgainstShipsAndBases);
        Assert.True(rambo.Modes.Boss.DropBonusWeaponAndSuppliesOnDeath);
        Assert.Equal(250.0, rambo.Player.MaxHealth.Value);
        Assert.True(rambo.SniperRifle.Enabled);

        // Verify B-02 vanilla-inert defaults on new LootDropSettings() and D6-1 SupplyLine preset values
        var defaultLoot = new LootDropSettings();
        Assert.Equal(LootPresetMode.Vanilla, defaultLoot.PresetMode);
        Assert.Equal(1, defaultLoot.AmmoMinStack);
        Assert.Equal(5, defaultLoot.AmmoMaxStack);
        Assert.Equal(0.7, defaultLoot.ConsumableNoItemProbability);
        Assert.False(defaultLoot.EnableBoatmanRicherLoot);

        var supplyLineLoot = BuiltInCombatPresets.CreateLootPreset(LootPresetMode.SupplyLine);
        Assert.Equal(LootPresetMode.SupplyLine, supplyLineLoot.PresetMode);
        Assert.Equal(0.0, supplyLineLoot.ConsumableNoItemProbability);
        Assert.Equal(2, supplyLineLoot.MedkitMinStack);
        Assert.Equal(4, supplyLineLoot.MedkitMaxStack);
        Assert.Equal(1, eagle.Loot.AmmoMinStack);
        Assert.Equal(5, eagle.Loot.AmmoMaxStack);

        var chaos = BuiltInCombatPresets.CompleteChaos;
        Assert.True(chaos.Modes.Chaos.Enabled);
        Assert.Equal(StatSettingMode.Random, chaos.Npc.SquadSize.Mode);
        Assert.Equal(1.0, chaos.Npc.SquadSize.Min);
        Assert.Equal(20.0, chaos.Npc.SquadSize.Max);

        var nightSpecOps = BuiltInCombatPresets.SpecOpsNightInfiltration;
        Assert.True(nightSpecOps.Operations.NightStealth.EnableNightDarknessAmbush);
        Assert.True(nightSpecOps.Operations.NightStealth.EnableFlashlightConeOutposts);
        Assert.Equal(CoverMovementDoctrine.TacticalCoverBound, nightSpecOps.Operations.NightStealth.CoverDoctrine);
        Assert.True(nightSpecOps.Grenades.EnableNpcFlashbangSubstitute);
        Assert.True(nightSpecOps.Grenades.DisableGrenadeVoxelDamage);
        Assert.True(nightSpecOps.Audio.EnableCompanionRadioComms);
        Assert.True(nightSpecOps.Audio.EnableWindowsTtsRadioAnnouncer);
        Assert.True(nightSpecOps.Audio.EnablePreAmbushEerieSilence);
        Assert.True(nightSpecOps.Audio.EnableNightStalkerSpatialAudio);
        Assert.True(nightSpecOps.Audio.EnableSwatWingmanComms);

        var convoyWar = BuiltInCombatPresets.PlanetaryConvoyOutpostWar;
        Assert.True(convoyWar.Operations.Convoys.Enabled);
        Assert.True(convoyWar.Operations.EnemyBunkers.Enabled);
        Assert.True(convoyWar.Campaign.Wingman.Enabled);
        Assert.Equal(WingmanGenderMode.Female, convoyWar.Campaign.Wingman.GenderMode);
        Assert.True(convoyWar.Grenades.EnableNpcFlashbangSubstitute);

        var nemesisUprising = BuiltInCombatPresets.NemesisUprising;
        Assert.True(nemesisUprising.Campaign.Nemesis.Enabled);
        Assert.True(nemesisUprising.Operations.BaseEscalation.Enabled);
        Assert.True(nemesisUprising.Operations.BaseEscalation.EnableArtilleryBombardmentAtHighTier);
        Assert.True(nemesisUprising.Grenades.EnableNpcFlashbangSubstitute);

        var omegaEvac = BuiltInCombatPresets.OmegaBaseEvacuation;
        Assert.True(omegaEvac.Operations.Evacuation.Enabled);
        Assert.Equal(10.0, omegaEvac.Operations.Evacuation.CountdownMinutes.Value);
        Assert.Equal(WingmanGenderMode.DuoMaleAndFemale, omegaEvac.Campaign.Wingman.GenderMode);
        Assert.True(omegaEvac.Grenades.EnableNpcFlashbangSubstitute);
    }

    [Fact]
    public void TryGetById_And_RollChaosEncounter_BehaveDeterministically()
    {
        Assert.Same(BuiltInCombatPresets.GhostReconOverwatch, BuiltInCombatPresets.TryGetById("ghost-recon-overwatch"));
        Assert.Same(BuiltInCombatPresets.ProtocolRambo, BuiltInCombatPresets.TryGetById("Protocol: RAMBO"));
        Assert.Null(BuiltInCombatPresets.TryGetById("non-existent"));
        Assert.Same(BuiltInCombatPresets.VanillaStandard, BuiltInCombatPresets.GetByIdOrVanilla(null));

        for (var seed = 0; seed < 25; seed++)
        {
            var rolled = BuiltInCombatPresets.RollChaosEncounter(new Random(seed));
            var report = CombatProfileSanitizer.SanitizeWithReport(rolled);
            Assert.Empty(report.Warnings);
            Assert.StartsWith("Chaos:", rolled.ProfileName, StringComparison.Ordinal);
        }
    }
}
