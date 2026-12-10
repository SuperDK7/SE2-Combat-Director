using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.Contracts.Calculations;

/// <summary>
/// 2D horizontal offset in meters relative to a target anchor (player or base grid).
/// </summary>
public readonly record struct HorizontalOffsetMeters(double X, double Z);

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
    /// </summary>
    public readonly record struct MeltdownBlastSpec(
        double DelaySeconds,
        double OffsetX,
        double OffsetZ,
        double HeightOffsetMeters,
        float RadiusScalar,
        float DamageScalar,
        bool UseWarhead250);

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
    /// Builds a staggered multi-blast meltdown detonation plan around the meltdown core.
    /// Hardcore mode produces 8 heavy staggered blasts spanning ~38–52 m destructive radius over ~5.6 s;
    /// non-hardcore mode produces 6 dramatic non-destructive shockwave VFX/SFX bursts over ~4.0 s.
    /// </summary>
    public static IReadOnlyList<MeltdownBlastSpec> BuildMeltdownDetonationPlan(
        bool hardcoreDestructive,
        Random? random = null)
    {
        var rng = random ?? Random.Shared;
        var baseAngle = rng.NextDouble() * Math.PI * 2.0;

        if (hardcoreDestructive)
        {
            var blasts = new List<MeltdownBlastSpec>(8)
            {
                // Initial core containment breach (Warhead250: 18 m * 1.35 = ~24.3 m)
                new(0.0, 0.0, 0.0, 1.5, 1.35f, 1.25f, UseWarhead250: true)
            };

            // 6 staggered perimeter blasts (60 deg ring at 18–31 m radius) combining for a ~38–52 m destruction footprint.
            for (var i = 0; i < 6; i++)
            {
                var angle = baseAngle + (i * (Math.PI * 2.0 / 6.0)) + ((rng.NextDouble() - 0.5) * 0.25);
                var dist = 18.0 + (rng.NextDouble() * 13.0);
                var useWarhead = i % 2 == 0;
                blasts.Add(new MeltdownBlastSpec(
                    DelaySeconds: (i + 1) * 0.8,
                    OffsetX: Math.Cos(angle) * dist,
                    OffsetZ: Math.Sin(angle) * dist,
                    HeightOffsetMeters: 1.5 + (rng.NextDouble() * 2.5),
                    RadiusScalar: useWarhead ? 1.15f : 1.40f,
                    DamageScalar: useWarhead ? 1.05f : 1.20f,
                    UseWarhead250: useWarhead));
            }

            // Final catastrophic core collapse (Warhead250: 18 m * 1.45 = ~26.1 m)
            blasts.Add(new MeltdownBlastSpec(5.6, 0.0, 0.0, 2.5, 1.45f, 1.40f, UseWarhead250: true));
            return blasts;
        }

        // Safe / Hardcore OFF: 6 dramatic non-destructive shockwave bursts around the meltdown core.
        var shockwaves = new List<MeltdownBlastSpec>(6)
        {
            new(0.0, 0.0, 0.0, 2.0, 1.20f, 0.0f, UseWarhead250: true)
        };

        for (var i = 0; i < 4; i++)
        {
            var angle = baseAngle + (i * (Math.PI * 2.0 / 4.0)) + ((rng.NextDouble() - 0.5) * 0.30);
            var dist = 16.0 + (rng.NextDouble() * 14.0);
            shockwaves.Add(new MeltdownBlastSpec(
                DelaySeconds: (i + 1) * 0.8,
                OffsetX: Math.Cos(angle) * dist,
                OffsetZ: Math.Sin(angle) * dist,
                HeightOffsetMeters: 2.0 + (rng.NextDouble() * 2.0),
                RadiusScalar: 1.05f,
                DamageScalar: 0.0f,
                UseWarhead250: true));
        }

        shockwaves.Add(new MeltdownBlastSpec(4.0, 0.0, 0.0, 3.0, 1.35f, 0.0f, UseWarhead250: true));
        return shockwaves;
    }
}
