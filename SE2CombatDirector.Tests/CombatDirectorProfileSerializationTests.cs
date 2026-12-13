using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Serialization;
using SE2CombatDirector.Contracts.Validation;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class CombatDirectorProfileSerializationTests
{
    [Fact]
    public void AllBuiltInPresets_RoundTripThroughJsonIdentically()
    {
        foreach (var preset in BuiltInCombatPresets.All)
        {
            var json = CombatJsonOptions.SerializeProfile(preset);
            var roundTripped = CombatJsonOptions.DeserializeProfile(json);

            Assert.NotNull(roundTripped);
            Assert.Equal(preset, roundTripped);
        }
    }

    [Fact]
    public void SerializedJson_UsesReadableStringEnums_AndStatSettingRandomResolveStaysInRange()
    {
        var profile = BuiltInCombatPresets.ProtocolRambo;
        var json = CombatJsonOptions.SerializeProfile(profile);

        Assert.Contains("\"heavyRifle\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"random\"", json, StringComparison.OrdinalIgnoreCase);

        var rng = new Random(42);
        var stat = StatSetting.Random(120.0, 250.0);
        for (var i = 0; i < 100; i++)
        {
            var roll = stat.Resolve(rng);
            Assert.InRange(roll, 120.0, 250.0);
        }
    }

    [Fact]
    public void PartialJson_DeserializesAndRecoversMissingSectionsAfterSanitization()
    {
        const string partialJson = """
            {
              "presetId": "minimal",
              "profileName": "Minimal Test",
              "npc": null,
              "grenades": {
                "enableNpcFragSubstitute": true
              }
            }
            """;

        var deserialized = CombatJsonOptions.DeserializeProfile(partialJson);
        Assert.NotNull(deserialized);

        var sanitized = CombatProfileSanitizer.Sanitize(deserialized);
        Assert.NotNull(sanitized.Npc);
        Assert.Equal(60.0, sanitized.Npc.SightRangeMeters.Value);
        Assert.False(sanitized.Grenades.EnableNpcFragSubstitute);
        Assert.Equal(5, sanitized.Grenades.MaxGrenadesPerNpc);
        Assert.Equal(1.5, sanitized.Grenades.SimulatedGrenadeExplosionRadiusMeters);
        Assert.False(sanitized.Grenades.DisableGrenadeVoxelDamage);
        Assert.Equal(6, sanitized.Grenades.GrenadeMaxVoxelHardness);
        Assert.Equal(1.0, sanitized.Grenades.ExplosionRadiusScale);
        Assert.False(sanitized.Grenades.DisableVoxelCraterDamage);
        Assert.Equal(10, sanitized.Grenades.MaxRocketVoxelHardness);
    }

    [Fact]
    public void MeltdownAndPlayerLoadoutSettings_RoundTripThroughJsonIdentically()
    {
        var custom = new CombatDirectorProfile
        {
            PresetId = "meltdown-loadout",
            ProfileName = "Meltdown & Loadout Test",
            Player = new PlayerCombatSettings
            {
                Loadout = new PlayerLoadoutSettings
                {
                    GrantOnWingmanSpawn = true,
                    AutoGrantStartingGear = true,
                    IncludeRifle = true,
                    RifleAmmoCount = 12,
                    IncludePistol = true,
                    PistolAmmoCount = 6,
                    IncludeRocketLauncher = true,
                    RocketAmmoCount = 4,
                    FragGrenadeCount = 3,
                    FlashbangCount = 2,
                    IncludeMedkits = true,
                    MedkitCount = 4,
                    IncludeSuitBatteries = true,
                    SuitBatteryCount = 2,
                    IncludeJetpackFuel = false,
                    JetpackFuelCount = 0
                }
            },
            Operations = new WorldOperationsSettings
            {
                Evacuation = new EmergencyEvacuationSettings
                {
                    Enabled = true,
                    CountdownMinutes = StatSetting.Fixed(1.0),
                    MeltdownBlastRadiusMeters = 70.0,
                    DetonationPlacement = MeltdownDetonationPlacement.GroundLevel,
                    SubsurfaceDepthMeters = 8.5,
                    CoreCenterMode = MeltdownCenterMode.NearestPlayerBase,
                    SpawnFalloutWindstormOnDetonation = false,
                    HardcoreDestroyGridOnMeltdown = true
                }
            }
        };

        var json = CombatJsonOptions.SerializeProfile(custom);
        var roundTripped = CombatJsonOptions.DeserializeProfile(json);
        Assert.NotNull(roundTripped);
        Assert.Equal(custom.Player.Loadout, roundTripped.Player.Loadout);
        Assert.Equal(custom.Operations.Evacuation, roundTripped.Operations.Evacuation);
    }

    [Fact]
    public void CleanSlateAndAutoSupportSafetyFlags_DefaultTrueAndRoundTripWhenToggledOff()
    {
        var defaults = new CombatDirectorProfile();
        Assert.True(defaults.Safety.AutoClearPreviousOnWorldLoad);
        Assert.True(defaults.Safety.AutoDeploySupportOnWorldStart);
        Assert.Equal("clear-all-previous", SE2CombatDirector.Contracts.BridgeProtocolConstants.Actions.ClearAllPrevious);

        // Older JSON files that omit the v1.3.0 Safety flags default to true.
        const string legacyJson = """{"presetId":"legacy","profileName":"Legacy","safety":{"allowInCreativeWorlds":false}}""";
        var parsedLegacy = CombatJsonOptions.DeserializeProfile(legacyJson);
        Assert.NotNull(parsedLegacy);
        Assert.True(parsedLegacy.Safety.AutoClearPreviousOnWorldLoad);
        Assert.True(parsedLegacy.Safety.AutoDeploySupportOnWorldStart);

        // Toggling both flags off round-trips cleanly through JSON and sanitization.
        var disabled = defaults with
        {
            Safety = defaults.Safety with
            {
                AutoClearPreviousOnWorldLoad = false,
                AutoDeploySupportOnWorldStart = false
            }
        };
        var roundTripped = CombatProfileSanitizer.Sanitize(
            CombatJsonOptions.DeserializeProfile(CombatJsonOptions.SerializeProfile(disabled))!);
        Assert.False(roundTripped.Safety.AutoClearPreviousOnWorldLoad);
        Assert.False(roundTripped.Safety.AutoDeploySupportOnWorldStart);
    }

    [Fact]
    public void BuiltInPresetsAndWarDemo_DefaultToVanillaPlayerHealthAndZeroRegen()
    {
        foreach (var preset in BuiltInCombatPresets.All)
        {
            Assert.Equal(100.0, preset.Player.MaxHealth.RepresentativeValue);
            Assert.Equal(1.0, preset.Player.DamageTakenMultiplier.RepresentativeValue);
            Assert.Equal(0.0, preset.Player.HealthRegenPerSecond.RepresentativeValue);
        }

        var warDemo = BuiltInCombatPresets.CreateWarDemoProfile();
        Assert.Equal(100.0, warDemo.Player.MaxHealth.RepresentativeValue);
        Assert.Equal(1.0, warDemo.Player.DamageTakenMultiplier.RepresentativeValue);
        Assert.Equal(0.0, warDemo.Player.HealthRegenPerSecond.RepresentativeValue);

        var rolledChaos = BuiltInCombatPresets.RollChaosEncounter(new Random(42));
        Assert.Equal(100.0, rolledChaos.Player.MaxHealth.RepresentativeValue);
        Assert.Equal(1.0, rolledChaos.Player.DamageTakenMultiplier.RepresentativeValue);
        Assert.Equal(0.0, rolledChaos.Player.HealthRegenPerSecond.RepresentativeValue);
    }
}
