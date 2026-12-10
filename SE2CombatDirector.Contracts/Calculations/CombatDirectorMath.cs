using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.Contracts.Calculations;

/// <summary>
/// 2D horizontal offset in meters relative to a target anchor (player or base grid).
/// </summary>
public readonly record struct HorizontalOffsetMeters(double X, double Z);

/// <summary>
/// 3D tactical maneuver or orbital insertion offset in meters relative to a target's tangent frame (<c>Forward</c>, <c>Right</c>, <c>Up</c>).
/// </summary>
public readonly record struct ZeroGravityManeuverOffset3D(double ForwardMeters, double RightMeters, double UpMeters);

/// <summary>
/// Pure deterministic/seeded encounter math shared between the desktop UI preview and the in-game directors:
/// grid-size scaling (§3.1), wave squad escalation, wave formation geometry, and D6 paratrooper drop zones.
/// </summary>
public static class CombatDirectorMath
{
    /// <summary>
    /// Computes the encounter squad multiplier from the nearest base grid's <c>CubeBlockCount</c> (§3.1).
    /// </summary>
    public static double GetGridSizeSpawnMultiplier(int cubeBlockCount) => cubeBlockCount switch
    {
        < 100 => 1.0,
        <= 500 => 1.35,
        <= 2000 => 1.75,
        _ => 2.25
    };

    /// <summary>
    /// Computes wave squad count after optional escalation and grid-size scaling, bounded by <paramref name="maxActivePluginNpcs"/>.
    /// </summary>
    public static int ComputeWaveSquadCount(
        double baseSquadSize,
        int waveNumber,
        bool escalateOverTime,
        double escalationPercentPerWave,
        int nearestGridBlockCount,
        bool useGridSizeScaling,
        int maxActivePluginNpcs)
    {
        var cap = Math.Clamp(maxActivePluginNpcs, BridgeProtocolConstants.MinActiveNpcCap, BridgeProtocolConstants.MaxActiveNpcCap);
        var count = Math.Max(1.0, baseSquadSize);

        if (escalateOverTime && waveNumber > 1)
        {
            var step = Math.Max(0.0, escalationPercentPerWave) / 100.0;
            count *= 1.0 + ((waveNumber - 1) * step);
        }

        if (useGridSizeScaling)
        {
            count *= GetGridSizeSpawnMultiplier(nearestGridBlockCount);
        }

        return Math.Clamp((int)Math.Round(count, MidpointRounding.AwayFromZero), 1, cap);
    }

    /// <summary>
    /// Computes horizontal spawn offsets around a target for <see cref="WaveFormationMode"/>.
    /// </summary>
    public static IReadOnlyList<HorizontalOffsetMeters> ComputeWaveSpawnOffsets(
        WaveFormationMode formation,
        int count,
        double minRadiusMeters,
        double maxRadiusMeters,
        double approachBearingRadians,
        Random? random = null)
    {
        if (count <= 0)
        {
            return [];
        }

        var rng = random ?? Random.Shared;
        var minR = Math.Max(10.0, Math.Min(minRadiusMeters, maxRadiusMeters));
        var maxR = Math.Max(minR, maxRadiusMeters);

        var resolvedFormation = formation == WaveFormationMode.Random
            ? (WaveFormationMode)rng.Next(3)
            : formation;

        var points = new List<HorizontalOffsetMeters>(count);
        for (var i = 0; i < count; i++)
        {
            var radius = minR + (rng.NextDouble() * (maxR - minR));
            double angle;

            switch (resolvedFormation)
            {
                case WaveFormationMode.Pincer:
                {
                    var flankBase = (i % 2 == 0)
                        ? approachBearingRadians - (Math.PI * 0.45)
                        : approachBearingRadians + (Math.PI * 0.45);
                    angle = flankBase + ((rng.NextDouble() - 0.5) * 0.5);
                    break;
                }
                case WaveFormationMode.Surround360:
                {
                    var slice = (2.0 * Math.PI) / count;
                    angle = approachBearingRadians + (i * slice) + ((rng.NextDouble() - 0.5) * slice * 0.4);
                    break;
                }
                default:
                {
                    angle = approachBearingRadians + ((rng.NextDouble() - 0.5) * (Math.PI / 3.0));
                    break;
                }
            }

            points.Add(new HorizontalOffsetMeters(
                Math.Cos(angle) * radius,
                Math.Sin(angle) * radius));
        }

        return points;
    }

