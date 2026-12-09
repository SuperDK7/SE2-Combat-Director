using System.Text.Json;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Audio;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Contracts.Threat;
using SE2CombatDirector.Contracts.Validation;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class Se2411CompatibilityTests
{
    [Fact]
    public void LegacySchemaV1Json_Without411Properties_DeserializesWithSafeDefaults()
    {
        const string pre411Json = """
            {
              "schemaVersion": 1,
              "presetId": "legacy-custom",
              "profileName": "Legacy VS4.1 Profile",
              "npc": {
                "sightRangeMeters": { "mode": "Fixed", "value": 90 }
              },
              "grenades": {
                "enableNpcGrenades": true,
                "enableNpcFlashbangSubstitute": true
              },
              "loot": {
                "presetMode": "Generous",
                "enableBoatmanRicherLoot": true
              }
            }
            """;

        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var deserialized = JsonSerializer.Deserialize<CombatDirectorProfile>(pre411Json, jsonOptions);
        Assert.NotNull(deserialized);

        var report = CombatProfileSanitizer.SanitizeWithReport(deserialized!);
        Assert.Empty(report.Warnings);

        var p = report.Profile;
        Assert.Equal(1, p.SchemaVersion);
        Assert.Equal(0.0, p.Npc.JetpackRatioPercent.Value);
        Assert.Equal(1.0, p.Npc.JetpackThrustMultiplier.Value);
        Assert.Equal(1.0, p.Npc.BackpackWeakSpotHealthMultiplier.Value);
        Assert.True(p.Npc.ScaleBackpackWeakSpotWithNpcHealth);

        Assert.True(p.Grenades.EnableNpcGrenades);
        Assert.True(p.Grenades.EnableNativeKeenGrenadesWhenDetected);
        Assert.False(p.Grenades.EnableNpcNativeFlashbangs);
        Assert.False(p.Grenades.StripVanillaNpcGrenadesWhenDisabled);
        Assert.False(p.Grenades.DisableJetpackExplosionVoxelDamage);
        Assert.False(p.Grenades.DisableGrenadeVoxelDamage);
        Assert.Equal(6, p.Grenades.GrenadeMaxVoxelHardness);

        Assert.False(p.Modes.Paratroopers.UseJetpackAirborneTroopers);
        Assert.False(p.Modes.Boss.EnableJetpackBoss);
        Assert.True(p.Modes.Boss.ScaleBossBackpackWeakSpot);
        Assert.True(p.Modes.Boss.DisableBackpackInstantMalfunction);

        Assert.False(p.Loot.EnableGrenadeLootDrops);
        Assert.False(p.Loot.EnableBlockSchematicRewards);
        Assert.True(p.Operations.BaseEscalation.UseNativeJetpackRoofFlankers);
        Assert.False(p.Operations.NightStealth.EnableTacticalSuitNightVision);
        Assert.True(p.Campaign.Nemesis.AllowJetpackNemesis);
    }

    [Fact]
    public void Sanitizer_ClampsOutOfRange411Fields_AndPreservesValidDefaults()
    {
        var dirty = new CombatDirectorProfile
        {
            Npc = new NpcCombatSettings
            {
                JetpackRatioPercent = StatSetting.Fixed(150.0),
                JetpackThrustMultiplier = StatSetting.Fixed(12.0),
                BackpackWeakSpotHealthMultiplier = StatSetting.Fixed(0.01)
            },
            Grenades = new GrenadeSettings
            {
                NpcNativeFlashbangSharePercent = 180.0
            },
            Loot = new LootDropSettings
            {
                FragGrenadeLootMaxStack = 99,
                FlashbangLootMaxStack = -4,
                BlockSchematicRewardChancePercent = 250.0
            },
            Modes = new CombatModesSettings
            {
                Paratroopers = new ParatrooperSettings { JetpackTrooperSharePercent = -10.0 },
                Boss = new BossSettings { JetpackEscortSharePercent = 120.0 }
            }
        };

        var result = CombatProfileSanitizer.SanitizeWithReport(dirty);
        var p = result.Profile;

        Assert.NotEmpty(result.Warnings);
        Assert.Equal(100.0, p.Npc.JetpackRatioPercent.Value);
        Assert.Equal(4.0, p.Npc.JetpackThrustMultiplier.Value);
        Assert.Equal(0.25, p.Npc.BackpackWeakSpotHealthMultiplier.Value);
        Assert.Equal(100.0, p.Grenades.NpcNativeFlashbangSharePercent);
        Assert.Equal(10, p.Loot.FragGrenadeLootMaxStack);
        Assert.Equal(0, p.Loot.FlashbangLootMaxStack);
        Assert.Equal(100.0, p.Loot.BlockSchematicRewardChancePercent);
        Assert.Equal(0.0, p.Modes.Paratroopers.JetpackTrooperSharePercent);
        Assert.Equal(100.0, p.Modes.Boss.JetpackEscortSharePercent);
    }

    [Fact]
    public void VanillaStandard_RemainsStrictlyVanilla_WhileCombatPresetsEnable411Features()
    {
        var vanilla = BuiltInCombatPresets.VanillaStandard;
        Assert.Equal(0.0, vanilla.Npc.JetpackRatioPercent.Value);
        Assert.False(vanilla.Grenades.EnableNpcGrenades);
        Assert.False(vanilla.Grenades.DisableJetpackExplosionVoxelDamage);
        Assert.False(vanilla.Loot.EnableGrenadeLootDrops);
        Assert.False(vanilla.Loot.EnableBlockSchematicRewards);
        Assert.False(vanilla.Modes.Paratroopers.UseJetpackAirborneTroopers);
        Assert.False(vanilla.Modes.Boss.EnableJetpackBoss);
        Assert.False(vanilla.Operations.NightStealth.EnableTacticalSuitNightVision);
        Assert.Equal(8, ThreatRatingCalculator.Evaluate(vanilla).Score);

        var boatman = BuiltInCombatPresets.BoatmanShockBattalion;
        Assert.True(boatman.Npc.JetpackRatioPercent.Max > 0.0);
        Assert.True(boatman.Grenades.EnableNpcGrenades);
        Assert.True(boatman.Modes.Paratroopers.UseJetpackAirborneTroopers);
        Assert.Empty(CombatProfileSanitizer.SanitizeWithReport(boatman).Warnings);

        var chaos = BuiltInCombatPresets.CompleteChaos;
        Assert.True(chaos.Loot.EnableGrenadeLootDrops);
        Assert.True(chaos.Loot.EnableBlockSchematicRewards);
        Assert.True(chaos.Npc.JetpackRatioPercent.Max > 0.0);
        Assert.False(chaos.Operations.NightStealth.EnableTacticalSuitNightVision);
        Assert.Empty(CombatProfileSanitizer.SanitizeWithReport(chaos).Warnings);

        var supplyLine = BuiltInCombatPresets.CreateLootPreset(LootPresetMode.SupplyLine);
        Assert.True(supplyLine.EnableGrenadeLootDrops);
        Assert.True(supplyLine.EnableBlockSchematicRewards);
    }

    [Fact]
    public void VocalCatalog_AndProtocol_IncludeJetpackAndNightVisionMembers()
    {
        Assert.Equal("toggle-night-vision", BridgeProtocolConstants.Actions.ToggleNightVision);

        var telemetry = new CombatTelemetrySnapshot
        {
            JetpackHostilesAlive = 4,
            IsNightVisionActive = true
        };
        Assert.Equal(4, telemetry.JetpackHostilesAlive);
        Assert.True(telemetry.IsNightVisionActive);

        foreach (var cue in new[]
        {
            TacticalVocalCatalog.CueKeys.JetpackHostileInbound,
            TacticalVocalCatalog.CueKeys.BackpackMalfunction
        })
        {
            var resolved = TacticalVocalCatalog.Resolve(
                cue,
                TacticalRadioVoiceStyle.MixedFemaleForwardCrew,
                isPilotingGrid: false);
            Assert.Equal(cue, resolved.CueKey);
            Assert.False(string.IsNullOrWhiteSpace(resolved.SpokenText));
        }
    }
}
