using SE2CombatDirector.Contracts.Calculations;
using SE2CombatDirector.Contracts.Profiles;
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

    [Fact]
    public void EvaluatePlanetaryNightState_RequiresPlanetCivilTwilightAndDebounceHysteresis()
    {
        // Space (no nearby planet) is never planetary night, even with a negative dot product.
        var inSpace = CombatDirectorMath.EvaluatePlanetaryNightState(
            hasPlanet: false,
            solarElevationDot: -0.75,
            currentlyNighttime: true,
            consecutiveOppositeTicks: 0);
        Assert.False(inSpace.IsNighttime);
        Assert.Equal(0, inSpace.ConsecutiveOppositeTicks);

        // Shallow twilight (-0.05) does not trigger nightfall (enter threshold is -0.10).
        var twilight = CombatDirectorMath.EvaluatePlanetaryNightState(
            hasPlanet: true,
            solarElevationDot: -0.05,
            currentlyNighttime: false,
            consecutiveOppositeTicks: 0);
        Assert.False(twilight.IsNighttime);
        Assert.Equal(0, twilight.ConsecutiveOppositeTicks);

        // Single tick below -0.10 increments debounce counter without flipping yet.
        var nightTick1 = CombatDirectorMath.EvaluatePlanetaryNightState(
            hasPlanet: true,
            solarElevationDot: -0.14,
            currentlyNighttime: false,
            consecutiveOppositeTicks: 0);
        Assert.False(nightTick1.IsNighttime);
        Assert.Equal(1, nightTick1.ConsecutiveOppositeTicks);

        // Second consecutive tick below -0.10 flips into nighttime.
        var nightTick2 = CombatDirectorMath.EvaluatePlanetaryNightState(
            hasPlanet: true,
            solarElevationDot: -0.15,
            currentlyNighttime: nightTick1.IsNighttime,
            consecutiveOppositeTicks: nightTick1.ConsecutiveOppositeTicks);
        Assert.True(nightTick2.IsNighttime);
        Assert.Equal(0, nightTick2.ConsecutiveOppositeTicks);

        // Deadband (-0.06) while already night stays night without oscillating.
        var stillNight = CombatDirectorMath.EvaluatePlanetaryNightState(
            hasPlanet: true,
            solarElevationDot: -0.06,
            currentlyNighttime: true,
            consecutiveOppositeTicks: 0);
        Assert.True(stillNight.IsNighttime);
        Assert.Equal(0, stillNight.ConsecutiveOppositeTicks);

        // Two consecutive ticks above exit threshold (-0.02) return to daylight.
        var dawnTick1 = CombatDirectorMath.EvaluatePlanetaryNightState(
            hasPlanet: true,
            solarElevationDot: 0.01,
            currentlyNighttime: true,
            consecutiveOppositeTicks: 0);
        Assert.True(dawnTick1.IsNighttime);
        Assert.Equal(1, dawnTick1.ConsecutiveOppositeTicks);

        var dawnTick2 = CombatDirectorMath.EvaluatePlanetaryNightState(
            hasPlanet: true,
            solarElevationDot: 0.02,
            currentlyNighttime: dawnTick1.IsNighttime,
            consecutiveOppositeTicks: dawnTick1.ConsecutiveOppositeTicks);
        Assert.False(dawnTick2.IsNighttime);
        Assert.Equal(0, dawnTick2.ConsecutiveOppositeTicks);
    }

    [Fact]
    public void ComputeMeltdownWarningIntervalSeconds_EscalatesAsDeadlineApproaches()
    {
        var early = CombatDirectorMath.ComputeMeltdownWarningIntervalSeconds(180.0);
        var finalMinute = CombatDirectorMath.ComputeMeltdownWarningIntervalSeconds(45.0);
        var finalSeconds = CombatDirectorMath.ComputeMeltdownWarningIntervalSeconds(12.0);

        Assert.True(early > finalMinute);
        Assert.True(finalMinute > finalSeconds);
        Assert.True(finalSeconds >= 3.0);
    }

    [Fact]
    public void BuildMeltdownDetonationPlan_HardcoreVsSafe_ProducesExpectedCountsTimingAndFootprint()
    {
        var hardcorePlan = CombatDirectorMath.BuildMeltdownDetonationPlan(hardcoreDestructive: true, random: new Random(17));
        Assert.Equal(8, hardcorePlan.Count);
        Assert.Equal(0.0, hardcorePlan[0].DelaySeconds);
        Assert.True(hardcorePlan[^1].DelaySeconds >= 5.0);
        Assert.All(hardcorePlan, blast =>
        {
            Assert.True(blast.DamageScalar > 0.0f);
            Assert.True(blast.RadiusScalar >= 1.0f);
        });

        // Ring blasts span 18–31 m from core so combined blast radii (~18–26 m) cover ~38–52 m around core.
        var ringDistances = hardcorePlan
            .Skip(1)
            .Take(6)
            .Select(b => Math.Sqrt((b.OffsetX * b.OffsetX) + (b.OffsetZ * b.OffsetZ)))
            .ToArray();
        Assert.All(ringDistances, d => Assert.InRange(d, 17.9, 31.1));

        var safePlan = CombatDirectorMath.BuildMeltdownDetonationPlan(hardcoreDestructive: false, random: new Random(17));
        Assert.Equal(6, safePlan.Count);
        Assert.Equal(0.0, safePlan[0].DelaySeconds);
        Assert.All(safePlan, burst => Assert.Equal(0.0f, burst.DamageScalar));
    }

    [Fact]
    public void BuildMeltdownDetonationPlan_RespectsRadiusPlacementDepthAndTwoPulseAudioCap()
    {
        var smallGround = CombatDirectorMath.BuildMeltdownDetonationPlan(
            hardcoreDestructive: true,
            random: new Random(42),
            blastRadiusMeters: 20.0,
            placement: MeltdownDetonationPlacement.GroundLevel,
            subsurfaceDepthMeters: 8.0);
        Assert.Equal(8, smallGround.Count);
        Assert.All(smallGround, b => Assert.Equal(0.0, b.HeightOffsetMeters));
        Assert.Equal(2, smallGround.Count(b => b.PlayHeavyWarheadAudio));
        Assert.True(smallGround[0].PlayHeavyWarheadAudio);
        Assert.True(smallGround[^1].PlayHeavyWarheadAudio);

        var megaSubsurface = CombatDirectorMath.BuildMeltdownDetonationPlan(
            hardcoreDestructive: true,
            random: new Random(42),
            blastRadiusMeters: 80.0,
            placement: MeltdownDetonationPlacement.BelowGround,
            subsurfaceDepthMeters: 10.0);
        Assert.Equal(8, megaSubsurface.Count);
        Assert.Equal(2, megaSubsurface.Count(b => b.PlayHeavyWarheadAudio));
        Assert.True(megaSubsurface[0].HeightOffsetMeters < 0.0);
        Assert.True(megaSubsurface[^1].HeightOffsetMeters < 0.0);
        // Alternating ring charges include surface shear blasts (+0.5 m) alongside buried charges (< 0.0).
        Assert.Contains(megaSubsurface.Skip(1).Take(6), b => b.HeightOffsetMeters < 0.0);
        Assert.Contains(megaSubsurface.Skip(1).Take(6), b => b.HeightOffsetMeters > 0.0);

        // Larger blast radius scales ring footprint and blast radius scalar cleanly beyond small radius.
        var smallMaxRing = smallGround.Skip(1).Take(6).Max(b => Math.Sqrt((b.OffsetX * b.OffsetX) + (b.OffsetZ * b.OffsetZ)));
        var megaMaxRing = megaSubsurface.Skip(1).Take(6).Max(b => Math.Sqrt((b.OffsetX * b.OffsetX) + (b.OffsetZ * b.OffsetZ)));
        Assert.True(megaMaxRing > smallMaxRing * 2.5);
        Assert.True(megaSubsurface[^1].RadiusScalar > smallGround[^1].RadiusScalar);

        // Safe mode also enforces the 2-pulse FMOD heavy audio cap.
        var safeSub = CombatDirectorMath.BuildMeltdownDetonationPlan(
            hardcoreDestructive: false,
            random: new Random(42),
            blastRadiusMeters: 60.0,
            placement: MeltdownDetonationPlacement.BelowGround,
            subsurfaceDepthMeters: 5.0);
        Assert.Equal(2, safeSub.Count(b => b.PlayHeavyWarheadAudio));
    }

    [Fact]
    public void BuildMeltdownFirewallAndMushroomCloudPlans_ProduceWideFirewall40x40SkirtVerticalStemAndOverhangingCap()
    {
        var firewallDefault = CombatDirectorMath.BuildMeltdownFirewallPlan(blastRadiusMeters: 45.0);
        Assert.Equal(6, firewallDefault.Count);
        Assert.Equal(0.0, firewallDefault[0].DelaySeconds);
        // Outer firewall sweeps out to 3.2x blastRadius (>= 144 m radius / ~288 m diameter at 45 m default).
        Assert.True(firewallDefault[^1].RadiusMeters >= 140.0);
        for (var i = 1; i < firewallDefault.Count; i++)
        {
            Assert.True(firewallDefault[i].DelaySeconds > firewallDefault[i - 1].DelaySeconds);
            Assert.True(firewallDefault[i].RadiusMeters > firewallDefault[i - 1].RadiusMeters);
        }

        Assert.Contains(firewallDefault, w => w.SpawnSustainedFireWall);

        var mushroom = CombatDirectorMath.BuildMeltdownMushroomCloudPlan(blastRadiusMeters: 45.0);
        var skirtRing = mushroom.First(n => n.Stage == CombatDirectorMath.MeltdownMushroomStage.BaseSkirt && n.EmitterCount > 1);
        // Base skirt diameter must be >= 44 m (>= 40x40 m localized dust vortex).
        Assert.True(skirtRing.RingRadiusMeters * 2.0 >= 44.0);

        var stemTiers = mushroom.Where(n => n.Stage == CombatDirectorMath.MeltdownMushroomStage.RisingStem).ToArray();
        Assert.Equal(7, stemTiers.Length);
        for (var i = 1; i < stemTiers.Length; i++)
        {
            Assert.True(stemTiers[i].DelaySeconds > stemTiers[i - 1].DelaySeconds);
            Assert.True(stemTiers[i].AltitudeMeters > stemTiers[i - 1].AltitudeMeters);
        }

        var mainCap = mushroom.Single(n => n.Stage == CombatDirectorMath.MeltdownMushroomStage.CapMainTorus);
        var apex = mushroom.Single(n => n.Stage == CombatDirectorMath.MeltdownMushroomStage.CapApexCrown);
        // Mushroom cap overhangs wider than both the stem and the base skirt, and towers > 180 m high.
        Assert.True(mainCap.RingRadiusMeters > skirtRing.RingRadiusMeters * 1.5);
        Assert.True(mainCap.RingRadiusMeters > stemTiers.Max(s => s.RingRadiusMeters) * 3.0);
        Assert.True(apex.AltitudeMeters > mainCap.AltitudeMeters);
        Assert.True(apex.AltitudeMeters >= 180.0);
    }

    [Fact]
    public void ComputeZeroGravityInsertionOffset_MapsPlanetaryPatternsIntoBounded3DCombatShell()
    {
        var rng = new Random(123);
        var squadSize = 5;
        var baseOffsets = new[]
        {
            new HorizontalOffsetMeters(0.0, 0.0),       // Bullseye center fallback
            new HorizontalOffsetMeters(12.0, -8.0),     // Close drop
            new HorizontalOffsetMeters(95.0, 40.0),     // Far perimeter
            new HorizontalOffsetMeters(-130.0, 20.0),   // Far hilltop
            new HorizontalOffsetMeters(35.0, -35.0)     // Mid scatter
        };

        var elevations = new List<double>(squadSize);
        for (var i = 0; i < squadSize; i++)
        {
            var off3D = CombatDirectorMath.ComputeZeroGravityInsertionOffset(baseOffsets[i], i, squadSize, rng);
            var planarRadius = Math.Sqrt((off3D.ForwardMeters * off3D.ForwardMeters) + (off3D.RightMeters * off3D.RightMeters));

            Assert.InRange(planarRadius, 18.0, 56.0);
            Assert.InRange(off3D.UpMeters, -10.0, 22.0);
            elevations.Add(off3D.UpMeters);
        }

        // Squad spreads vertically across below-level and above-level 3D space rather than collapsing onto a flat plane.
        Assert.True(elevations.Max() - elevations.Min() >= 10.0);
    }

    [Fact]
    public void ComputeZeroGravityOrbitOffset_AdvancesAzimuthInRequestedDirectionAndClampsStandoffAndElevation()
    {
        // Starting directly ahead (+20 m forward, 0 m right => azimuth 0 rad)
        var cwStep = CombatDirectorMath.ComputeZeroGravityOrbitOffset(
            currentForwardMeters: 20.0,
            currentRightMeters: 0.0,
            orbitDirection: 1.0,
            angularStepRadians: Math.PI / 3.0,
            preferredStandoffMeters: 24.0,
            minStandoffMeters: 15.0,
            maxStandoffMeters: 32.0,
            elevationOffsetMeters: 6.5);

        var cwRadius = Math.Sqrt((cwStep.ForwardMeters * cwStep.ForwardMeters) + (cwStep.RightMeters * cwStep.RightMeters));
        Assert.Equal(24.0, cwRadius, precision: 4);
        Assert.True(cwStep.RightMeters > 15.0);
        Assert.Equal(6.5, cwStep.UpMeters, precision: 4);

        // Opposite orbit direction advances to the opposite (-Right) flank.
        var ccwStep = CombatDirectorMath.ComputeZeroGravityOrbitOffset(
            currentForwardMeters: 20.0,
            currentRightMeters: 0.0,
            orbitDirection: -1.0,
            angularStepRadians: Math.PI / 3.0,
            preferredStandoffMeters: 24.0,
            minStandoffMeters: 15.0,
            maxStandoffMeters: 32.0,
            elevationOffsetMeters: -5.0);

        Assert.Equal(cwStep.ForwardMeters, ccwStep.ForwardMeters, precision: 4);
        Assert.Equal(-cwStep.RightMeters, ccwStep.RightMeters, precision: 4);
        Assert.Equal(-5.0, ccwStep.UpMeters, precision: 4);

        // Out-of-bounds standoff & elevation inputs clamp safely into sniper / trooper envelopes.
        var clampedSniper = CombatDirectorMath.ComputeZeroGravityOrbitOffset(
            currentForwardMeters: double.NaN,
            currentRightMeters: 0.0,
            orbitDirection: 1.0,
            angularStepRadians: 9.0,
            preferredStandoffMeters: 250.0,
            minStandoffMeters: 72.0,
            maxStandoffMeters: 98.0,
            elevationOffsetMeters: 99.0);

        var sniperRadius = Math.Sqrt((clampedSniper.ForwardMeters * clampedSniper.ForwardMeters) + (clampedSniper.RightMeters * clampedSniper.RightMeters));
        Assert.Equal(98.0, sniperRadius, precision: 4);
        Assert.Equal(22.0, clampedSniper.UpMeters, precision: 4);
    }
}