    /// <summary>
    /// Computes paratrooper drop offsets matching Decision D6 and Phase 6 dispersion patterns:
    /// Bullseye Center (0-18 m), Perimeter Circle (45-110 m), High-Ground Hilltop (50-140 m),
    /// Tight Cluster (2.5-7.5 m around a 25-45 m squad center), and Scatter Random (12-110 m).
    /// </summary>
    public static IReadOnlyList<HorizontalOffsetMeters> ComputeParatrooperDropOffsets(
        ParatrooperDropPattern pattern,
        int count,
        Random? random = null)
    {
        if (count <= 0)
        {
            return [];
        }

        var rng = random ?? Random.Shared;
        var resolvedPattern = pattern == ParatrooperDropPattern.Randomize
            ? (ParatrooperDropPattern)(1 + rng.Next(5))
            : pattern;

        var points = new List<HorizontalOffsetMeters>(count);
        var clusterBearing = rng.NextDouble() * (2.0 * Math.PI);

        if (resolvedPattern == ParatrooperDropPattern.TightCluster)
        {
            var centerRadius = 25.0 + (rng.NextDouble() * 20.0);
            var centerX = Math.Cos(clusterBearing) * centerRadius;
            var centerZ = Math.Sin(clusterBearing) * centerRadius;

            for (var i = 0; i < count; i++)
            {
                var localRadius = 2.5 + (rng.NextDouble() * 5.0);
                var localAngle = ((2.0 * Math.PI * i) / count) + ((rng.NextDouble() - 0.5) * 0.5);
                points.Add(new HorizontalOffsetMeters(
                    centerX + (Math.Cos(localAngle) * localRadius),
                    centerZ + (Math.Sin(localAngle) * localRadius)));
            }

            return points;
        }

        if (resolvedPattern == ParatrooperDropPattern.ScatterRandom)
        {
            for (var i = 0; i < count; i++)
            {
                var angle = rng.NextDouble() * (2.0 * Math.PI);
                var radius = 12.0 + (rng.NextDouble() * 98.0);
                points.Add(new HorizontalOffsetMeters(
                    Math.Cos(angle) * radius,
                    Math.Sin(angle) * radius));
            }

            return points;
        }

        var (minR, maxR) = resolvedPattern switch
        {
            ParatrooperDropPattern.BullseyeCenter => (0.0, 18.0),
            ParatrooperDropPattern.PerimeterCircle => (45.0, 110.0),
            _ => (50.0, 140.0)
        };

        for (var i = 0; i < count; i++)
        {
            var radius = minR + (rng.NextDouble() * (maxR - minR));
            var angle = resolvedPattern == ParatrooperDropPattern.HighGroundHilltop
                ? clusterBearing + ((rng.NextDouble() - 0.5) * 0.8)
                : ((2.0 * Math.PI * i) / count) + ((rng.NextDouble() - 0.5) * 0.35);

            points.Add(new HorizontalOffsetMeters(
                Math.Cos(angle) * radius,
                Math.Sin(angle) * radius));
        }

        return points;
    }

    /// <summary>
    /// Computes the multiplicative weight scale to apply to Boatman candidates so that
    /// weighted sampling achieves the requested <paramref name="boatmanRatioPercent"/> relative to
    /// <paramref name="totalRenegadeWeight"/> and <paramref name="totalBoatmanWeight"/>.
    /// Returns <see cref="double.PositiveInfinity"/> when <paramref name="boatmanRatioPercent"/> >= 99.9.
    /// </summary>
    public static double ComputeBoatmanWeightScaleFactor(
        double boatmanRatioPercent,
        double totalRenegadeWeight,
        double totalBoatmanWeight)
    {
        var ratio = Math.Clamp(boatmanRatioPercent / 100.0, 0.0, 1.0);
        if (ratio <= 0.0005 || totalBoatmanWeight <= 1e-9)
        {
            return 0.0;
        }

        if (ratio >= 0.9995 || totalRenegadeWeight <= 1e-9)
        {
            return double.PositiveInfinity;
        }

        return (ratio * totalRenegadeWeight) / ((1.0 - ratio) * totalBoatmanWeight);
    }

