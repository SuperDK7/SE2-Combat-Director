using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Threat;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class ThreatCodenameGeneratorTests
{
    [Fact]
    public void BuiltInPresets_MapToExpectedThreatTiersAndCodenames()
    {
        var vanilla = ThreatRatingCalculator.Evaluate(BuiltInCombatPresets.VanillaStandard);
        Assert.InRange(vanilla.Score, 0, 15);
        Assert.Equal("Sector Cadets", vanilla.Codename);

        var eagle = ThreatRatingCalculator.Evaluate(BuiltInCombatPresets.EagleEyePatrol);
        Assert.InRange(eagle.Score, 16, 35);
        Assert.Equal("Outpost Skirmishers", eagle.Codename);

        var parity = ThreatRatingCalculator.Evaluate(BuiltInCombatPresets.RifleParityMax);
        Assert.InRange(parity.Score, 36, 55);
        Assert.Equal("Hardened Marauders", parity.Codename);

        var ghost = ThreatRatingCalculator.Evaluate(BuiltInCombatPresets.GhostReconOverwatch);
        Assert.InRange(ghost.Score, 36, 55);
        Assert.Equal("Deadeye Overwatch", ghost.Codename);

        var shock = ThreatRatingCalculator.Evaluate(BuiltInCombatPresets.BoatmanShockBattalion);
        Assert.InRange(shock.Score, 56, 75);
        Assert.Equal("Skyfall Drop Battalion", shock.Codename);

        var siege = ThreatRatingCalculator.Evaluate(BuiltInCombatPresets.VerdureSiegeProtocol);
        Assert.InRange(siege.Score, 76, 92);
        Assert.Equal("Apex Boatman Siege", siege.Codename);

        var rambo = ThreatRatingCalculator.Evaluate(BuiltInCombatPresets.ProtocolRambo);
        Assert.InRange(rambo.Score, 93, 100);
        Assert.Equal("OMEGA THREAT: PROTOCOL RAMBO", rambo.Codename);
    }

    [Fact]
    public void PlayerBuffs_StrictlyLowerThreatScore()
    {
        var baseline = BuiltInCombatPresets.BoatmanShockBattalion with
        {
            Player = new PlayerCombatSettings(),
            SniperRifle = new SniperRifleSettings { Enabled = false }
        };

        var buffed = baseline with
        {
            Player = new PlayerCombatSettings
            {
                MaxHealth = StatSetting.Fixed(300.0),
                DamageTakenMultiplier = StatSetting.Fixed(0.45),
                BulletDamageVsNpcMultiplier = StatSetting.Fixed(2.5),
                MedkitCooldownSeconds = StatSetting.Fixed(3.0),
                HealthRegenPerSecond = StatSetting.Fixed(3.0)
            },
            SniperRifle = new SniperRifleSettings
            {
                Enabled = true,
                RangeMeters = StatSetting.Fixed(250.0)
            }
        };

        var baselineScore = ThreatRatingCalculator.Evaluate(baseline);
        var buffedScore = ThreatRatingCalculator.Evaluate(buffed);

        Assert.True(buffedScore.PlayerMitigationPoints > baselineScore.PlayerMitigationPoints);
        Assert.True(buffedScore.Score < baselineScore.Score);
    }

    [Fact]
    public void CompleteChaos_ProducesDeterministicChaosArchetypeWithinSupportedList()
    {
        var first = ThreatCodenameGenerator.GenerateAssessment(BuiltInCombatPresets.CompleteChaos);
        var second = ThreatCodenameGenerator.GenerateAssessment(BuiltInCombatPresets.CompleteChaos);

        Assert.InRange(first.Score, 0, 100);
        Assert.NotNull(first.ChaosArchetype);
        Assert.Contains(first.ChaosArchetype, ThreatCodenameGenerator.ChaosArchetypes);
        Assert.Equal(first, second);
    }
}
