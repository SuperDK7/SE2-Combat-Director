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
}