    /// <summary>
    /// Computes the Phase 7 Base Siege Escalation multiplier (<c>1.0</c> to <c>3.0</c>) from
    /// player base block footprint, active power producers/batteries, and powered automated turrets (D7-4).
    /// </summary>
    public static double ComputeBaseSiegeEscalationMultiplier(
        int blockCount,
        int activePowerBlocks,
        int activeTurrets,
        bool scaleByFootprint = true,
        bool scaleByPower = true,
        bool scaleByTurrets = true)
    {
        var mult = 1.0;

        if (scaleByFootprint)
        {
            mult += blockCount switch
            {
                < 80 => 0.0,
                <= 300 => 0.25,
                <= 1000 => 0.55,
                <= 2500 => 0.85,
                _ => 1.1
            };
        }

        if (scaleByPower && activePowerBlocks > 0)
        {
            mult += Math.Min(0.45, activePowerBlocks * 0.045);
        }

        if (scaleByTurrets && activeTurrets > 0)
        {
            mult += Math.Min(0.60, activeTurrets * 0.12);
        }

        return Math.Clamp(Math.Round(mult, 2), 1.0, 3.0);
    }

    /// <summary>
    /// Evaluates whether a Night-Ops infiltration guard's flashlight cone sees the player,
    /// or whether the player's own suit/vehicle lights betray their position at long range (D7-11).
    /// </summary>
    public static bool IsPointInsideFlashlightCone(
        double guardPosX,
        double guardPosY,
        double guardPosZ,
        double guardForwardX,
        double guardForwardY,
        double guardForwardZ,
        double playerPosX,
        double playerPosY,
        double playerPosZ,
        double coneRangeMeters,
        double coneDegrees,
        bool playerLightsOn,
        double lightsOnDetectionMeters)
    {
        var dx = playerPosX - guardPosX;
        var dy = playerPosY - guardPosY;
        var dz = playerPosZ - guardPosZ;
        var distSq = (dx * dx) + (dy * dy) + (dz * dz);
        if (distSq <= 1e-6)
        {
            return true;
        }

        var dist = Math.Sqrt(distSq);
        if (playerLightsOn && dist <= Math.Max(1.0, lightsOnDetectionMeters))
        {
            return true;
        }

        if (dist > Math.Max(1.0, coneRangeMeters))
        {
            return false;
        }

        var fwdLenSq = (guardForwardX * guardForwardX) + (guardForwardY * guardForwardY) + (guardForwardZ * guardForwardZ);
        if (fwdLenSq <= 1e-8)
        {
            return false;
        }

        var invFwdLen = 1.0 / Math.Sqrt(fwdLenSq);
        var invDist = 1.0 / dist;
        var dot = ((dx * invDist) * (guardForwardX * invFwdLen)) +
                  ((dy * invDist) * (guardForwardY * invFwdLen)) +
                  ((dz * invDist) * (guardForwardZ * invFwdLen));

        var halfAngleRad = Math.Clamp(coneDegrees, 5.0, 170.0) * 0.5 * (Math.PI / 180.0);
        return dot >= Math.Cos(halfAngleRad);
    }

    /// <summary>
    /// Advances a 3D surface convoy position toward <paramref name="targetX"/>/<paramref name="targetY"/>/<paramref name="targetZ"/>
    /// by <paramref name="speedMps"/> * <paramref name="dtSeconds"/> without overshooting.
    /// </summary>
    public static (double X, double Y, double Z, bool Arrived) ComputeSurfaceWaypointStep(
        double currentX,
        double currentY,
        double currentZ,
        double targetX,
        double targetY,
        double targetZ,
        double speedMps,
        double dtSeconds)
    {
        var dx = targetX - currentX;
        var dy = targetY - currentY;
        var dz = targetZ - currentZ;
        var dist = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        var step = Math.Max(0.0, speedMps) * Math.Max(0.0, dtSeconds);

        if (dist <= Math.Max(1.5, step))
        {
            return (targetX, targetY, targetZ, true);
        }

        var ratio = step / dist;
        return (
            currentX + (dx * ratio),
            currentY + (dy * ratio),
            currentZ + (dz * ratio),
            false);
    }

