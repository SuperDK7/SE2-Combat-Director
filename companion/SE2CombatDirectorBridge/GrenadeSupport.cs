namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Reflection;
using Keen.Game2.Simulation.GameSystems.AI.BehaviorTree.Nodes;
using Keen.Game2.Simulation.GameSystems.Explosions;
using Keen.Game2.Simulation.GameSystems.GameTimes;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.FloatingObjects;
using Keen.Game2.Simulation.WorldObjects.Throwables;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.AI.BehaviorTree.Components;
using Keen.VRage.AI.BehaviorTree.Definitions;
using Keen.VRage.AI.BehaviorTree.Definitions.NodeObjectBuilders;
using Keen.VRage.AI.Perception;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Builders;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Character;
using Keen.VRage.Physics.Components;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Implements Section 3.6 + 4.1.1.84 native Keen grenade detection (<c>NativeKeenGrenadesDetected</c>),
/// native Frag &amp; Flashbang tuning + spawning (<see cref="GrenadeSettings.EnableNativeKeenGrenadesWhenDetected"/>),
/// Q1 auto-suppression of legacy downward-rocket grenade fallback when native grenades exist,
/// and the player-safe tactical flashbang substitute (<see cref="GrenadeSettings.EnableNpcFlashbangSubstitute"/>).
/// </summary>
internal sealed class GrenadeSupport
{
    private const string FlashbangOverrideReason = "flashbang";
    private const double SurroundTestDurationSeconds = 60.0;
    private const double SurroundTestMinDistanceMeters = 10.0;
    private const double SurroundTestMaxDistanceMeters = 40.0;
    private const double SurroundTestHardMinIntervalSeconds = 0.5;
    private const double SurroundTestHardMaxIntervalSeconds = 15.0;
    private const double SurroundTestDefaultMinIntervalSeconds = 0.5;
    private const double SurroundTestDefaultMaxIntervalSeconds = 3.0;
    private static readonly Guid GrenadeWardenThrowGateWaitNodeId = new("e338603a-b8c6-457e-87a8-49512a3aeef1");

    private readonly VanillaDefinitionSnapshotStore _snapshots;
    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly SmokeAndWeatherDirector _smokeAndWeather;
    private readonly Func<Action, TimeSpan, bool> _tryEnqueueDelayed;
    private readonly Dictionary<Entity, DateTime> _blindedUntilUtc = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Entity, int> _remainingGrenadesByNpc = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Entity, DateTime> _lastGrenadeThrowByNpcUtc = new(ReferenceEqualityComparer.Instance);
    private readonly List<string> _detectedDefinitions = new();

    private GrenadeSettings _settings = new();
    private DateTime _lastAutoTriggerUtc = DateTime.MinValue;
    private DateTime _lastExplosionTriggerUtc = DateTime.MinValue;
    private DateTime _nextNativeThrowTypeRollUtc = DateTime.MinValue;
    private bool _nativeThrowerCurrentlyFlashbang;
    private bool _explosionFusePending;
    private volatile bool _nativeGrenadesDetected;
    private int _activeGrenadeOverrideCount;
    private int _grenadeGeneration;
    private DateTime? _surroundTestEndsAtUtc;
    private DateTime _nextSurroundTestShotAtUtc = DateTime.MinValue;
    private int _surroundTestShotsFired;
    private int _surroundTestGeneration;
    private bool _surroundTestDelayedShotScheduled;
    private (double MinSeconds, double MaxSeconds)? _surroundTestIntervalOverride;

