using SE2CombatDirector.Contracts.Calculations;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class CombatDirectorMathPhase7Tests
{
    [Fact]
    public void ComputeBaseSiegeEscalationMultiplier_ScalesSmoothlyAndClampsToRange()
    {
        var starter = CombatDirectorMath.ComputeBaseSiegeEscalationMultiplier(
            blockCount: 40,
            activePowerBlocks: 0,
            activeTurrets: 0);
        Assert.Equal(1.0, starter);

        var midBase = CombatDirectorMath.ComputeBaseSiegeEscalationMultiplier(
            blockCount: 600,
            activePowerBlocks: 4,
            activeTurrets: 2);
        Assert.InRange(midBase, 1.5, 2.2);

        var fortress = CombatDirectorMath.ComputeBaseSiegeEscalationMultiplier(
            blockCount: 5000,
            activePowerBlocks: 20,
            activeTurrets: 12);
        Assert.InRange(fortress, 2.1, 3.0);

        var turretsDisabled = CombatDirectorMath.ComputeBaseSiegeEscalationMultiplier(
            blockCount: 600,
            activePowerBlocks: 4,
            activeTurrets: 10,
            scaleByTurrets: false);
        Assert.True(turretsDisabled < fortress);
    }

    [Fact]
    public void IsPointInsideFlashlightCone_EnforcesBeamGeometryAndLightsOnPunishment()
    {
        // Guard at origin looking along +Z (0, 0, 1), 40 deg cone, 32 m range
        // 1. Player straight ahead at 20 m with lights OFF -> spotted inside cone
        Assert.True(CombatDirectorMath.IsPointInsideFlashlightCone(
            0, 0, 0,
            0, 0, 1,
            0, 0, 20,
            coneRangeMeters: 32.0,
            coneDegrees: 40.0,
            playerLightsOn: false,
            lightsOnDetectionMeters: 95.0));

        // 2. Player flanking directly behind guard at 15 m with lights OFF -> stealthy!
        Assert.False(CombatDirectorMath.IsPointInsideFlashlightCone(
            0, 0, 0,
            0, 0, 1,
            0, 0, -15,
            coneRangeMeters: 32.0,
            coneDegrees: 40.0,
            playerLightsOn: false,
            lightsOnDetectionMeters: 95.0));

        // 3. Same flanking player turns suit/rover lights ON at 70 m -> spotted immediately!
        Assert.True(CombatDirectorMath.IsPointInsideFlashlightCone(
            0, 0, 0,
            0, 0, 1,
            0, 0, -70,
            coneRangeMeters: 32.0,
            coneDegrees: 40.0,
            playerLightsOn: true,
            lightsOnDetectionMeters: 95.0));

        // 4. Player straight ahead but beyond flashlight beam (45 m > 32 m) with lights OFF -> hidden in the dark
        Assert.False(CombatDirectorMath.IsPointInsideFlashlightCone(
            0, 0, 0,
            0, 0, 1,
            0, 0, 45,
            coneRangeMeters: 32.0,
            coneDegrees: 40.0,
            playerLightsOn: false,
            lightsOnDetectionMeters: 95.0));
    }

    [Fact]
    public void ComputeSurfaceWaypointStep_AdvancesSmoothlyAndSnapsOnArrival()
    {
        var step1 = CombatDirectorMath.ComputeSurfaceWaypointStep(
            0, 0, 0,
            100, 0, 0,
            speedMps: 10.0,
            dtSeconds: 0.5);
        Assert.False(step1.Arrived);
        Assert.Equal(5.0, step1.X, precision: 3);

        var arrived = CombatDirectorMath.ComputeSurfaceWaypointStep(
            99.2, 0, 0,
            100, 0, 0,
            speedMps: 10.0,
            dtSeconds: 0.5);
        Assert.True(arrived.Arrived);
        Assert.Equal(100.0, arrived.X, precision: 3);
    }
}