    /// <summary>
    /// Evaluates planetary night-time state with civil-twilight hysteresis and consecutive-tick debounce
    /// so brief horizon/startup jitter or open-space flight (<paramref name="hasPlanet"/> == <see langword="false"/>)
    /// never triggers false nightfall transitions.
    /// </summary>
    public static (bool IsNighttime, int ConsecutiveOppositeTicks) EvaluatePlanetaryNightState(
        bool hasPlanet,
        double solarElevationDot,
        bool currentlyNighttime,
        int consecutiveOppositeTicks,
        double enterNightThreshold = -0.10,
        double exitNightThreshold = -0.02,
        int requiredConsecutiveTicks = 2)
    {
        if (!hasPlanet || double.IsNaN(solarElevationDot) || double.IsInfinity(solarElevationDot))
        {
            return (false, 0);
        }

        var required = Math.Max(1, requiredConsecutiveTicks);
        var enterThreshold = Math.Min(enterNightThreshold, exitNightThreshold);
        var exitThreshold = Math.Max(enterNightThreshold, exitNightThreshold);

        if (!currentlyNighttime)
        {
            if (solarElevationDot < enterThreshold)
            {
                var nextTicks = Math.Max(0, consecutiveOppositeTicks) + 1;
                return nextTicks >= required
                    ? (true, 0)
                    : (false, nextTicks);
            }

            return (false, 0);
        }

        if (solarElevationDot > exitThreshold)
        {
            var nextTicks = Math.Max(0, consecutiveOppositeTicks) + 1;
            return nextTicks >= required
                ? (false, 0)
                : (true, nextTicks);
        }

        return (true, 0);
    }

    /// <summary>
    /// Describes a single staggered blast in an Emergency Evacuation / Meltdown detonation chain.
    /// <see cref="HeightOffsetMeters"/> positions the physics detonation center relative to terrain (negative = subsurface);
    /// visual fireballs always anchor at surface level so underground charges never hide their plume.
    /// <see cref="PlayHeavyWarheadAudio"/> gates heavy FMOD <c>ExplosionWarhead250</c> triggers to at most 2 spaced climax pulses
    /// to avoid triggering SE2's FMOD SFX-bus ducking/saturation bug.
    /// </summary>
    public readonly record struct MeltdownBlastSpec(
        double DelaySeconds,
        double OffsetX,
        double OffsetZ,
        double HeightOffsetMeters,
        float RadiusScalar,
        float DamageScalar,
        bool UseWarhead250,
        bool PlayHeavyWarheadAudio = false);

    public enum MeltdownMushroomStage
    {
        BaseSkirt = 0,
        RisingStem = 1,
        CapUnderCurl = 2,
        CapMainTorus = 3,
        CapApexCrown = 4
    }

    public readonly record struct MeltdownFirewallWaveSpec(
        double DelaySeconds,
        double RadiusMeters,
        int EmitterCount,
        float BlastScale,
        float FireScale,
        bool SpawnSustainedFireWall);

    public readonly record struct MeltdownMushroomNodeSpec(
        double DelaySeconds,
        double AltitudeMeters,
        double RingRadiusMeters,
        int EmitterCount,
        float SmokeScale,
        float FireScale,
        MeltdownMushroomStage Stage);

    /// <summary>
    /// Computes the escalating interval (in seconds) between non-destructive countdown warning tremors
    /// around the <c>MELTDOWN CORE</c> site as <paramref name="remainingSeconds"/> approaches zero.
    /// </summary>
    public static double ComputeMeltdownWarningIntervalSeconds(double remainingSeconds) => remainingSeconds switch
    {
        <= 15.0 => 4.5,
        <= 60.0 => 11.0,
        _ => 22.0
    };