    public GrenadeSupport(
        VanillaDefinitionSnapshotStore snapshots,
        NpcDefinitionPatcher npcPatcher,
        SmokeAndWeatherDirector smokeAndWeather,
        Func<Action, TimeSpan, bool> tryEnqueueDelayed)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
        _smokeAndWeather = smokeAndWeather ?? throw new ArgumentNullException(nameof(smokeAndWeather));
        _tryEnqueueDelayed = tryEnqueueDelayed ?? throw new ArgumentNullException(nameof(tryEnqueueDelayed));
    }

    public bool NativeKeenGrenadesDetected => _nativeGrenadesDetected;

    public IReadOnlyList<string> DetectedDefinitionNames => _detectedDefinitions;

    public int ActiveBlindedNpcCount => _blindedUntilUtc.Count;

    public bool IsSurroundExplosionTestActive =>
        _surroundTestEndsAtUtc is { } endsUtc && DateTime.UtcNow < endsUtc;

    public int? SurroundExplosionTestRemainingSeconds =>
        _surroundTestEndsAtUtc is { } endsUtc && DateTime.UtcNow < endsUtc
            ? Math.Max(1, (int)Math.Ceiling((endsUtc - DateTime.UtcNow).TotalSeconds))
            : null;

    public event Action<string>? GrenadeCueRaised;

    public event Action<WorldTransform, bool>? SpatialGrenadeBarkRequested;

    public bool RefreshDetection(DefinitionManager? dm)
    {
        _detectedDefinitions.Clear();
        if (dm is null)
        {
            _nativeGrenadesDetected = false;
            return false;
        }

        try
        {
            foreach (var def in dm.GetDefinitionsOfTypeAndDescendants<Definition>())
            {
                if (def is null) continue;
                var typeName = def.GetType().Name;
                if (typeName.Contains("Grenade", StringComparison.OrdinalIgnoreCase) ||
                    typeName.Contains("Throwable", StringComparison.OrdinalIgnoreCase))
                {
                    _detectedDefinitions.Add($"{typeName}:{def.DebugName ?? def.Guid.ToString("N")}");
                }
            }
        }
        catch
        {
        }

        _nativeGrenadesDetected = _detectedDefinitions.Count > 0;
        return _nativeGrenadesDetected;
    }

    public void Apply(GrenadeSettings settings, DefinitionManager? dm)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Enforce P0-15 NO-GO even if external JSON passed true.
        _settings = settings with { EnableNpcFragSubstitute = false };
        RefreshDetection(dm);
        ApplyRocketExplosionProfileBaseline(dm, forceRestore: false);
        ApplyNativeGrenadeDefinitions(dm, _settings, Random.Shared);

        if (!_settings.EnableNpcFlashbangSubstitute)
        {
            var server = Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());
            ClearExpiredOrAll(server, clearAll: true);
        }
    }

    public void ProcessRuntimeTick(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Random rng,
        bool suppressNewThrows = false)
    {
        ClearExpiredOrAll(serverSession, clearAll: false);

        if (serverSession is { IsUnloading: false } && player.PlayerPosition.HasValue)
        {
            ProcessSurroundExplosionTestTick(serverSession, clientSession, player, rng);
        }

        if (suppressNewThrows || serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return;
        }

        var useNativeGrenades = _nativeGrenadesDetected && _settings.EnableNativeKeenGrenadesWhenDetected;
        if (useNativeGrenades)
        {
            MaybeUpdateNativeThrowerOrdanceMix(serverSession, rng);
        }

        // Run rocket-simulated battlefield grenade explosions whenever enabled (even alongside SE2 4.1.1 native throwables).
        if (_settings.EnableSimulatedGrenadeExplosions)
        {
            ProcessSimulatedGrenadeExplosionTick(serverSession, clientSession, player, profile, rng);
        }

        if (!_settings.EnableNpcFlashbangSubstitute)
        {
            return;
        }

        var cooldownSeconds = Math.Clamp(_settings.GrenadeFrequencySeconds.Resolve(rng), 6.0, 120.0);
        if ((DateTime.UtcNow - _lastAutoTriggerUtc).TotalSeconds < cooldownSeconds)
        {
            return;
        }

        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
        if (identities is null) return;

        var playerPos = player.PlayerPosition.Value;
        var sumPos = Vector3D.Zero;
        var alertedCount = 0;

        foreach (var life in Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities))
        {
            var entity = life.Entity;
            if (entity is null || _blindedUntilUtc.ContainsKey(entity)) continue;
            if (!Se2WorldContextScanner.TryReadWorldTransform(entity, out var wt)) continue;

            if (Se2DefinitionHelper.DistanceBetween(playerPos, wt.Position) > 45.0) continue;

            var state = perception?.GetPerceptionState(entity);
            if (state is null || state.Alertness >= AlertnessState.Suspicious || state.PrimaryThreat is not null)
            {
                sumPos += wt.Position;
                alertedCount++;
            }
        }

        if (alertedCount < 1) return;

        var center = sumPos / alertedCount;
        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, center, player);
        var duration = Math.Clamp(_settings.FlashbangDurationSeconds.Resolve(rng), 0.5, 15.0);
        var radius = Math.Clamp(_settings.FlashbangRadiusMeters.Resolve(rng), 2.0, 40.0);

        var affected = DetonateFlashbangAt(serverSession, clientSession, center, localUp, radius, duration);
        BridgeDiagnosticsLogger.Info(
            "Explosions",
            $"Flashbang triggered near {alertedCount} alerted hostile(s); blinded={affected}, radius={radius:0.0}m, duration={duration:0.0}s.");
    }

    public int DetonateFlashbangAt(
        Session? serverSession,
        Session? clientSession,
        Vector3D centerPos,
        Vector3D localUp,
        double radiusMeters,
        double durationSeconds)
    {
        _lastAutoTriggerUtc = DateTime.UtcNow;

        var orient = Se2DefinitionHelper.CreateOrientedTransform(centerPos, centerPos + localUp, localUp).Orientation;
        _smokeAndWeather.SpawnFlashBurst(clientSession, centerPos + localUp * 0.85, orient);

        if (serverSession is null || serverSession.IsUnloading)
        {
            return 0;
        }

        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
        if (identities is null) return 0;

        var clampedRadius = Math.Clamp(radiusMeters, 1.5, 50.0);
        var clampedDuration = Math.Clamp(durationSeconds, 0.5, 20.0);
        var expiresAt = DateTime.UtcNow.AddSeconds(clampedDuration);
        var affected = 0;

        foreach (var life in Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities))
        {
            var entity = life.Entity;
            if (entity is null || !Se2WorldContextScanner.TryReadWorldTransform(entity, out var wt)) continue;
            if (Se2DefinitionHelper.DistanceBetween(centerPos, wt.Position) > clampedRadius) continue;

            _npcPatcher.SetTemporaryPerceptionOverride(
                entity,
                FlashbangOverrideReason,
                maxVisionMeters: 0.1f,
                maxHearingMeters: 0.1f,
                serverSession);

            var state = perception?.GetPerceptionState(entity);
            if (state is not null)
            {
                try
                {
                    state.ClearTargets();
                    state.RestoreAlertness(AlertnessState.Suspicious, 0.2f);
                    state.IsFlinching = true;
                    state.FlinchPosition = centerPos;
                    state.FlinchUntil = Se2DefinitionHelper.GetPerceptionElapsedTime(perception) + Math.Min(3.5, clampedDuration);
                }
                catch
                {
                }
            }

            _blindedUntilUtc[entity] = expiresAt;
            if (affected == 0)
            {
                SpatialGrenadeBarkRequested?.Invoke(wt, true);
            }

            affected++;
        }

        return affected;
    }

    public int TriggerFlashbangAction(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (!player.PlayerPosition.HasValue) return 0;

        var playerPos = player.PlayerPosition.Value;
        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, playerPos, player);
        var (fwd, _) = Se2DefinitionHelper.BuildTangentFrame(localUp, player.CameraForward);
        var targetPos = playerPos + fwd * 12.0;

        if (Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, targetPos, playerPos, localUp, 60.0, out var snapped))
        {
            targetPos = snapped;
        }

        var radius = Math.Clamp(_settings.FlashbangRadiusMeters.Resolve(rng), 3.0, 40.0);
        var duration = Math.Clamp(_settings.FlashbangDurationSeconds.Resolve(rng), 1.0, 15.0);

        if (_nativeGrenadesDetected &&
            _settings.EnableNativeKeenGrenadesWhenDetected &&
            serverSession is not null)
        {
            var spawnPos = playerPos + (localUp * 1.45) + (fwd * 1.1);
            var delta = targetPos + (localUp * 0.6) - spawnPos;
            var dist = Math.Max(1.0, delta.Length());
            var dir = delta / dist;
            var launchVec = (dir * 14.0) + (localUp * 3.8);
            var launchVel = new Vector3((float)launchVec.X, (float)launchVec.Y, (float)launchVec.Z);
            if (TrySpawnNativeThrownGrenade(
                    serverSession,
                    spawnPos,
                    targetPos,
                    localUp,
                    launchVel,
                    Se2DefinitionHelper.VanillaGuids.FlashGrenadeItemServer,
                    TimeSpan.FromSeconds(0.55),
                    "CD_NativeFlashbang"))
            {
                var nativeBlinded = ApplyFlashbangBlindFallback(serverSession, targetPos, radius, duration);
                return Math.Max(1, nativeBlinded);
            }
        }

        return DetonateFlashbangAt(serverSession, clientSession, targetPos, localUp, radius, duration);
    }

    public (bool Ok, string Message) TriggerGrenadeExplosionAction(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Random rng) =>
        TriggerDownwardRocketExplosionAction(serverSession, clientSession, player, profile, rng, announceInbound: true);

    public (bool Ok, string Message) TriggerDownwardRocketExplosionAction(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Random rng,
        bool announceInbound = false)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot trigger downward rocket explosion - no active server session or player position.");
        }

        var playerPos = player.PlayerPosition.Value;
        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, playerPos, player);
        var (fwd, right) = Se2DefinitionHelper.BuildTangentFrame(localUp, player.CameraForward);
        var impactPos = ResolveSafeExplosionImpactPoint(serverSession, profile, player, playerPos, localUp, fwd, right, minDist: 10.0, maxDist: 18.0, rng);

        var simOrient = Se2DefinitionHelper.CreateOrientedTransform(impactPos, impactPos + fwd, localUp).Orientation;
        _smokeAndWeather.SpawnFlashBurst(clientSession, impactPos + (localUp * 0.6), simOrient);

        var fired = DetonateSimulatedGrenadeOnGameThread(
            preferredSource: null,
            impactPos: impactPos,
            localUp: localUp,
            tangentFwd: fwd,
            clientSession: clientSession,
            clearPendingFlag: false,
            playerPos: playerPos,
            fallbackGridEntity: player.PilotedGrid?.Entity);
        if (fired)
        {
            if (announceInbound)
            {
                GrenadeCueRaised?.Invoke(SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.GrenadeInbound);
            }

            return (true, "Triggered downward rocket ground explosion near player.");
        }

        return (true, "Triggered downward rocket visual burst (no active projectile source entity in range).");
    }

    public (bool Ok, string Message) TriggerSurroundExplosionTestAction(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng,
        double? minIntervalSeconds = null,
        double? maxIntervalSeconds = null)
    {
        if (IsSurroundExplosionTestActive)
        {
            var firedSoFar = _surroundTestShotsFired;
            StopSurroundExplosionTest();
            BridgeDiagnosticsLogger.Info("Explosions", $"Stopped 60s 360° surround explosion test early ({firedSoFar} blast(s) fired).");
            return (true, $"Stopped 360° surround explosion test ({firedSoFar} blast(s) fired).");
        }

        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot start 360° surround explosion test — load into a Space Engineers 2 world first.");
        }

        if (minIntervalSeconds.HasValue || maxIntervalSeconds.HasValue)
        {
            var rawMin = minIntervalSeconds ?? maxIntervalSeconds ?? SurroundTestDefaultMinIntervalSeconds;
            var rawMax = maxIntervalSeconds ?? minIntervalSeconds ?? SurroundTestDefaultMaxIntervalSeconds;
            var clampedMin = Math.Clamp(rawMin, SurroundTestHardMinIntervalSeconds, SurroundTestHardMaxIntervalSeconds);
            var clampedMax = Math.Clamp(rawMax, SurroundTestHardMinIntervalSeconds, SurroundTestHardMaxIntervalSeconds);
            if (clampedMin > clampedMax)
            {
                (clampedMin, clampedMax) = (clampedMax, clampedMin);
            }

            _surroundTestIntervalOverride = (clampedMin, clampedMax);
        }
        else
        {
            _surroundTestIntervalOverride = null;
        }

        var (activeMin, activeMax) = ResolveActiveSurroundIntervalBounds();
        var paceLabel = Math.Abs(activeMax - activeMin) <= 0.01
            ? $"every {activeMin:0.0} s"
            : $"every {activeMin:0.0}–{activeMax:0.0} s randomly";

        var now = DateTime.UtcNow;
        _surroundTestGeneration++;
        _surroundTestEndsAtUtc = now.AddSeconds(SurroundTestDurationSeconds);
        _surroundTestShotsFired = 0;

        var firstFired = TryFireSurroundTestExplosion(serverSession, clientSession, player, rng, out var firstDistMeters);
        var nextDelay = RollSurroundTestIntervalSeconds(rng);
        _nextSurroundTestShotAtUtc = now.AddSeconds(nextDelay);
        ScheduleNextSurroundTestShot(_surroundTestGeneration, TimeSpan.FromSeconds(nextDelay));

        BridgeDiagnosticsLogger.Info(
            "Explosions",
            $"Started 60s 360° surround explosion test (10-40m, {paceLabel}, zero craters + protect grids; firstFired={firstFired}, firstDist={firstDistMeters:0.0}m, nextIn={nextDelay:0.0}s).");

        var firstSummary = firstFired
            ? $"first blast at {firstDistMeters:0} m"
            : "waiting for next clear spot";
        return (
            true,
            $"Started 60s 360° surround explosion test (10–40 m away, {paceLabel}, zero craters & grid protection; {firstSummary}, next in {nextDelay:0.0}s). Click again to stop early.");
    }

    public void StopSurroundExplosionTest()
    {
        _surroundTestGeneration++;
        _surroundTestEndsAtUtc = null;
        _nextSurroundTestShotAtUtc = DateTime.MinValue;
        _surroundTestDelayedShotScheduled = false;
        _surroundTestIntervalOverride = null;
    }

    public void ClearTrackedState(Session? serverSession)
    {
        ClearExpiredOrAll(serverSession, clearAll: true);
        _remainingGrenadesByNpc.Clear();
        _lastGrenadeThrowByNpcUtc.Clear();
        _explosionFusePending = false;
        _activeGrenadeOverrideCount = 0;
        _grenadeGeneration++;
        StopSurroundExplosionTest();
    }

    public void Reset(Session? serverSession)
    {
        ClearExpiredOrAll(serverSession, clearAll: true);
        _remainingGrenadesByNpc.Clear();
        _lastGrenadeThrowByNpcUtc.Clear();
        _settings = new GrenadeSettings();
        _lastAutoTriggerUtc = DateTime.MinValue;
        _lastExplosionTriggerUtc = DateTime.MinValue;
        _nextNativeThrowTypeRollUtc = DateTime.MinValue;
        _nativeThrowerCurrentlyFlashbang = false;
        _explosionFusePending = false;
        _activeGrenadeOverrideCount = 0;
        _grenadeGeneration++;
        StopSurroundExplosionTest();
    }

    private (double MinSeconds, double MaxSeconds) ResolveActiveSurroundIntervalBounds()
    {
        if (_surroundTestIntervalOverride is { } ov)
        {
            return ov;
        }

        var setting = _settings.SurroundExplosionTestIntervalSeconds;
        if (setting is null)
        {
            return (SurroundTestDefaultMinIntervalSeconds, SurroundTestDefaultMaxIntervalSeconds);
        }

        if (setting.Mode == StatSettingMode.Random)
        {
            var min = Math.Clamp(setting.Min, SurroundTestHardMinIntervalSeconds, SurroundTestHardMaxIntervalSeconds);
            var max = Math.Clamp(setting.Max, SurroundTestHardMinIntervalSeconds, SurroundTestHardMaxIntervalSeconds);
            return min <= max ? (min, max) : (max, min);
        }

        var fixedVal = Math.Clamp(setting.Value, SurroundTestHardMinIntervalSeconds, SurroundTestHardMaxIntervalSeconds);
        return (fixedVal, fixedVal);
    }

    private double RollSurroundTestIntervalSeconds(Random rng)
    {
        var (min, max) = ResolveActiveSurroundIntervalBounds();
        return min >= max ? min : min + (rng.NextDouble() * (max - min));
    }

    private void ScheduleNextSurroundTestShot(int capturedTestGen, TimeSpan delay)
    {
        var clampedDelay = delay < TimeSpan.FromMilliseconds(100) ? TimeSpan.FromMilliseconds(100) : delay;
        _surroundTestDelayedShotScheduled = _tryEnqueueDelayed(() =>
        {
            if (capturedTestGen != _surroundTestGeneration || !_surroundTestEndsAtUtc.HasValue)
            {
                return;
            }

            _surroundTestDelayedShotScheduled = false;
            var now = DateTime.UtcNow;
            if (now >= _surroundTestEndsAtUtc.Value)
            {
                var totalFired = _surroundTestShotsFired;
                StopSurroundExplosionTest();
                BridgeDiagnosticsLogger.Info("Explosions", $"Completed 60s 360° surround explosion test ({totalFired} blast(s) fired).");
                return;
            }

            var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
            var serverSession = Se2WorldContextScanner.TryGetActiveServerSession(coreScene);
            var clientSession = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
            if (serverSession is null || serverSession.IsUnloading)
            {
                StopSurroundExplosionTest();
                return;
            }

            var player = Se2WorldContextScanner.ResolvePlayerContext(coreScene, clientSession, serverSession);
            if (player.PlayerPosition.HasValue)
            {
                _ = TryFireSurroundTestExplosion(serverSession, clientSession, player, Random.Shared, out _);
            }

            var nextDelay = RollSurroundTestIntervalSeconds(Random.Shared);
            _nextSurroundTestShotAtUtc = now.AddSeconds(nextDelay);
            ScheduleNextSurroundTestShot(capturedTestGen, TimeSpan.FromSeconds(nextDelay));
        }, clampedDelay);
    }

    private void ProcessSurroundExplosionTestTick(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (!_surroundTestEndsAtUtc.HasValue)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (now >= _surroundTestEndsAtUtc.Value)
        {
            var totalFired = _surroundTestShotsFired;
            StopSurroundExplosionTest();
            BridgeDiagnosticsLogger.Info("Explosions", $"Completed 60s 360° surround explosion test ({totalFired} blast(s) fired).");
            return;
        }

        // Precision sub-second scheduling runs via ScheduleNextSurroundTestShot; fall back here only if not scheduled.
        if (_surroundTestDelayedShotScheduled || now < _nextSurroundTestShotAtUtc)
        {
            return;
        }

        _ = TryFireSurroundTestExplosion(serverSession, clientSession, player, rng, out _);
        var nextDelay = RollSurroundTestIntervalSeconds(rng);
        _nextSurroundTestShotAtUtc = now.AddSeconds(nextDelay);
        ScheduleNextSurroundTestShot(_surroundTestGeneration, TimeSpan.FromSeconds(nextDelay));
    }

    private bool TryFireSurroundTestExplosion(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng,
        out double actualDistanceMeters)
    {
        actualDistanceMeters = 0.0;
        if (!player.PlayerPosition.HasValue)
        {
            return false;
        }

        var playerPos = player.PlayerPosition.Value;
        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, playerPos, player);
        var (fwd, right) = Se2DefinitionHelper.BuildTangentFrame(localUp, player.CameraForward);

        var hasGridSafeSpot = TryResolveSurroundTestImpactPoint(
            serverSession,
            player,
            playerPos,
            localUp,
            fwd,
            right,
            rng,
            out var impactPos,
            out var snappedToPlanet);

        if (hasGridSafeSpot && snappedToPlanet)
        {
            actualDistanceMeters = Se2DefinitionHelper.DistanceBetween(playerPos, impactPos);
            var simOrient = Se2DefinitionHelper.CreateOrientedTransform(impactPos, impactPos + fwd, localUp).Orientation;
            _smokeAndWeather.SpawnFlashBurst(clientSession, impactPos + (localUp * 0.6), simOrient);

            var fired = DetonateSimulatedGrenadeOnGameThread(
                preferredSource: null,
                impactPos: impactPos,
                localUp: localUp,
                tangentFwd: fwd,
                clientSession: clientSession,
                clearPendingFlag: false,
                playerPos: playerPos,
                fallbackGridEntity: player.PilotedGrid?.Entity,
                forceZeroVoxelCraters: true,
                forceZeroDamage: true);
            if (!fired)
            {
                fired = TryTriggerDirectExplosionEffect(serverSession, impactPos, localUp, "surround-test-fallback");
            }

            if (fired)
            {
                _surroundTestShotsFired++;
            }

            return fired;
        }

        // Player is in space (no planet voxels below) or inside a large base/station grid bounding box where no
        // grid-clear rocket impact point exists within 10–40 m: trigger a pure audio+visual SE2 explosion effect
        // (zero physics, zero damage, zero voxel edits) so 360° surround testing still works reliably everywhere.
        if (!hasGridSafeSpot)
        {
            var angle = rng.NextDouble() * 2.0 * Math.PI;
            var dist = SurroundTestMinDistanceMeters +
                       (rng.NextDouble() * (SurroundTestMaxDistanceMeters - SurroundTestMinDistanceMeters));
            var candidate = playerPos + (fwd * (Math.Cos(angle) * dist)) + (right * (Math.Sin(angle) * dist));
            impactPos = Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, candidate, playerPos, localUp, 22.0, out var snapped) &&
                        Se2DefinitionHelper.DistanceBetween(playerPos, snapped) <= SurroundTestMaxDistanceMeters + 5.0
                ? snapped
                : candidate;
        }

        actualDistanceMeters = Se2DefinitionHelper.DistanceBetween(playerPos, impactPos);
        var fallbackOrient = Se2DefinitionHelper.CreateOrientedTransform(impactPos, impactPos + fwd, localUp).Orientation;
        _smokeAndWeather.SpawnFlashBurst(clientSession, impactPos + (localUp * 0.6), fallbackOrient);

        var effectTriggered = TryTriggerDirectExplosionEffect(
            serverSession,
            impactPos,
            localUp,
            snappedToPlanet ? "surround-test-grid-safe-vfx" : "surround-test-space-vfx");
        if (effectTriggered)
        {
            _surroundTestShotsFired++;
        }

        return effectTriggered;
    }

    private static bool TryResolveSurroundTestImpactPoint(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Vector3D playerPos,
        Vector3D localUp,
        Vector3D fwd,
        Vector3D right,
        Random rng,
        out Vector3D resolvedImpactPos,
        out bool snappedToPlanet)
    {
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
        var baseAngle = rng.NextDouble() * 2.0 * Math.PI;

        for (var attempt = 0; attempt < 16; attempt++)
        {
            var angle = attempt == 0
                ? baseAngle
                : baseAngle + (attempt * (2.0 * Math.PI / 16.0)) + ((rng.NextDouble() - 0.5) * 0.18);
            var dist = SurroundTestMinDistanceMeters +
                       (rng.NextDouble() * (SurroundTestMaxDistanceMeters - SurroundTestMinDistanceMeters));
            var candidate = playerPos + (fwd * (Math.Cos(angle) * dist)) + (right * (Math.Sin(angle) * dist));
            var snappedOk = Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, candidate, playerPos, localUp, 22.0, out var snapped);
            var snappedPos = snappedOk ? snapped : candidate;

            // Keep final 3D distance within the requested 10–40 m surround ring (with slight terrain-slope tolerance).
            var dist3D = Se2DefinitionHelper.DistanceBetween(playerPos, snappedPos);
            if (dist3D < SurroundTestMinDistanceMeters - 1.5 || dist3D > SurroundTestMaxDistanceMeters + 5.0)
            {
                continue;
            }

            // Keep every test explosion >= 8.5 m outside the outer bounding box of real nearby grids (rovers, ships, buildings),
            // ignoring tiny broken wreckage/debris fragments (< 5 blocks) so post-meltdown scrap doesn't block terrain rockets.
            var grids = Se2WorldContextScanner.CollectWorldGridCandidates(coreScene, serverSession, snappedPos, ownership, player.LocalOwnerId);
            var tooCloseToGrid = false;
            foreach (var g in grids)
            {
                if (g.BlockCount < 5)
                {
                    continue;
                }

                if ((g.DistanceMeters ?? double.PositiveInfinity) <= 8.5)
                {
                    tooCloseToGrid = true;
                    break;
                }
            }

            if (!tooCloseToGrid)
            {
                resolvedImpactPos = snappedPos;
                snappedToPlanet = snappedOk;
                return true;
            }
        }

        resolvedImpactPos = default;
        snappedToPlanet = false;
        return false;
    }

    private void ProcessSimulatedGrenadeExplosionTick(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Random rng)
    {
        if (_explosionFusePending || player.PilotedGrid is not null)
        {
            return;
        }

        var cooldownSeconds = Math.Clamp(_settings.GrenadeFrequencySeconds.Resolve(rng), 8.0, 120.0);
        if ((DateTime.UtcNow - _lastExplosionTriggerUtc).TotalSeconds < cooldownSeconds)
        {
            return;
        }

        var playerPos = player.PlayerPosition!.Value;
        if (IsPlayerHighAirborne(serverSession, player, playerPos))
        {
            return;
        }

        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
        if (identities is null) return;

        var maxPerNpc = Math.Clamp(_settings.MaxGrenadesPerNpc, 1, 20);
        var nowUtc = DateTime.UtcNow;
        Entity? thrower = null;
        var bestDist = double.PositiveInfinity;
        foreach (var life in Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities))
        {
            var entity = life.Entity;
            if (entity is null || !Se2WorldContextScanner.TryReadWorldTransform(entity, out var wt)) continue;
            var dist = Se2DefinitionHelper.DistanceBetween(playerPos, wt.Position);
            if (dist < 9.0 || dist > 105.0) continue;

            if (!_remainingGrenadesByNpc.TryGetValue(entity, out var remaining))
            {
                remaining = maxPerNpc;
                _remainingGrenadesByNpc[entity] = remaining;
            }
            else if (remaining > maxPerNpc)
            {
                remaining = maxPerNpc;
                _remainingGrenadesByNpc[entity] = remaining;
            }

            if (remaining <= 0) continue;

            if (_lastGrenadeThrowByNpcUtc.TryGetValue(entity, out var lastNpcThrow) &&
                (nowUtc - lastNpcThrow).TotalSeconds < cooldownSeconds)
            {
                continue;
            }

            var state = perception?.GetPerceptionState(entity);
            if (state is null || state.Alertness >= AlertnessState.Alert || state.PrimaryThreat is not null)
            {
                if (dist < bestDist)
                {
                    bestDist = dist;
                    thrower = entity;
                }
            }
        }

        if (thrower is null)
        {
            return;
        }

        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, playerPos, player);
        var (fwd, right) = Se2DefinitionHelper.BuildTangentFrame(localUp, player.CameraForward);
        var scatter = Math.Clamp(_settings.SimulatedExplosionScatterMeters.Resolve(rng), 5.0, 40.0);
        if (!TryResolveGridSafeImpactPoint(serverSession, profile, player, playerPos, localUp, fwd, right, scatter, rng, out var impactPos))
        {
            return;
        }

        var orient = Se2DefinitionHelper.CreateOrientedTransform(impactPos, impactPos + fwd, localUp).Orientation;
        var hasThrowerWt = Se2WorldContextScanner.TryReadWorldTransform(thrower, out var throwerWt);
        Vector3D? throwerOrigin = hasThrowerWt ? throwerWt.Position : null;

        // Mix ~30% arcing SE2 4.1.1 native FragGrenadeItem_Server throws alongside ~70% fuse-telegraphed downward rocket bombardment
        // so players experience both close-range frag grenades and dramatic downward rocket strikes.
        var mixNativeArcFrag = _nativeGrenadesDetected &&
                               _settings.EnableNativeKeenGrenadesWhenDetected &&
                               rng.NextDouble() < 0.30;
        if (mixNativeArcFrag &&
            TryLaunchArcingBattlefieldFrag(serverSession, playerPos, impactPos, localUp, fwd, throwerOrigin, rng))
        {
            _lastExplosionTriggerUtc = nowUtc;
            _lastGrenadeThrowByNpcUtc[thrower] = nowUtc;
            var remAfterNative = Math.Max(0, _remainingGrenadesByNpc.GetValueOrDefault(thrower, maxPerNpc) - 1);
            _remainingGrenadesByNpc[thrower] = remAfterNative;
            BridgeDiagnosticsLogger.Info(
                "Explosions",
                $"NativeBattlefieldFrag launched by npc={thrower.DebugName ?? Se2WorldContextScanner.TryReadEntityPackedId(thrower, thrower)} (remaining={remAfterNative}/{maxPerNpc}, dist={bestDist:0.0}m).");
            GrenadeCueRaised?.Invoke("GrenadeInbound");
            if (hasThrowerWt)
            {
                SpatialGrenadeBarkRequested?.Invoke(throwerWt, false);
            }

            return;
        }

        _smokeAndWeather.SpawnFlashBurst(clientSession, impactPos + (localUp * 0.6), orient);

        var fuseSeconds = Math.Clamp(_settings.GrenadeFuseSeconds.Resolve(rng), 0.5, 8.0);
        _explosionFusePending = true;
        _lastExplosionTriggerUtc = nowUtc;
        _lastGrenadeThrowByNpcUtc[thrower] = nowUtc;
        var updatedRemaining = Math.Max(0, _remainingGrenadesByNpc.GetValueOrDefault(thrower, maxPerNpc) - 1);
        _remainingGrenadesByNpc[thrower] = updatedRemaining;

        var grenadeRadius = Math.Clamp(Math.Max(2.6, _settings.SimulatedGrenadeExplosionRadiusMeters), 2.6, 4.0);
        var disableVoxel = _settings.DisableVoxelCraterDamage || _settings.DisableGrenadeVoxelDamage;
        var maxHardness = disableVoxel ? 0 : Math.Clamp(_settings.GrenadeMaxVoxelHardness, 0, 10);
        BridgeDiagnosticsLogger.Info(
            "Explosions",
            $"SimulatedGrenade queued by npc={thrower.DebugName ?? Se2WorldContextScanner.TryReadEntityPackedId(thrower, thrower)} (remaining={updatedRemaining}/{maxPerNpc}, dist={bestDist:0.0}m, radius={grenadeRadius:0.00}m, disableVoxel={disableVoxel}, maxHardness={maxHardness}).");
        GrenadeCueRaised?.Invoke("GrenadeInbound");
        if (hasThrowerWt)
        {
            SpatialGrenadeBarkRequested?.Invoke(throwerWt, false);
        }

        var capturedThrower = thrower;
        var capturedImpact = impactPos;
        var capturedUp = localUp;
        var capturedFwd = fwd;
        var capturedClient = clientSession;
        var capturedPlayerPos = playerPos;
        var capturedPilotedGrid = player.PilotedGrid?.Entity;

        if (!_tryEnqueueDelayed(
                () => DetonateSimulatedGrenadeOnGameThread(
                    capturedThrower,
                    capturedImpact,
                    capturedUp,
                    capturedFwd,
                    capturedClient,
                    clearPendingFlag: true,
                    playerPos: capturedPlayerPos,
                    fallbackGridEntity: capturedPilotedGrid),
                TimeSpan.FromSeconds(fuseSeconds)))
        {
            _explosionFusePending = false;
        }
    }

    private bool DetonateSimulatedGrenadeOnGameThread(
        Entity? preferredSource,
        Vector3D impactPos,
        Vector3D localUp,
        Vector3D tangentFwd,
        Session? clientSession,
        bool clearPendingFlag,
        Vector3D? playerPos = null,
        Entity? fallbackGridEntity = null,
        bool forceZeroVoxelCraters = false,
        bool forceZeroDamage = false)
    {
        try
        {
            var serverSession = Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());
            var dm = Singleton<DefinitionManager>.Instance;
            if (serverSession is null || serverSession.IsUnloading || dm is null)
            {
                return false;
            }

            var projectileSystem = Se2WorldContextScanner.TryFindComponent<ProjectileSystemSessionComponent>(serverSession);
            var rocketProj = Se2DefinitionHelper.TryGetDef<ProjectileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ProjectileRocketLauncher);
            if (projectileSystem is null || rocketProj is null)
            {
                return false;
            }

            var sourceEntity = ResolveProjectileSourceEntity(serverSession, preferredSource, impactPos, playerPos, fallbackGridEntity);
            if (sourceEntity is null || !Se2WorldContextScanner.TryReadWorldTransform(sourceEntity, out _))
            {
                var fallbackOrient = Se2DefinitionHelper.CreateOrientedTransform(impactPos, impactPos + tangentFwd, localUp).Orientation;
                _smokeAndWeather.SpawnFlashBurst(clientSession, impactPos + (localUp * 0.6), fallbackOrient);
                return TryTriggerDirectExplosionEffect(serverSession, impactPos, localUp, "no-projectile-source");
            }

            // Aim straight downward (-localUp) from 5.0 m above the surface impact point using tangentFwd as orthogonal up.
            // 5.0 m clears steep terrain/LOD offsets while impacting in ~25 ms at 200 m/s.
            var shotOrigin = impactPos + (localUp * 5.0);
            var shotWorld = Se2DefinitionHelper.CreateOrientedTransform(shotOrigin, impactPos, tangentFwd);

            var scheduledRestore = false;
            ApplyTemporaryGrenadeExplosionOverride(dm, forceZeroVoxelCraters, forceZeroDamage);
            _activeGrenadeOverrideCount++;
            var capturedGen = _grenadeGeneration;

            try
            {
                BridgeDiagnosticsLogger.Info(
                    "Explosions",
                    $"SimulatedGrenade detonated via source={sourceEntity.DebugName ?? Se2WorldContextScanner.TryReadEntityPackedId(sourceEntity, sourceEntity)} at ({impactPos.X:0.0},{impactPos.Y:0.0},{impactPos.Z:0.0}) [zeroCraters={forceZeroVoxelCraters}, zeroDamage={forceZeroDamage}].");

                static RelativeTransform ComputeRelativeShotTransform(WorldTransform sourceWt, WorldTransform desiredShotWorld)
                {
                    var invSrcOrient = Quaternion.Conjugate(sourceWt.Orientation);
                    var relPosD = Se2WorldContextScanner.RotateVectorByQuaternion(desiredShotWorld.Position - sourceWt.Position, invSrcOrient);
                    var relOrient = Quaternion.Normalize(invSrcOrient * desiredShotWorld.Orientation);
                    return new RelativeTransform
                    {
                        Position = new Vector3((float)relPosD.X, (float)relPosD.Y, (float)relPosD.Z),
                        Orientation = relOrient
                    };
                }

                var serverTimer = Se2WorldContextScanner.TryFindComponent<TimerSessionComponent>(serverSession);
                if (serverTimer is not null)
                {
                    var capturedSrc = sourceEntity;
                    var capturedShotWorld = shotWorld;
                    var capturedProj = rocketProj;
                    serverTimer.InvokeOnce(
                        TimeSpan.Zero,
                        () =>
                        {
                            try
                            {
                                // Compute RelativeTransform live on the Server Thread right before ShootProjectile so a
                                // moving or rotating source entity never causes multi-frame lever-arm aim drift.
                                if (!serverSession.IsUnloading &&
                                    Se2DefinitionHelper.IsEntityActive(capturedSrc) &&
                                    Se2WorldContextScanner.TryReadWorldTransform(capturedSrc, out var liveSourceWt))
                                {
                                    var liveRel = ComputeRelativeShotTransform(liveSourceWt, capturedShotWorld);
                                    projectileSystem.ShootProjectile(capturedProj, liveRel, capturedSrc, capturedSrc, capturedSrc.DEntity, null, null);
                                }
                            }
                            catch
                            {
                            }
                        },
                        Keen.VRage.Core.Game.GameSystems.GameTimes.TimeSource.GameTime);
                }
                else if (Se2WorldContextScanner.TryReadWorldTransform(sourceEntity, out var directSourceWt))
                {
                    var directRel = ComputeRelativeShotTransform(directSourceWt, shotWorld);
                    projectileSystem.ShootProjectile(
                        rocketProj,
                        directRel,
                        sourceEntity,
                        sourceEntity,
                        sourceEntity.DEntity,
                        null,
                        null);
                }

                scheduledRestore = _tryEnqueueDelayed(() =>
                {
                    if (capturedGen != _grenadeGeneration) return;
                    _activeGrenadeOverrideCount = Math.Max(0, _activeGrenadeOverrideCount - 1);
                    if (_activeGrenadeOverrideCount == 0)
                    {
                        ApplyRocketExplosionProfileBaseline(Singleton<DefinitionManager>.Instance, forceRestore: true);
                    }
                }, TimeSpan.FromMilliseconds(400));
                return true;
            }
            finally
            {
                if (!scheduledRestore && capturedGen == _grenadeGeneration)
                {
                    _activeGrenadeOverrideCount = Math.Max(0, _activeGrenadeOverrideCount - 1);
                    if (_activeGrenadeOverrideCount == 0)
                    {
                        ApplyRocketExplosionProfileBaseline(Singleton<DefinitionManager>.Instance, forceRestore: true);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("GrenadeSupport", "Simulated downward grenade explosion failed.", ex);
            return false;
        }
        finally
        {
            if (clearPendingFlag)
            {
                _explosionFusePending = false;
            }
        }
    }

    private static bool TryTriggerDirectExplosionEffect(
        Session serverSession,
        Vector3D explosionPos,
        Vector3D localUp,
        string reason)
    {
        try
        {
            var dm = Singleton<DefinitionManager>.Instance;
            if (serverSession.IsUnloading || dm is null)
            {
                return false;
            }

            var rocketExp = Se2DefinitionHelper.TryGetDef<ExplosionDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RocketExplosion);
            var effectsComp = Se2WorldContextScanner.TryFindComponent<ExplosionEffectsServerSessionComponent>(serverSession);
            if (rocketExp is null || rocketExp.CollisionMaterial is null || effectsComp is null)
            {
                return false;
            }

            var upNorm = localUp;
            if (upNorm.Normalize() < 1e-4)
            {
                upNorm = new Vector3D(0, 1, 0);
            }

            var normal = new Vector3((float)upNorm.X, (float)upNorm.Y, (float)upNorm.Z);
            var material = rocketExp.CollisionMaterial;

            BridgeDiagnosticsLogger.Info(
                "Explosions",
                $"DirectExplosionEffect ({reason}) at ({explosionPos.X:0.0},{explosionPos.Y:0.0},{explosionPos.Z:0.0}).");

            var serverTimer = Se2WorldContextScanner.TryFindComponent<TimerSessionComponent>(serverSession);
            if (serverTimer is not null)
            {
                serverTimer.InvokeOnce(
                    TimeSpan.Zero,
                    () =>
                    {
                        try
                        {
                            if (!serverSession.IsUnloading)
                            {
                                effectsComp.CreateExplosionEffect(
                                    explosionPos,
                                    normal,
                                    material,
                                    material,
                                    rocketExp,
                                    useExtendedLightRadius: false);
                            }
                        }
                        catch
                        {
                        }
                    },
                    Keen.VRage.Core.Game.GameSystems.GameTimes.TimeSource.GameTime);
            }
            else
            {
                effectsComp.CreateExplosionEffect(
                    explosionPos,
                    normal,
                    material,
                    material,
                    rocketExp,
                    useExtendedLightRadius: false);
            }

            return true;
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("GrenadeSupport", $"DirectExplosionEffect ({reason}) failed.", ex);
            return false;
        }
    }

    private static Entity? ResolveProjectileSourceEntity(
        Session serverSession,
        Entity? preferredSource,
        Vector3D impactPos,
        Vector3D? playerPos = null,
        Entity? fallbackGridEntity = null)
    {
        if (Se2DefinitionHelper.IsEntityActive(preferredSource) &&
            Se2WorldContextScanner.TryReadWorldTransform(preferredSource!, out _))
        {
            return preferredSource;
        }

        // When no specific NPC thrower is provided (manual/surround test), prefer the local server player character
        // first so the relative offset lever arm stays short (~10-40 m) rather than referencing a distant NPC.
        var fallbackChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, playerPos)
                           ?? Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, clientPlayerPosition: null);
        if (Se2DefinitionHelper.IsEntityActive(fallbackChar) &&
            Se2WorldContextScanner.TryReadWorldTransform(fallbackChar!, out _))
        {
            return fallbackChar;
        }

        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        if (identities is not null)
        {
            Entity? nearest = null;
            var bestDist = double.PositiveInfinity;
            foreach (var life in Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities))
            {
                if (life.Entity is not { } e || !Se2WorldContextScanner.TryReadWorldTransform(e, out var wt)) continue;
                var d = Se2DefinitionHelper.DistanceBetween(impactPos, wt.Position);
                if (d < bestDist)
                {
                    bestDist = d;
                    nearest = e;
                }
            }

            if (nearest is not null)
            {
                return nearest;
            }
        }

        // If the player is seated inside a vehicle/cockpit whose character transform is parented, use the piloted server grid
        // or any active server entity with a valid WorldTransform so manual & surround explosion tests always work.
        if (Se2DefinitionHelper.IsEntityInServerScene(serverSession, fallbackGridEntity) &&
            Se2WorldContextScanner.TryReadWorldTransform(fallbackGridEntity!, out _))
        {
            return fallbackGridEntity;
        }

        foreach (var entity in Se2WorldContextScanner.SafeEnumerateEntities(serverSession.Entities))
        {
            if (Se2DefinitionHelper.IsEntityActive(entity) &&
                Se2WorldContextScanner.TryReadWorldTransform(entity, out _))
            {
                return entity;
            }
        }

        return null;
    }

    private Vector3D ResolveSafeExplosionImpactPoint(
        Session serverSession,
        CombatDirectorProfile profile,
        Se2WorldContextScanner.PlayerContextInfo player,
        Vector3D playerPos,
        Vector3D localUp,
        Vector3D fwd,
        Vector3D right,
        double minDist,
        double maxDist,
        Random rng)
    {
        var dist = minDist + (rng.NextDouble() * Math.Max(0.5, maxDist - minDist));
        if (TryResolveGridSafeImpactPoint(serverSession, profile, player, playerPos, localUp, fwd, right, dist, rng, out var safePos, preferForwardArc: true))
        {
            return safePos;
        }

        var fallback = playerPos + (fwd * dist);
        return Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, fallback, playerPos, localUp, 60.0, out var snapped)
            ? snapped
            : fallback;
    }

    private bool TryResolveGridSafeImpactPoint(
        Session serverSession,
        CombatDirectorProfile profile,
        Se2WorldContextScanner.PlayerContextInfo player,
        Vector3D playerPos,
        Vector3D localUp,
        Vector3D fwd,
        Vector3D right,
        double baseScatterMeters,
        Random rng,
        out Vector3D resolvedImpactPos,
        bool preferForwardArc = false)
    {
        var structuralAttackEnabled = profile.Npc.TargetPriorities.AttackPlayerBuildings ||
                                      profile.Npc.TargetPriorities.AttackPlayerVehicles;
        var protectGrids = _settings.ProtectPlayerGridsFromSimulatedGrenades && !structuralAttackEnabled;
        var coreScene = protectGrids ? Se2WorldContextScanner.TryResolveGameCoreScene() : null;
        var ownership = protectGrids ? Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession) : null;

        var startAngle = preferForwardArc
            ? ((rng.NextDouble() - 0.5) * 1.1)
            : (rng.NextDouble() * 2.0 * Math.PI);

        for (var attempt = 0; attempt < 14; attempt++)
        {
            var angle = startAngle + (attempt * (Math.PI / 6.0));
            var dist = attempt < 4 ? baseScatterMeters : Math.Min(34.0, Math.Max(baseScatterMeters, 15.0 + (attempt * 1.6)));
            var candidate = playerPos + (fwd * (Math.Cos(angle) * dist)) + (right * (Math.Sin(angle) * dist));
            var snappedPos = Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, candidate, playerPos, localUp, 45.0, out var snapped)
                ? snapped
                : candidate;

            if (!protectGrids)
            {
                resolvedImpactPos = snappedPos;
                return true;
            }

            var grids = Se2WorldContextScanner.CollectWorldGridCandidates(coreScene, serverSession, snappedPos, ownership, player.LocalOwnerId);
            var tooCloseToOwnedGrid = false;
            foreach (var g in grids)
            {
                if (g.IsOwnedByLocalPlayer && (g.DistanceMeters ?? double.PositiveInfinity) <= 13.5)
                {
                    tooCloseToOwnedGrid = true;
                    break;
                }
            }

            if (!tooCloseToOwnedGrid)
            {
                resolvedImpactPos = snappedPos;
                return true;
            }
        }

        resolvedImpactPos = default;
        return false;
    }

    private bool TryLaunchArcingBattlefieldFrag(
        Session serverSession,
        Vector3D playerPos,
        Vector3D impactPos,
        Vector3D localUp,
        Vector3D fallbackFwd,
        Vector3D? sourcePos,
        Random rng)
    {
        // Spawn the armed grenade along an unobstructed ballistic trajectory into impactPos (~6.5 m back toward thrower, ~7.5 m up)
        // so trees/hills 60 m away never swallow the throw before it reaches the firefight around the player.
        var incomingDir = sourcePos.HasValue
            ? (impactPos - sourcePos.Value)
            : (impactPos - playerPos);
        var planarIncoming = incomingDir - (localUp * Vector3D.Dot(incomingDir, localUp));
        if (planarIncoming.Normalize() < 1e-4)
        {
            planarIncoming = fallbackFwd;
        }

        var spawnPos = impactPos - (planarIncoming * 6.5) + (localUp * 7.5);
        var flightTime = 1.05;
        var gravitySession = Se2WorldContextScanner.TryFindComponent<Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Gravity.GravitySessionComponent>(serverSession);
        var gravAccel = 9.81;
        if (gravitySession is not null)
        {
            try
            {
                var gSum = gravitySession.GetGravityAtPoint(default, impactPos).GravitySum;
                var gLen = gSum.Length();
                if (gLen > 0.2f) gravAccel = gLen;
            }
            catch
            {
            }
        }

        // Solve v0 so p(t) = spawnPos + v0*t - 0.5*g*localUp*t^2 lands right on impactPos + 0.35m, then detonates ~0.25s later!
        var targetLanding = impactPos + (localUp * 0.35);
        var displacement = targetLanding - spawnPos;
        var launchVec = (displacement / flightTime) + (localUp * (0.5 * gravAccel * flightTime));
        var launchVel = new Vector3((float)launchVec.X, (float)launchVec.Y, (float)launchVec.Z);
        var desiredFuse = Math.Clamp(flightTime + 0.22 + (rng.NextDouble() * 0.18), 1.15, 1.65);

        return TrySpawnNativeThrownGrenade(
            serverSession,
            spawnPos,
            targetLanding,
            localUp,
            launchVel,
            Se2DefinitionHelper.VanillaGuids.FragGrenadeItemServer,
            TimeSpan.FromSeconds(desiredFuse),
            "CD_BattlefieldFrag");
    }

    private static bool IsPlayerHighAirborne(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Vector3D playerPos)
    {
        var serverPlayerChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, playerPos);
        if (serverPlayerChar is null) return false;

        var charPhys = Se2DefinitionHelper.FindComponentOnEntity<CharacterPhysicsComponent>(serverPlayerChar);
        if (charPhys is null || !charPhys.Data.TryGet<CharacterPhysicsState>(out var physState))
        {
            return false;
        }

        if (physState.Supported && physState.State != CharacterState.Floating)
        {
            return false;
        }

        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, playerPos, player);
        if (Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, playerPos, playerPos, localUp, 150.0, out var groundPos))
        {
            var agl = Vector3D.Dot(playerPos - groundPos, localUp);
            return agl > 8.0;
        }

        return physState.State == CharacterState.Floating;
    }

    private void ApplyRocketExplosionProfileBaseline(DefinitionManager? dm, bool forceRestore)
    {
        if (dm is null) return;

        if (_nativeGrenadesDetected &&
            Se2DefinitionHelper.TryGetDef<ExplosionDefinition>(dm, Se2DefinitionHelper.VanillaGuids.JetpackExplosion) is { } jetpackExp)
        {
            var jetHardness = _settings.DisableJetpackExplosionVoxelDamage
                ? 0
                : (_settings.DisableVoxelCraterDamage ? 0 : Math.Clamp(_settings.MaxRocketVoxelHardness, 0, 10));
            if (forceRestore || jetHardness != 10)
            {
                _snapshots.SnapshotAndSet(jetpackExp, nameof(ExplosionDefinition.MaximumVoxelHardnessAffected), jetHardness);
            }
        }

        var scale = Math.Clamp(_settings.ExplosionRadiusScale, 0.10, 1.50);
        var disableVoxel = _settings.DisableVoxelCraterDamage;
        var maxHardness = disableVoxel ? 0 : Math.Clamp(_settings.MaxRocketVoxelHardness, 0, 10);
        var needsMutation = forceRestore || Math.Abs(scale - 1.0) > 0.005 || disableVoxel || maxHardness != 10;
        if (!needsMutation) return;

        ApplyRocketAndExplosionValues(dm, overrideRadiusMeters: null, radiusScale: scale, maxVoxelHardness: maxHardness, damageMultiplier: 1.0f);
    }

    private void ApplyNativeGrenadeDefinitions(DefinitionManager? dm, GrenadeSettings settings, Random rng)
    {
        if (dm is null || !_nativeGrenadesDetected)
        {
            return;
        }

        var fuseSec = Math.Clamp(settings.GrenadeFuseSeconds.Resolve(rng), 0.25, 12.0);
        var freqSec = Math.Clamp(settings.GrenadeFrequencySeconds.Resolve(rng), 2.0, 120.0);
        var damageMult = (float)Math.Clamp(settings.GrenadeDamageMultiplier.Resolve(rng), 0.05, 5.0);
        var radiusScale = Math.Clamp(settings.SimulatedGrenadeExplosionRadiusMeters, 0.5, 4.0) / 1.5;
        var disableVoxel = settings.DisableVoxelCraterDamage || settings.DisableGrenadeVoxelDamage;
        var maxHardness = disableVoxel ? 0 : Math.Clamp(settings.GrenadeMaxVoxelHardness, 0, 10);

        if (Se2DefinitionHelper.TryGetDef<ThrowableFuseDefinition>(dm, Se2DefinitionHelper.VanillaGuids.FragGrenadeFuseDef) is { } fragFuse)
        {
            _snapshots.SnapshotAndSet(fragFuse, nameof(ThrowableFuseDefinition.Fuse), TimeSpan.FromSeconds(fuseSec));
        }

        if (Se2DefinitionHelper.TryGetDef<ThrowableFuseDefinition>(dm, Se2DefinitionHelper.VanillaGuids.FlashGrenadeFuseDef) is { } flashFuse)
        {
            var flashSec = Math.Clamp(fuseSec * (2.0 / 3.0), 0.25, 8.0);
            _snapshots.SnapshotAndSet(flashFuse, nameof(ThrowableFuseDefinition.Fuse), TimeSpan.FromSeconds(flashSec));
        }

        if (Se2DefinitionHelper.TryGetDef<ThrowableToolDefinition>(dm, Se2DefinitionHelper.VanillaGuids.FragGrenadeToolDef) is { } fragTool)
        {
            var cdSec = Math.Clamp(freqSec * 0.45, 0.5, 8.0);
            _snapshots.SnapshotAndSet(fragTool, nameof(ThrowableToolDefinition.ThrowCooldown), TimeSpan.FromSeconds(cdSec));
        }

        if (Se2DefinitionHelper.TryGetDef<ExplosionDefinition>(dm, Se2DefinitionHelper.VanillaGuids.FragGrenadeExplosionDef) is { } fragExp)
        {
            var origRad = _snapshots.GetOriginalOrCurrent<float>(fragExp, nameof(ExplosionDefinition.ExplosionRadius));
            var origBlast = _snapshots.GetOriginalOrCurrent<float>(fragExp, nameof(ExplosionDefinition.BlastWaveCoefficient));
            var origDmg = _snapshots.GetOriginalOrCurrent<DictionaryReader<DamageTypeDefinition, float>>(fragExp, nameof(ExplosionDefinition.DamageTypeToDamage));

            _snapshots.SnapshotAndSet(fragExp, nameof(ExplosionDefinition.ExplosionRadius), Math.Max(0.5f, origRad * (float)radiusScale));
            _snapshots.SnapshotAndSet(fragExp, nameof(ExplosionDefinition.BlastWaveCoefficient), Math.Max(0.1f, origBlast * (float)radiusScale));
            _snapshots.SnapshotAndSet(fragExp, nameof(ExplosionDefinition.MaximumVoxelHardnessAffected), maxHardness);

            if (Math.Abs(damageMult - 1.0f) > 0.005f)
            {
                var scaled = new Dictionary<DamageTypeDefinition, float>();
                foreach (var kv in origDmg) scaled[kv.Key] = kv.Value * damageMult;
                _snapshots.SnapshotAndSet(fragExp, nameof(ExplosionDefinition.DamageTypeToDamage), new DictionaryReader<DamageTypeDefinition, float>(scaled));
            }
            else
            {
                _snapshots.SnapshotAndSet(fragExp, nameof(ExplosionDefinition.DamageTypeToDamage), origDmg);
            }
        }

        if (Se2DefinitionHelper.TryGetDef<ThrowableShrapnelDefinition>(dm, Se2DefinitionHelper.VanillaGuids.FragGrenadeShrapnelDef) is { } shrapnel)
        {
            var origCount = _snapshots.GetOriginalOrCurrent<int>(shrapnel, nameof(ThrowableShrapnelDefinition.FragmentCount));
            var targetCount = Math.Clamp((int)Math.Round(origCount * Math.Clamp(damageMult, 0.25f, 2.5f)), 8, 96);
            _snapshots.SnapshotAndSet(shrapnel, nameof(ThrowableShrapnelDefinition.FragmentCount), targetCount);
        }

        if (Se2DefinitionHelper.TryGetDef<ThrowableFlashDefinition>(dm, Se2DefinitionHelper.VanillaGuids.FlashGrenadeFlashDef) is { } flashDef)
        {
            var flashRadScale = (float)Math.Clamp(settings.FlashbangRadiusMeters.Resolve(rng) / 8.0, 0.35, 4.0);
            var flashDurScale = Math.Clamp(settings.FlashbangDurationSeconds.Resolve(rng) / 3.0, 0.25, 4.0);

            var origBlindFull = _snapshots.GetOriginalOrCurrent<float>(flashDef, nameof(ThrowableFlashDefinition.BlindFullRange));
            var origBlindMax = _snapshots.GetOriginalOrCurrent<float>(flashDef, nameof(ThrowableFlashDefinition.BlindMaxRange));
            var origDeafFull = _snapshots.GetOriginalOrCurrent<float>(flashDef, nameof(ThrowableFlashDefinition.DeafFullRange));
            var origDeafMax = _snapshots.GetOriginalOrCurrent<float>(flashDef, nameof(ThrowableFlashDefinition.DeafMaxRange));
            var origHold = _snapshots.GetOriginalOrCurrent<TimeSpan>(flashDef, nameof(ThrowableFlashDefinition.BlindHold));
            var origFade = _snapshots.GetOriginalOrCurrent<TimeSpan>(flashDef, nameof(ThrowableFlashDefinition.BlindFade));

            _snapshots.SnapshotAndSet(flashDef, nameof(ThrowableFlashDefinition.BlindFullRange), Math.Clamp(origBlindFull * flashRadScale, 2f, 45f));
            _snapshots.SnapshotAndSet(flashDef, nameof(ThrowableFlashDefinition.BlindMaxRange), Math.Clamp(origBlindMax * flashRadScale, 6f, 80f));
            _snapshots.SnapshotAndSet(flashDef, nameof(ThrowableFlashDefinition.DeafFullRange), Math.Clamp(origDeafFull * flashRadScale, 2f, 50f));
            _snapshots.SnapshotAndSet(flashDef, nameof(ThrowableFlashDefinition.DeafMaxRange), Math.Clamp(origDeafMax * flashRadScale, 8f, 90f));
            _snapshots.SnapshotAndSet(flashDef, nameof(ThrowableFlashDefinition.BlindHold), TimeSpan.FromSeconds(Math.Clamp(origHold.TotalSeconds * flashDurScale, 0.4, 15.0)));
            _snapshots.SnapshotAndSet(flashDef, nameof(ThrowableFlashDefinition.BlindFade), TimeSpan.FromSeconds(Math.Clamp(origFade.TotalSeconds * flashDurScale, 0.5, 18.0)));
        }

        if (Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.GrenadeThrowWardenSubtreeBt) is { } wardenBt &&
            wardenBt.Root is not null)
        {
            var effectiveGateSec = settings.EnableNpcGrenades ? (float)freqSec : 3600f;
            WalkBehaviorTreeNodes(wardenBt.Root, cur =>
            {
                if (cur is WaitNodeObjectBuilder waitNode &&
                    (waitNode.Id == GrenadeWardenThrowGateWaitNodeId ||
                     Math.Abs(_snapshots.GetOriginalOrCurrent<float>(waitNode, nameof(WaitNodeObjectBuilder.Duration)) - 25f) < 0.25f))
                {
                    _snapshots.SnapshotAndSet(waitNode, nameof(WaitNodeObjectBuilder.Duration), effectiveGateSec);
                }
            });
        }

        SetThrowAtTargetOrdnance(dm, useFlashbang: settings.EnableNpcGrenades && settings.EnableNpcNativeFlashbangs && settings.NpcNativeFlashbangSharePercent >= 99.0);
        _nativeThrowerCurrentlyFlashbang = settings.EnableNpcGrenades && settings.EnableNpcNativeFlashbangs && settings.NpcNativeFlashbangSharePercent >= 99.0;
    }

    private void MaybeUpdateNativeThrowerOrdanceMix(Session serverSession, Random rng)
    {
        if (!_settings.EnableNpcGrenades || !_settings.EnableNpcNativeFlashbangs)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (now < _nextNativeThrowTypeRollUtc) return;
        _nextNativeThrowTypeRollUtc = now.AddSeconds(12.0);

        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return;

        var rollFlash = (rng.NextDouble() * 100.0) < Math.Clamp(_settings.NpcNativeFlashbangSharePercent, 0.0, 100.0);
        if (rollFlash == _nativeThrowerCurrentlyFlashbang) return;

        _nativeThrowerCurrentlyFlashbang = rollFlash;
        if (SetThrowAtTargetOrdnance(dm, rollFlash) &&
            Keen.VRage.Core.EngineComponents.EngineComponent.TryGet<Keen.VRage.Core.EngineComponents.DefinitionHotReloadManagerComponent>() is not null)
        {
            Se2WorldContextScanner.TryFindComponent<BehaviorTreeSessionComponent>(serverSession)?.ReloadTrees();
        }
    }

    private bool SetThrowAtTargetOrdnance(DefinitionManager dm, bool useFlashbang)
    {
        var throwBt = Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.GrenadeThrowSubtreeBt);
        var fragServer = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.FragGrenadeServer);
        var flashServer = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.FlashGrenadeServer);
        var desired = useFlashbang ? (flashServer ?? fragServer) : fragServer;
        if (throwBt?.Root is null || desired is null) return false;

        var changed = false;
        WalkBehaviorTreeNodes(throwBt.Root, cur =>
        {
            if (cur is ThrowAtTargetNodeObjectBuilder throwNode && !ReferenceEquals(throwNode.Throwable, desired))
            {
                _snapshots.SnapshotAndSet(throwNode, nameof(ThrowAtTargetNodeObjectBuilder.Throwable), desired);
                changed = true;
            }
        });

        return changed;
    }

    private static void WalkBehaviorTreeNodes(BehaviorTreeNodeObjectBuilder? root, Action<BehaviorTreeNodeObjectBuilder> visit)
    {
        if (root is null) return;
        var stack = new Stack<BehaviorTreeNodeObjectBuilder>();
        stack.Push(root);
        var visited = new HashSet<BehaviorTreeNodeObjectBuilder>(ReferenceEqualityComparer.Instance);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (!visited.Add(cur)) continue;
            visit(cur);

            if (cur is BehaviorTreeBranchNodeObjectBuilder branch && branch.Children is not null)
            {
                for (var i = branch.Children.Count - 1; i >= 0; i--)
                {
                    if (branch.Children[i] is { } child)
                    {
                        stack.Push(child);
                    }
                }
            }
        }
    }

    private bool TrySpawnNativeThrownGrenade(
        Session serverSession,
        Vector3D spawnPos,
        Vector3D targetPos,
        Vector3D localUp,
        Vector3 launchVelocity,
        Guid itemPrefabGuid,
        TimeSpan desiredDelay,
        string debugName)
    {
        try
        {
            var dm = Singleton<DefinitionManager>.Instance;
            var spawner = Se2WorldContextScanner.TryFindComponent<SimpleEntitySpawnerSessionComponent>(serverSession);
            var prefabDef = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, itemPrefabGuid);
            if (dm is null || spawner is null || prefabDef is null)
            {
                return false;
            }

            var ob = prefabDef.Get().DeepClone();
            var wt = Se2DefinitionHelper.CreateOrientedTransform(spawnPos, targetPos, localUp);
            var gameTime = Se2WorldContextScanner.TryFindComponent<GameTimeSessionComponent>(serverSession);
            var serverTimer = Se2WorldContextScanner.TryFindComponent<TimerSessionComponent>(serverSession);

            var fuseDefGuid = itemPrefabGuid == Se2DefinitionHelper.VanillaGuids.FlashGrenadeItemServer
                ? Se2DefinitionHelper.VanillaGuids.FlashGrenadeFuseDef
                : Se2DefinitionHelper.VanillaGuids.FragGrenadeFuseDef;
            var actualDefFuse = Se2DefinitionHelper.TryGetDef<ThrowableFuseDefinition>(dm, fuseDefGuid)?.Fuse
                ?? TimeSpan.FromSeconds(3.0);
            var clampedDelay = desiredDelay <= actualDefFuse ? desiredDelay : actualDefFuse;

            void SpawnOnServerThread()
            {
                try
                {
                    if (serverSession.IsUnloading) return;

                    var nowGame = gameTime?.CurrentGameTime ?? DateTime.UtcNow;
                    var releaseTime = nowGame - (actualDefFuse - clampedDelay);

                    foreach (var obj in ob.ObjectBuilders.Values)
                    {
                        if (obj is IHasWorldTransform wtOb)
                        {
                            wtOb.WorldTransform = wt;
                        }
                        else if (obj is RigidBodyComponentObjectBuilder rbOb)
                        {
                            rbOb.LinearVelocity = launchVelocity;
                            rbOb.AngularVelocity = new Vector3(2.4f, 4.2f, 1.9f);
                        }
                        else if (obj is ThrowableFuseComponentObjectBuilder fuseOb)
                        {
                            fuseOb.ReleaseTime = releaseTime;
                        }
                    }

                    ob.DebugName = debugName;

                    // Spawn strictly on the server simulation thread so ThrowableFuseComponent.OnAddedToScene()
                    // owns PickupBlocked and its internal TimerSessionComponent fuse timer without cross-thread races.
                    var entity = spawner.SpawnEntity(ob, default);
                    if (entity is not null &&
                        Se2DefinitionHelper.FindComponentOnEntity<FloatingObjectComponent>(entity) is { } fl)
                    {
                        fl.PickupBlocked = true;
                    }
                }
                catch (Exception ex)
                {
                    BridgeDiagnosticsLogger.Warn("GrenadeSupport", "Failed to spawn native SE2 4.1.1 throwable on server thread.", ex);
                }
            }

            if (serverTimer is not null)
            {
                serverTimer.InvokeOnce(TimeSpan.Zero, SpawnOnServerThread, Keen.VRage.Core.Game.GameSystems.GameTimes.TimeSource.GameTime);
                return true;
            }

            SpawnOnServerThread();
            return true;
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("GrenadeSupport", "Failed to spawn native SE2 4.1.1 throwable.", ex);
            return false;
        }
    }

    private int ApplyFlashbangBlindFallback(Session serverSession, Vector3D explosionPos, double radiusMeters, double durationSeconds)
    {
        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        if (perception is null || identities is null) return 0;

        var blinded = 0;
        var blindUntil = DateTime.UtcNow.AddSeconds(Math.Clamp(durationSeconds, 0.5, 15.0));
        foreach (var life in Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities))
        {
            var e = life.Entity;
            if (e is null || !Se2WorldContextScanner.TryReadWorldTransform(e, out var wt)) continue;
            if (Se2DefinitionHelper.DistanceBetween(wt.Position, explosionPos) > radiusMeters) continue;

            _blindedUntilUtc[e] = blindUntil;
            _npcPatcher.SetTemporaryPerceptionOverride(e, FlashbangOverrideReason, 2.0f, 8.0f, serverSession);
            if (blinded == 0)
            {
                SpatialGrenadeBarkRequested?.Invoke(wt, true);
            }

            blinded++;
        }

        return blinded;
    }

    private void ApplyTemporaryGrenadeExplosionOverride(
        DefinitionManager dm,
        bool forceZeroVoxelCraters = false,
        bool forceZeroDamage = false)
    {
        var grenadeRadius = Math.Clamp(Math.Max(2.6, _settings.SimulatedGrenadeExplosionRadiusMeters), 2.6, 4.0);
        var radiusScale = grenadeRadius / 3.0;
        var disableVoxel = forceZeroVoxelCraters || _settings.DisableVoxelCraterDamage || _settings.DisableGrenadeVoxelDamage;
        var maxHardness = disableVoxel ? 0 : Math.Clamp(_settings.GrenadeMaxVoxelHardness, 0, 10);
        var damageMult = forceZeroDamage
            ? 0.0f
            : (float)Math.Clamp(_settings.GrenadeDamageMultiplier.Resolve(Random.Shared), 0.0, 4.0);

        ApplyRocketAndExplosionValues(dm, overrideRadiusMeters: (float)grenadeRadius, radiusScale: radiusScale, maxVoxelHardness: maxHardness, damageMultiplier: damageMult);
    }

    private void ApplyRocketAndExplosionValues(
        DefinitionManager dm,
        float? overrideRadiusMeters,
        double radiusScale,
        int maxVoxelHardness,
        float damageMultiplier)
    {
        var expDef = Se2DefinitionHelper.TryGetDef<ExplosionDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RocketExplosion);
        if (expDef is not null)
        {
            var origRadius = _snapshots.GetOriginalOrCurrent<float>(expDef, nameof(ExplosionDefinition.ExplosionRadius));
            var origBlast = _snapshots.GetOriginalOrCurrent<float>(expDef, nameof(ExplosionDefinition.BlastWaveCoefficient));
            var origDamage = _snapshots.GetOriginalOrCurrent<DictionaryReader<DamageTypeDefinition, float>>(expDef, nameof(ExplosionDefinition.DamageTypeToDamage));

            var targetRadius = overrideRadiusMeters ?? Math.Max(0.25f, origRadius * (float)radiusScale);
            _snapshots.SnapshotAndSet(expDef, nameof(ExplosionDefinition.ExplosionRadius), targetRadius);
            _snapshots.SnapshotAndSet(
                expDef,
                nameof(ExplosionDefinition.BlastWaveCoefficient),
                damageMultiplier <= 0.0001f ? 0.0f : Math.Max(0.1f, origBlast * (float)radiusScale));
            _snapshots.SnapshotAndSet(expDef, nameof(ExplosionDefinition.MaximumVoxelHardnessAffected), maxVoxelHardness);

            if (Math.Abs(damageMultiplier - 1f) > 0.005f)
            {
                var scaledDamage = new Dictionary<DamageTypeDefinition, float>();
                foreach (var kvp in origDamage)
                {
                    scaledDamage[kvp.Key] = kvp.Value * damageMultiplier;
                }

                _snapshots.SnapshotAndSet(
                    expDef,
                    nameof(ExplosionDefinition.DamageTypeToDamage),
                    new DictionaryReader<DamageTypeDefinition, float>(scaledDamage));
            }
            else
            {
                _snapshots.SnapshotAndSet(expDef, nameof(ExplosionDefinition.DamageTypeToDamage), origDamage);
            }
        }

        var rocketProj = Se2DefinitionHelper.TryGetDef<ProjectileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ProjectileRocketLauncher);
        if (rocketProj is not null)
        {
            var origArea = _snapshots.GetOriginalOrCurrent<float>(rocketProj, nameof(ProjectileDefinition.AreaEffectsRadius));
            var origDeform = _snapshots.GetOriginalOrCurrent<float>(rocketProj, nameof(ProjectileDefinition.DeformationCoefficient));

            // SE2 VoxelHitReceiverComponent.TryReceiveProjectileHit returns early WITHOUT reducing projectileIntegrity
            // whenever ProjectileDefinition.MaximumVoxelHardnessAffected == 0, causing rockets to phase straight through
            // planet terrain without ever calling ExplodeProjectile. For zero-crater mode (maxVoxelHardness <= 0),
            // keep ProjectileDefinition.MaximumVoxelHardnessAffected = 1 and set AreaEffectsRadius = 0f:
            // VoxelHitReceiverComponent.ApplyDamage(radius <= 0f) skips OperationCutOut (0 voxel damage) and returns 1.0f,
            // dealing BaseVoxelDamageToProjectiles (50) > Integrity (15) so the rocket detonates cleanly on impact while
            // ExplosionDefinition.MaximumVoxelHardnessAffected = 0 skips explosion voxel cratering.
            var zeroCraterMode = maxVoxelHardness <= 0;
            var projectileAreaRadius = zeroCraterMode ? 0.0f : Math.Max(0.25f, origArea * (float)radiusScale);
            var projectileMaxHardness = zeroCraterMode ? 1 : Math.Clamp(maxVoxelHardness, 1, 8);

            _snapshots.SnapshotAndSet(rocketProj, nameof(ProjectileDefinition.AreaEffectsRadius), projectileAreaRadius);
            _snapshots.SnapshotAndSet(rocketProj, nameof(ProjectileDefinition.DeformationCoefficient), Math.Max(1f, origDeform * (float)radiusScale));
            _snapshots.SnapshotAndSet(rocketProj, nameof(ProjectileDefinition.MaximumVoxelHardnessAffected), projectileMaxHardness);
        }
    }

    private void PruneInactiveNpcGrenadeState(bool clearAll)
    {
        if (clearAll)
        {
            _remainingGrenadesByNpc.Clear();
            _lastGrenadeThrowByNpcUtc.Clear();
            return;
        }

        if (_remainingGrenadesByNpc.Count > 0)
        {
            var stale = new List<Entity>();
            foreach (var entity in _remainingGrenadesByNpc.Keys)
            {
                if (!Se2DefinitionHelper.IsEntityActive(entity))
                {
                    stale.Add(entity);
                }
            }

            foreach (var entity in stale)
            {
                _remainingGrenadesByNpc.Remove(entity);
                _lastGrenadeThrowByNpcUtc.Remove(entity);
            }
        }
    }

    private void ClearExpiredOrAll(Session? serverSession, bool clearAll)
    {
        PruneInactiveNpcGrenadeState(clearAll);
        if (_blindedUntilUtc.Count == 0) return;

        var now = DateTime.UtcNow;
        var perception = serverSession is not null
            ? Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession)
            : null;
        var toRemove = new List<Entity>();

        foreach (var (entity, expiresAt) in _blindedUntilUtc)
        {
            if (clearAll || !Se2DefinitionHelper.IsEntityActive(entity) || now >= expiresAt)
            {
                toRemove.Add(entity);
            }
        }

        foreach (var entity in toRemove)
        {
            _blindedUntilUtc.Remove(entity);

            if (Se2DefinitionHelper.IsEntityActive(entity))
            {
                _npcPatcher.ClearTemporaryPerceptionOverride(entity, FlashbangOverrideReason, serverSession);
                var state = perception?.GetPerceptionState(entity);
                if (state is not null && state.IsFlinching)
                {
                    try
                    {
                        state.IsFlinching = false;
                    }
                    catch
                    {
                    }
                }
            }
        }
    }
}
