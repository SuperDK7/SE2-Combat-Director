using SE2CombatDirector.Contracts.Calculations;
using SE2CombatDirector.Contracts.Profiles;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class CombatDirectorMathTests
{
    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(99, 1.0)]
    [InlineData(100, 1.35)]
    [InlineData(500, 1.35)]
    [InlineData(501, 1.75)]
    [InlineData(2000, 1.75)]
    [InlineData(2001, 2.25)]
    public void GetGridSizeSpawnMultiplier_MatchesPlanThresholds(int blockCount, double expectedMultiplier)
    {
        Assert.Equal(expectedMultiplier, CombatDirectorMath.GetGridSizeSpawnMultiplier(blockCount));
    }

    [Fact]
    public void ComputeWaveSquadCount_AppliesEscalationGridScalingAndCap()
    {
        var wave1 = CombatDirectorMath.ComputeWaveSquadCount(
            baseSquadSize: 4,
            waveNumber: 1,
            escalateOverTime: true,
            escalationPercentPerWave: 25,
            nearestGridBlockCount: 600,
            useGridSizeScaling: true,
            maxActivePluginNpcs: 28);

        var wave3 = CombatDirectorMath.ComputeWaveSquadCount(
            baseSquadSize: 4,
            waveNumber: 3,
            escalateOverTime: true,
            escalationPercentPerWave: 25,
            nearestGridBlockCount: 600,
            useGridSizeScaling: true,
            maxActivePluginNpcs: 28);

        var capped = CombatDirectorMath.ComputeWaveSquadCount(
            baseSquadSize: 20,
            waveNumber: 5,
            escalateOverTime: true,
            escalationPercentPerWave: 50,
            nearestGridBlockCount: 3000,
            useGridSizeScaling: true,
            maxActivePluginNpcs: 28);

        Assert.Equal(7, wave1); // 4 * 1.75 = 7
        Assert.Equal(11, wave3); // 4 * 1.5 * 1.75 = 10.5 -> 11
        Assert.Equal(28, capped);
    }

    [Theory]
    [InlineData(ParatrooperDropPattern.BullseyeCenter, 0.0, 18.0)]
    [InlineData(ParatrooperDropPattern.PerimeterCircle, 45.0, 110.0)]
    [InlineData(ParatrooperDropPattern.HighGroundHilltop, 50.0, 140.0)]
    public void ComputeParatrooperDropOffsets_StayWithinD6Radii(
        ParatrooperDropPattern pattern,
        double minRadius,
        double maxRadius)
    {
        var offsets = CombatDirectorMath.ComputeParatrooperDropOffsets(pattern, 12, new Random(123));
        Assert.Equal(12, offsets.Count);

        foreach (var pt in offsets)
        {
            var r = Math.Sqrt((pt.X * pt.X) + (pt.Z * pt.Z));
            Assert.InRange(r, minRadius - 1e-6, maxRadius + 1e-6);
        }
    }

    [Fact]
    public void ComputeParatrooperDropOffsets_TightClusterAndScatterRandom_MatchPhase6Geometry()
    {
        var tight = CombatDirectorMath.ComputeParatrooperDropOffsets(ParatrooperDropPattern.TightCluster, 8, new Random(77));
        Assert.Equal(8, tight.Count);
        var avgX = tight.Average(p => p.X);
        var avgZ = tight.Average(p => p.Z);
        var centerDist = Math.Sqrt((avgX * avgX) + (avgZ * avgZ));
        Assert.InRange(centerDist, 18.0, 52.0);
        foreach (var pt in tight)
        {
            var dx = pt.X - avgX;
            var dz = pt.Z - avgZ;
            var distFromCluster = Math.Sqrt((dx * dx) + (dz * dz));
            Assert.True(distFromCluster <= 10.0, $"TightCluster trooper drifted {distFromCluster:0.##} m from cluster center.");
        }

        var scatter = CombatDirectorMath.ComputeParatrooperDropOffsets(ParatrooperDropPattern.ScatterRandom, 20, new Random(99));
        Assert.Equal(20, scatter.Count);
        foreach (var pt in scatter)
        {
            var r = Math.Sqrt((pt.X * pt.X) + (pt.Z * pt.Z));
            Assert.InRange(r, 12.0 - 1e-6, 110.0 + 1e-6);
        }
    }

    [Theory]
    [InlineData(WaveFormationMode.Approach)]
    [InlineData(WaveFormationMode.Pincer)]
    [InlineData(WaveFormationMode.Surround360)]
    [InlineData(WaveFormationMode.Random)]
    public void ComputeWaveSpawnOffsets_StayWithinConfiguredRing(WaveFormationMode formation)
    {
        var offsets = CombatDirectorMath.ComputeWaveSpawnOffsets(
            formation,
            count: 8,
            minRadiusMeters: 80.0,
            maxRadiusMeters: 130.0,
            approachBearingRadians: 0.5,
            random: new Random(7));

        Assert.Equal(8, offsets.Count);
        foreach (var pt in offsets)
        {
            var r = Math.Sqrt((pt.X * pt.X) + (pt.Z * pt.Z));
            Assert.InRange(r, 80.0 - 1e-6, 130.0 + 1e-6);
        }
    }

    [Theory]
    [InlineData(0.0, 10.0, 10.0, 0.0)]
    [InlineData(25.0, 10.0, 10.0, 0.25)]
    [InlineData(35.0, 10.0, 5.0, 0.35)]
    [InlineData(50.0, 10.0, 10.0, 0.50)]
    [InlineData(80.0, 10.0, 4.0, 0.80)]
    public void ComputeBoatmanWeightScaleFactor_ProducesExpectedSamplingShare(
        double ratioPercent,
        double totalRenegadeWeight,
        double totalBoatmanWeight,
        double expectedShare)
    {
        var factor = CombatDirectorMath.ComputeBoatmanWeightScaleFactor(ratioPercent, totalRenegadeWeight, totalBoatmanWeight);
        var scaledBoatman = totalBoatmanWeight * factor;
        var actualShare = scaledBoatman / (totalRenegadeWeight + scaledBoatman);

        Assert.InRange(actualShare, expectedShare - 1e-6, expectedShare + 1e-6);
    }

    [Fact]
    public void ComputeBoatmanWeightScaleFactor_FullBoatmanRatioReturnsPositiveInfinity()
    {
        var factor = CombatDirectorMath.ComputeBoatmanWeightScaleFactor(100.0, 10.0, 10.0);
        Assert.True(double.IsPositiveInfinity(factor));
    }
}