    /// <summary>
    /// Builds a staggered multi-blast meltdown detonation plan scaled to <paramref name="blastRadiusMeters"/>
    /// and <paramref name="placement"/> / <paramref name="subsurfaceDepthMeters"/>.
    /// Hardcore mode produces 8 heavy staggered blasts (with a coupled surface structural shear charge when buried)
    /// and caps heavy Warhead250 audio to 2 spaced climax pulses (`0.0 s` and `5.6 s`);
    /// non-hardcore mode produces 6 dramatic non-destructive shockwave VFX/SFX bursts over ~4.0 s.
    /// </summary>
    public static IReadOnlyList<MeltdownBlastSpec> BuildMeltdownDetonationPlan(
        bool hardcoreDestructive,
        Random? random = null,
        double blastRadiusMeters = 45.0,
        MeltdownDetonationPlacement placement = MeltdownDetonationPlacement.BelowGround,
        double subsurfaceDepthMeters = 4.0)
    {
        var rng = random ?? Random.Shared;
        var radius = Math.Clamp(double.IsFinite(blastRadiusMeters) ? blastRadiusMeters : 45.0, 15.0, 80.0);
        var scale = (float)(radius / 45.0);
        var clampedDepth = Math.Clamp(double.IsFinite(subsurfaceDepthMeters) ? subsurfaceDepthMeters : 4.0, 1.0, 15.0);
        // Keep burial depth <= 65% of blast radius so subsurface charges still rupture surface terrain/foundations cleanly.
        var physicsVerticalOffset = placement == MeltdownDetonationPlacement.BelowGround
            ? -Math.Min(clampedDepth, radius * 0.65)
            : 0.0;
        var baseAngle = rng.NextDouble() * Math.PI * 2.0;

        if (hardcoreDestructive)
        {
            // Warhead250 base radius = 18 m, Reactor750 base radius = 13 m.
            var coreRadiusScalar = Math.Clamp(1.35f * scale, 0.70f, 2.50f);
            var ringWarheadScalar = Math.Clamp(1.15f * scale, 0.55f, 2.15f);
            var ringReactorScalar = Math.Clamp(1.40f * scale, 0.65f, 2.40f);
            var finalCoreScalar = Math.Clamp(1.45f * scale, 0.75f, 2.65f);

            var blasts = new List<MeltdownBlastSpec>(8)
            {
                // Initial core containment breach (climax audio pulse #1 at T+0.0 s)
                new(0.0, 0.0, 0.0, physicsVerticalOffset, coreRadiusScalar, 1.35f, UseWarhead250: true, PlayHeavyWarheadAudio: true)
            };

            // 6 staggered perimeter blasts (60 deg ring at 38–68% of target blastRadiusMeters).
            var ringMin = radius * 0.38;
            var ringSpan = radius * 0.30;
            for (var i = 0; i < 6; i++)
            {
                var angle = baseAngle + (i * (Math.PI * 2.0 / 6.0)) + ((rng.NextDouble() - 0.5) * 0.25);
                var dist = ringMin + (rng.NextDouble() * ringSpan);
                var useWarhead = i % 2 == 0;
                // Couple alternating surface shear height (+0.5 m) on half the ring when BelowGround so surface structures above deep craters are still torn apart.
                var heightOffset = placement == MeltdownDetonationPlacement.BelowGround && i % 2 == 1
                    ? 0.5
                    : physicsVerticalOffset;
                blasts.Add(new MeltdownBlastSpec(
                    DelaySeconds: (i + 1) * 0.8,
                    OffsetX: Math.Cos(angle) * dist,
                    OffsetZ: Math.Sin(angle) * dist,
                    HeightOffsetMeters: heightOffset,
                    RadiusScalar: useWarhead ? ringWarheadScalar : ringReactorScalar,
                    DamageScalar: useWarhead ? 1.15f : 1.25f,
                    UseWarhead250: useWarhead,
                    PlayHeavyWarheadAudio: false));
            }

            // Final catastrophic core collapse (climax audio pulse #2 at T+5.6 s — >= 5 s after pulse #1 for FMOD safety).
            blasts.Add(new MeltdownBlastSpec(5.6, 0.0, 0.0, physicsVerticalOffset, finalCoreScalar, 1.50f, UseWarhead250: true, PlayHeavyWarheadAudio: true));
            return blasts;
        }

        // Safe / Hardcore OFF: 6 dramatic non-destructive shockwave bursts around the meltdown core (2 spaced audio pulses).
        var safeCoreScalar = Math.Clamp(1.20f * scale, 0.65f, 2.20f);
        var safeRingScalar = Math.Clamp(1.05f * scale, 0.55f, 1.95f);
        var safeFinalScalar = Math.Clamp(1.35f * scale, 0.70f, 2.40f);
        var shockwaves = new List<MeltdownBlastSpec>(6)
        {
            new(0.0, 0.0, 0.0, 0.5, safeCoreScalar, 0.0f, UseWarhead250: true, PlayHeavyWarheadAudio: true)
        };

        var safeRingMin = radius * 0.35;
        var safeRingSpan = radius * 0.30;
        for (var i = 0; i < 4; i++)
        {
            var angle = baseAngle + (i * (Math.PI * 2.0 / 4.0)) + ((rng.NextDouble() - 0.5) * 0.30);
            var dist = safeRingMin + (rng.NextDouble() * safeRingSpan);
            shockwaves.Add(new MeltdownBlastSpec(
                DelaySeconds: (i + 1) * 0.8,
                OffsetX: Math.Cos(angle) * dist,
                OffsetZ: Math.Sin(angle) * dist,
                HeightOffsetMeters: 0.5,
                RadiusScalar: safeRingScalar,
                DamageScalar: 0.0f,
                UseWarhead250: true,
                PlayHeavyWarheadAudio: false));
        }

        shockwaves.Add(new MeltdownBlastSpec(4.0, 0.0, 0.0, 0.5, safeFinalScalar, 0.0f, UseWarhead250: true, PlayHeavyWarheadAudio: true));
        return shockwaves;
    }

    /// <summary>
    /// Builds a 6-wave expanding 360-degree Thermal Firewall plan radiating outward from <c>0.35x</c>
    /// to <c>3.20x</c> of <paramref name="blastRadiusMeters"/> (e.g. ~144 m radius / ~288 m diameter at 45 m default,
    /// up to ~256 m radius / ~512 m diameter at 80 m) with sustained perimeter walls of fire.
    /// </summary>
    public static IReadOnlyList<MeltdownFirewallWaveSpec> BuildMeltdownFirewallPlan(double blastRadiusMeters = 45.0)
    {
        var radius = Math.Clamp(double.IsFinite(blastRadiusMeters) ? blastRadiusMeters : 45.0, 15.0, 80.0);
        var scaleRatio = (float)(radius / 45.0);

        return
        [
            new(0.00, Math.Max(10.0, radius * 0.35), 12, Math.Clamp(3.6f * scaleRatio, 2.2f, 6.8f), Math.Clamp(3.8f * scaleRatio, 2.4f, 6.8f), SpawnSustainedFireWall: true),
            new(0.45, Math.Max(18.0, radius * 0.75), 14, Math.Clamp(4.0f * scaleRatio, 2.5f, 7.4f), Math.Clamp(4.2f * scaleRatio, 2.6f, 7.5f), SpawnSustainedFireWall: true),
            new(0.95, Math.Max(28.0, radius * 1.25), 16, Math.Clamp(4.5f * scaleRatio, 2.8f, 8.2f), Math.Clamp(4.8f * scaleRatio, 3.0f, 8.5f), SpawnSustainedFireWall: true),
            new(1.55, Math.Max(42.0, radius * 1.80), 18, Math.Clamp(5.0f * scaleRatio, 3.0f, 9.0f), Math.Clamp(5.2f * scaleRatio, 3.2f, 9.2f), SpawnSustainedFireWall: true),
            new(2.20, Math.Max(60.0, radius * 2.45), 20, Math.Clamp(5.4f * scaleRatio, 3.2f, 9.8f), Math.Clamp(4.8f * scaleRatio, 3.0f, 8.8f), SpawnSustainedFireWall: true),
            new(2.90, Math.Max(80.0, radius * 3.20), 22, Math.Clamp(5.8f * scaleRatio, 3.4f, 10.5f), Math.Clamp(4.2f * scaleRatio, 2.6f, 7.8f), SpawnSustainedFireWall: false)
        ];
    }

    /// <summary>
    /// Builds a 3D Nuclear / Reactor Meltdown Mushroom Cloud plan rising straight upward along planetary local-up:
    /// 1. Localized ~44x44 m+ Ground-Zero churning grey dirt/ash base skirt (wind-immune),
    /// 2. 7 sequential vertical rising grey dust/fire column tiers shooting skyward to ~180-240 m altitude,
    /// 3. Wide overhanging toroidal Mushroom Cap (under-curl, wide outer torus ring, and glowing apex dome).
    /// </summary>
    public static IReadOnlyList<MeltdownMushroomNodeSpec> BuildMeltdownMushroomCloudPlan(double blastRadiusMeters = 45.0)
    {
        var radius = Math.Clamp(double.IsFinite(blastRadiusMeters) ? blastRadiusMeters : 45.0, 15.0, 80.0);
        var heightScale = Math.Clamp(0.75 + ((radius - 15.0) / 65.0) * 0.65, 0.75, 1.40);
        var sizeScale = (float)heightScale;

        // 1. Base Skirt: guaranteed >= 40x40 m localized churning dust/dirt vortex (radius >= 22 m => >= 44 m diameter).
        var skirtRadius = Math.Max(22.0, radius * 0.55);
        var nodes = new List<MeltdownMushroomNodeSpec>(12)
        {
            new(0.05, AltitudeMeters: 2.5, RingRadiusMeters: 0.0, EmitterCount: 1, SmokeScale: Math.Clamp(8.0f * sizeScale, 5.5f, 13.0f), FireScale: Math.Clamp(5.5f * sizeScale, 3.8f, 9.0f), MeltdownMushroomStage.BaseSkirt),
            new(0.20, AltitudeMeters: 3.5, RingRadiusMeters: skirtRadius, EmitterCount: 10, SmokeScale: Math.Clamp(6.8f * sizeScale, 4.8f, 11.0f), FireScale: Math.Clamp(4.0f * sizeScale, 2.8f, 6.8f), MeltdownMushroomStage.BaseSkirt)
        };

        // 2. Rising Grey Column Stem: 7 vertical tiers climbing sequentially upward from 16 m -> 178 m (scaled).
        double[] baseStemAltitudes = [16.0, 38.0, 62.0, 88.0, 116.0, 146.0, 176.0];
        for (var i = 0; i < baseStemAltitudes.Length; i++)
        {
            var t = i / (double)(baseStemAltitudes.Length - 1);
            var alt = baseStemAltitudes[i] * heightScale;
            var stemRingRadius = (5.5 + (t * 4.5)) * heightScale;
            var smokeScale = Math.Clamp((5.8f + ((float)t * 2.4f)) * sizeScale, 4.5f, 12.5f);
            var fireScale = Math.Clamp((4.2f - ((float)t * 0.8f)) * sizeScale, 2.5f, 6.8f);
            nodes.Add(new MeltdownMushroomNodeSpec(
                DelaySeconds: 0.30 + (i * 0.40),
                AltitudeMeters: alt,
                RingRadiusMeters: stemRingRadius,
                EmitterCount: i < 2 ? 3 : 4,
                SmokeScale: smokeScale,
                FireScale: fireScale,
                Stage: MeltdownMushroomStage.RisingStem));
        }

        // 3. Overhanging Toroidal Mushroom Cap & Crown (wider than both the stem and base skirt!).
        var underCurlRadius = Math.Max(30.0, skirtRadius * 1.30);
        var mainTorusRadius = Math.Max(46.0, skirtRadius * 1.95);
        var crownRadius = Math.Max(22.0, skirtRadius * 0.95);

        nodes.Add(new MeltdownMushroomNodeSpec(
            DelaySeconds: 2.85,
            AltitudeMeters: 168.0 * heightScale,
            RingRadiusMeters: underCurlRadius,
            EmitterCount: 8,
            SmokeScale: Math.Clamp(9.5f * sizeScale, 7.0f, 15.0f),
            FireScale: Math.Clamp(5.8f * sizeScale, 4.0f, 9.5f),
            Stage: MeltdownMushroomStage.CapUnderCurl));

        nodes.Add(new MeltdownMushroomNodeSpec(
            DelaySeconds: 3.20,
            AltitudeMeters: 194.0 * heightScale,
            RingRadiusMeters: mainTorusRadius,
            EmitterCount: 12,
            SmokeScale: Math.Clamp(12.5f * sizeScale, 9.0f, 19.0f),
            FireScale: Math.Clamp(5.0f * sizeScale, 3.5f, 8.5f),
            Stage: MeltdownMushroomStage.CapMainTorus));

        nodes.Add(new MeltdownMushroomNodeSpec(
            DelaySeconds: 3.55,
            AltitudeMeters: 220.0 * heightScale,
            RingRadiusMeters: crownRadius,
            EmitterCount: 6,
            SmokeScale: Math.Clamp(14.0f * sizeScale, 10.0f, 21.0f),
            FireScale: Math.Clamp(6.2f * sizeScale, 4.2f, 10.0f),
            Stage: MeltdownMushroomStage.CapApexCrown));

        return nodes;
    }

    /// <summary>
    /// Converts a 2D planetary paratrooper drop pattern offset into a bounded 3D zero-gravity tactical insertion offset
    /// (<c>18–56 m</c> radial standoff and staggered <c>-8..+20 m</c> 3D elevation) so space paratroopers arrive in a
    /// spherical combat shell around the target instead of spawning <c>+95 m</c> above an imaginary planet plane.
    /// </summary>
    public static ZeroGravityManeuverOffset3D ComputeZeroGravityInsertionOffset(
        HorizontalOffsetMeters baseOffset,
        int trooperIndex,
        int squadCount,
        Random? random = null)
    {
        var rng = random ?? Random.Shared;
        var rawForward = double.IsFinite(baseOffset.X) ? baseOffset.X : 0.0;
        var rawRight = double.IsFinite(baseOffset.Z) ? baseOffset.Z : 0.0;
        var rawRadius = Math.Sqrt((rawForward * rawForward) + (rawRight * rawRight));

        double dirForward;
        double dirRight;
        if (rawRadius > 1e-3)
        {
            dirForward = rawForward / rawRadius;
            dirRight = rawRight / rawRadius;
        }
        else
        {
            var fallbackAngle = ((2.0 * Math.PI * Math.Max(0, trooperIndex)) / Math.Max(1, squadCount)) + (rng.NextDouble() * 0.25);
            dirForward = Math.Cos(fallbackAngle);
            dirRight = Math.Sin(fallbackAngle);
        }

        // Map wide planetary drop rings (0-140 m) into a tight, visible zero-G jetpack engagement shell (18-56 m).
        var clampedRadius = rawRadius <= 1e-3
            ? 22.0 + (rng.NextDouble() * 12.0)
            : Math.Clamp(18.0 + (rawRadius * 0.32), 18.0, 56.0);

        // Stagger 3D vertical layers across the squad (-8 m to +20 m) so troopers surround the player in 3D space.
        var normalizedSlot = squadCount <= 1
            ? 0.5
            : (Math.Clamp(trooperIndex, 0, squadCount - 1) / (double)(squadCount - 1));
        var baseElevation = -6.0 + (normalizedSlot * 22.0);
        var jitterElevation = (rng.NextDouble() - 0.5) * 4.0;
        var upMeters = Math.Clamp(baseElevation + jitterElevation, -10.0, 22.0);

        return new ZeroGravityManeuverOffset3D(
            dirForward * clampedRadius,
            dirRight * clampedRadius,
            upMeters);
    }

    /// <summary>
    /// Computes the next 3D zero-gravity jetpack combat orbit/flanking waypoint offset around a target,
    /// advancing azimuth by <paramref name="orbitDirection"/> * <paramref name="angularStepRadians"/> at a clamped
    /// standoff radius and 3D elevation offset so jetpack troopers actively strafe and flank while firing in vacuum.
    /// </summary>
    public static ZeroGravityManeuverOffset3D ComputeZeroGravityOrbitOffset(
        double currentForwardMeters,
        double currentRightMeters,
        double orbitDirection,
        double angularStepRadians,
        double preferredStandoffMeters,
        double minStandoffMeters,
        double maxStandoffMeters,
        double elevationOffsetMeters)
    {
        var minR = Math.Max(6.0, Math.Min(minStandoffMeters, maxStandoffMeters));
        var maxR = Math.Max(minR, maxStandoffMeters);
        var radius = Math.Clamp(
            double.IsFinite(preferredStandoffMeters) ? preferredStandoffMeters : ((minR + maxR) * 0.5),
            minR,
            maxR);

        var curF = double.IsFinite(currentForwardMeters) ? currentForwardMeters : radius;
        var curR = double.IsFinite(currentRightMeters) ? currentRightMeters : 0.0;
        var currentAzimuth = (Math.Abs(curF) > 1e-4 || Math.Abs(curR) > 1e-4)
            ? Math.Atan2(curR, curF)
            : 0.0;

        var sign = orbitDirection < 0.0 ? -1.0 : 1.0;
        var step = Math.Clamp(double.IsFinite(angularStepRadians) ? Math.Abs(angularStepRadians) : 0.75, 0.25, 2.20);
        var nextAzimuth = currentAzimuth + (sign * step);
        var clampedElevation = Math.Clamp(double.IsFinite(elevationOffsetMeters) ? elevationOffsetMeters : 0.0, -18.0, 22.0);

        return new ZeroGravityManeuverOffset3D(
            Math.Cos(nextAzimuth) * radius,
            Math.Sin(nextAzimuth) * radius,
            clampedElevation);
    }
}
