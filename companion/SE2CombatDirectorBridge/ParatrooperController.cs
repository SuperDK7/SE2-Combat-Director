namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Text.Json;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.VRage.AI.BehaviorTree.Definitions;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Character;
using Keen.VRage.Physics.Components;
using Keen.VRage.Physics.Data;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Calculations;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Implements Phase 3 airborne paratrooper orbital drops (Decision D6 targets and patterns,
/// planet-height hilltop sampling for <see cref="ParatrooperDropPattern.HighGroundHilltop"/>,
/// controlled 33 ms descent with retro-thruster slowdown &lt;= 15 m AGL, arrival smoke/flare,
/// periodic auto-drops, and <c>spawn-paratroopers</c> action).
/// </summary>
internal sealed class ParatrooperController
{
    private const string ParatrooperDescentHoldFireReason = "paratrooper-descent";
    private const float CruiseDescentSpeedMetersPerSec = 5.4f; // 20% faster than 4.5 m/s
    private const float RetroDescentSpeedMetersPerSec = 2.65f; // 20% faster than 2.2 m/s
    private static readonly TimeSpan DescentTickInterval = TimeSpan.FromMilliseconds(33);
    private const double InitialAutoDropDelaySeconds = 15.0;
    private const double AutoDropCooldownSeconds = 150.0;
    private const double MaxDescentDurationSeconds = 55.0;
    private const double ZeroGravityInsertionBrakeSeconds = 1.25;
    private const float ZeroGravityInsertionGlideSpeedMps = 4.2f;

    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly SmokeAndWeatherDirector _smokeAndWeather;
    private readonly Func<Action, TimeSpan, bool> _tryEnqueueDelayed;
    private readonly List<ActiveParatrooper> _activeDrops = new();

    private ParatrooperSettings _settings = new();
    private DateTime? _nextAutoDropAtUtc;
    private bool _descentLoopScheduled;

    public ParatrooperController(
        NpcDefinitionPatcher npcPatcher,
        SmokeAndWeatherDirector smokeAndWeather,
        Func<Action, TimeSpan, bool> tryEnqueueDelayed)
    {
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
        _smokeAndWeather = smokeAndWeather ?? throw new ArgumentNullException(nameof(smokeAndWeather));
        _tryEnqueueDelayed = tryEnqueueDelayed ?? throw new ArgumentNullException(nameof(tryEnqueueDelayed));
    }

    public int ActiveParatroopersCount
    {
        get
        {
            PruneInvalidDrops();
            return _activeDrops.Count;
        }
    }

    public event Action<string>? ParatrooperCueRaised;

    public void Apply(ParatrooperSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;

        if (!settings.Enabled)
        {
            _nextAutoDropAtUtc = null;
            return;
        }

        _nextAutoDropAtUtc ??= DateTime.UtcNow.AddSeconds(InitialAutoDropDelaySeconds);
    }

    public void ProcessRuntimeTick(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Random rng)
    {
        PruneInvalidDrops();

        if (!_settings.Enabled ||
            serverSession is null ||
            serverSession.IsUnloading ||
            !player.PlayerPosition.HasValue)
        {
            return;
        }

        var now = DateTime.UtcNow;
        _nextAutoDropAtUtc ??= now.AddSeconds(InitialAutoDropDelaySeconds);
        if (now < _nextAutoDropAtUtc.Value)
        {
            return;
        }

        var cap = Math.Clamp(profile.Safety.MaxActivePluginNpcs, BridgeProtocolConstants.MinActiveNpcCap, BridgeProtocolConstants.MaxActiveNpcCap);
        if (_activeDrops.Count > 0 || _npcPatcher.ActiveAndQueuedPluginNpcCount >= cap - 1)
        {
            return;
        }

        SpawnParatroopersInternal(
            serverSession,
            clientSession,
            player,
            profile,
            overrideCount: null,
            overrideTarget: null,
            overridePattern: null,
            overrideDropHeight: null,
            overrideMinRadius: null,
            overrideMaxRadius: null,
            rng);

        _nextAutoDropAtUtc = DateTime.UtcNow.AddSeconds(AutoDropCooldownSeconds);
    }

    public (bool Ok, string Message, int EnqueuedCount) SpawnParatroopersNow(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        JsonElement? parameters,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot drop paratroopers: no active server session or player position.", 0);
        }

        var count = Se2DefinitionHelper.TryReadInt(parameters, "count");
        var target = Se2DefinitionHelper.TryReadEnum<ParatrooperDropTarget>(parameters, "target");
        var pattern = Se2DefinitionHelper.TryReadEnum<ParatrooperDropPattern>(parameters, "pattern");
        var dropHeight = Se2DefinitionHelper.TryReadDouble(parameters, "dropHeight");
        var minRadius = Se2DefinitionHelper.TryReadDouble(parameters, "minRadiusMeters");
        var maxRadius = Se2DefinitionHelper.TryReadDouble(parameters, "maxRadiusMeters");

        var (enqueued, planned, resolvedPattern, targetLabel) = SpawnParatroopersInternal(
            serverSession,
            clientSession,
            player,
            profile,
            count,
            target,
            pattern,
            dropHeight,
            minRadius,
            maxRadius,
            rng);

        if (_settings.Enabled)
        {
            _nextAutoDropAtUtc = DateTime.UtcNow.AddSeconds(AutoDropCooldownSeconds);
        }

        return (
            enqueued > 0,
            enqueued > 0
                ? $"Dropped {enqueued}/{planned} paratrooper(s) [{resolvedPattern}] on {targetLabel}."
                : "Paratrooper drop blocked: active NPC cap reached.",
            enqueued);
    }

    public void ClearTrackedState()
    {
        _npcPatcher.ClearAllWeaponFireSuppressions(ParatrooperDescentHoldFireReason, null);
        _activeDrops.Clear();
    }

    public void Reset()
    {
        _npcPatcher.ClearAllWeaponFireSuppressions(ParatrooperDescentHoldFireReason, null);
        _activeDrops.Clear();
        _settings = new ParatrooperSettings();
        _nextAutoDropAtUtc = null;
    }

    private (int Enqueued, int Planned, ParatrooperDropPattern ResolvedPattern, string TargetLabel) SpawnParatroopersInternal(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        int? overrideCount,
        ParatrooperDropTarget? overrideTarget,
        ParatrooperDropPattern? overridePattern,
        double? overrideDropHeight,
        double? overrideMinRadius,
        double? overrideMaxRadius,
        Random rng)
    {
        var cap = Math.Clamp(profile.Safety.MaxActivePluginNpcs, BridgeProtocolConstants.MinActiveNpcCap, BridgeProtocolConstants.MaxActiveNpcCap);
        var plannedCount = Math.Clamp(
            overrideCount ?? (int)Math.Round(_settings.SquadSize.Resolve(rng), MidpointRounding.AwayFromZero),
            1,
            cap);
        var targetMode = overrideTarget ?? _settings.DropTarget;
        var rawPattern = overridePattern ?? _settings.DropPattern;
        var resolvedPattern = rawPattern == ParatrooperDropPattern.Randomize
            ? (ParatrooperDropPattern)(1 + rng.Next(5))
            : rawPattern;
        var dropHeight = Math.Clamp(overrideDropHeight ?? _settings.DropHeightMeters.Resolve(rng), 15.0, 200.0);

        var (anchorPos, targetLabel) = ResolveDropAnchor(serverSession, player, profile, targetMode, rng);
        var isZeroGravity = Se2DefinitionHelper.IsZeroOrMicroGravity(serverSession, anchorPos);
        var offsets = overrideMinRadius.HasValue || overrideMaxRadius.HasValue
            ? ComputeVisibleSkyRingOffsets(plannedCount, overrideMinRadius ?? 26.0, overrideMaxRadius ?? 52.0, rng)
            : ResolvePatternOffsetsWithHilltopSampling(serverSession, player, anchorPos, resolvedPattern, plannedCount, rng);

        var anchorUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, anchorPos, player);
        var (anchorFwd, anchorRight) = Se2DefinitionHelper.BuildTangentFrame(anchorUp, player.CameraForward);

        var dm = Singleton<DefinitionManager>.Instance;
        var jetpackShare = Math.Clamp(_settings.JetpackTrooperSharePercent, 0.0, 100.0);
        var jetpackBt = dm is not null
            ? Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.JetpackPatrolAndRestBt)
            : null;
        var boatmanShare = Math.Clamp(profile.Npc.BoatmanRatioPercent.Resolve(rng), 0.0, 100.0);

        var requests = new List<DirectedSpawnRequest>(offsets.Count);
        for (var i = 0; i < offsets.Count; i++)
        {
            var off = offsets[i];
            Vector3D groundPos;
            Vector3D localUp;
            Vector3D airSpawnPos;
            WorldTransform airTransform;

            if (isZeroGravity)
            {
                // In zero-G space there is no planetary ground below; spawn paratroopers in a 3D spherical tactical shell
                // (18-56 m standoff, -10..+22 m elevation) with a brief 1.25 s inward retro-brake rather than a +95 m / 55 s chute drop.
                var spaceOff = CombatDirectorMath.ComputeZeroGravityInsertionOffset(off, i, offsets.Count, rng);
                localUp = anchorUp;
                airSpawnPos = anchorPos +
                              (anchorFwd * spaceOff.ForwardMeters) +
                              (anchorRight * spaceOff.RightMeters) +
                              (localUp * spaceOff.UpMeters);
                groundPos = anchorPos +
                            (anchorFwd * (spaceOff.ForwardMeters * 0.84)) +
                            (anchorRight * (spaceOff.RightMeters * 0.84)) +
                            (localUp * (spaceOff.UpMeters * 0.84));
                airTransform = Se2DefinitionHelper.CreateOrientedTransform(airSpawnPos, anchorPos, localUp);
            }
            else
            {
                var groundTransform = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
                    serverSession,
                    player,
                    anchorPos,
                    anchorPos,
                    off.X,
                    off.Z,
                    heightAboveSurface: 0.25);

                groundPos = groundTransform.Position;
                localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, groundPos, player);
                // Stagger drop altitude slightly across the squad (e.g. 98-114 m) so paratroopers form a visible airborne column.
                var staggeredHeight = dropHeight + ((i % 4) * 4.0) - 4.0;
                airSpawnPos = groundPos + localUp * Math.Max(15.0, staggeredHeight);
                airTransform = Se2DefinitionHelper.CreateOrientedTransform(airSpawnPos, anchorPos, localUp);
            }

            // Always enforce 100% native Jetpack NPC prefabs + JetpackPatrolAndRestBt in zero-G space so paratroopers
            // have full 3D flight capability and never float helplessly as walk-only ground infantry.
            var useNativeJetpack = dm is not null &&
                                   jetpackBt is not null &&
                                   (isZeroGravity || (_settings.UseJetpackAirborneTroopers && (rng.NextDouble() * 100.0) < jetpackShare));
            PrefabDefinition? jetpackPrefab = null;
            if (useNativeJetpack && dm is not null)
            {
                var preferBoatman = boatmanShare > 0.0 && (rng.NextDouble() * 100.0) < boatmanShare;
                jetpackPrefab = _npcPatcher.PickNativeJetpackPrefab(dm, rng, preferBoatman);
            }

            var capturedGround = groundPos;
            var capturedUp = localUp;
            var capturedAnchor = anchorPos;
            var capturedClient = clientSession;
            var capturedServer = serverSession;
            var capturedZeroG = isZeroGravity;

            requests.Add(new DirectedSpawnRequest(
                Transform: airTransform,
                Category: PluginSpawnCategory.Paratrooper,
                DebugName: jetpackPrefab is not null ? $"CD_JetPara_{i + 1}" : $"CD_Para_{i + 1}",
                NpcPrefab: jetpackPrefab,
                BehaviorTree: jetpackPrefab is not null ? jetpackBt : null,
                InitialThreatPosition: null, // Hold fire until touchdown / retro-brake complete.
                OverrideGhostSniperRole: false,
                OnSpawned: entity => RegisterDroppedParatrooper(entity, capturedGround, capturedAnchor, capturedUp, airSpawnPos, capturedZeroG, capturedServer, capturedClient)));
        }

        var enqueued = _npcPatcher.EnqueueDirectedSpawns(requests, serverSession, evictAmbientIfFull: true);
        _npcPatcher.TriggerImmediateDrain(serverSession, player, rng);
        if (enqueued > 0)
        {
            ParatrooperCueRaised?.Invoke("DropPodsAndAirborne");
        }
        return (enqueued, plannedCount, resolvedPattern, targetLabel);
    }

    private (Vector3D AnchorPos, string Label) ResolveDropAnchor(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        ParatrooperDropTarget targetMode,
        Random rng) =>
        Se2DefinitionHelper.ResolveTacticalTargetAnchor(
            serverSession,
            player,
            profile,
            waveTarget: null,
            dropTarget: targetMode,
            cachedBaseGrid: _npcPatcher.ResolvedBaseGrid,
            rng: rng);

    private static IReadOnlyList<HorizontalOffsetMeters> ResolvePatternOffsetsWithHilltopSampling(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Vector3D anchorPos,
        ParatrooperDropPattern resolvedPattern,
        int count,
        Random rng)
    {
        var offsets = CombatDirectorMath.ComputeParatrooperDropOffsets(resolvedPattern, count, rng);
        if (resolvedPattern != ParatrooperDropPattern.HighGroundHilltop || count <= 0)
        {
            return offsets;
        }

        // Evaluate 5 candidate sectors rotated around anchorPos and pick the highest planet terrain ridge.
        var anchorUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, anchorPos, player);
        var (fwd, right) = Se2DefinitionHelper.BuildTangentFrame(anchorUp, player.CameraForward);
        var bestOffsets = offsets;
        var bestElevation = double.NegativeInfinity;

        for (var sector = 0; sector < 5; sector++)
        {
            var candidateOffsets = sector == 0
                ? offsets
                : CombatDirectorMath.ComputeParatrooperDropOffsets(ParatrooperDropPattern.HighGroundHilltop, count, rng);

            var sumElev = 0.0;
            var hitCount = 0;
            foreach (var off in candidateOffsets)
            {
                var pt = anchorPos + fwd * off.X + right * off.Z;
                if (Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, pt, anchorPos, anchorUp, 220.0, out var snapped))
                {
                    sumElev += Vector3D.Dot(snapped - anchorPos, anchorUp);
                    hitCount++;
                }
            }

            if (hitCount > 0)
            {
                var avgElev = sumElev / hitCount;
                if (avgElev > bestElevation)
                {
                    bestElevation = avgElev;
                    bestOffsets = candidateOffsets;
                }
            }
        }

        return bestOffsets;
    }

    private static IReadOnlyList<HorizontalOffsetMeters> ComputeVisibleSkyRingOffsets(
        int count,
        double minRadiusMeters,
        double maxRadiusMeters,
        Random rng)
    {
        var minR = Math.Clamp(minRadiusMeters, 12.0, 120.0);
        var maxR = Math.Clamp(maxRadiusMeters, minR + 4.0, 150.0);
        var points = new List<HorizontalOffsetMeters>(count);
        for (var i = 0; i < count; i++)
        {
            var slice = (2.0 * Math.PI * i) / Math.Max(1, count);
            var angle = slice + ((rng.NextDouble() - 0.5) * 0.35);
            var radius = minR + (rng.NextDouble() * (maxR - minR));
            points.Add(new HorizontalOffsetMeters(Math.Cos(angle) * radius, Math.Sin(angle) * radius));
        }

        return points;
    }

    private void RegisterDroppedParatrooper(
        Entity entity,
        Vector3D groundPos,
        Vector3D combatAnchorPos,
        Vector3D localUp,
        Vector3D airSpawnPos,
        bool isZeroGravityDrop,
        Session? serverSession,
        Session? clientSession)
    {
        var wt = Se2DefinitionHelper.CreateOrientedTransform(groundPos, groundPos + localUp, localUp);
        if (Se2WorldContextScanner.TryReadWorldTransform(entity, out var actualWt))
        {
            wt = actualWt;
        }

        // Suppress weapon firing immediately upon airborne insertion so paratroopers never shoot while descending on jetpacks.
        _npcPatcher.SetWeaponFireSuppressed(entity, ParatrooperDescentHoldFireReason, suppressed: true, serverSession);

        // Clean orbital insertion flash (~100 m up) without lingering black sky smoke clouds.
        if (_settings.SpawnArrivalSmokeAndFlare)
        {
            _smokeAndWeather.SpawnFlashBurst(clientSession, airSpawnPos, wt.Orientation);
        }

        var drop = new ActiveParatrooper(
            entity,
            groundPos,
            combatAnchorPos,
            localUp,
            wt.Orientation,
            clientSession,
            DateTime.UtcNow,
            isZeroGravityDrop);

        _activeDrops.Add(drop);
        ScheduleDescentTickIfNeeded();
    }

    private void ScheduleDescentTickIfNeeded()
    {
        if (_descentLoopScheduled || _activeDrops.Count == 0) return;

        if (_tryEnqueueDelayed(TickDescentOnGameThread, DescentTickInterval))
        {
            _descentLoopScheduled = true;
        }
    }

    private void TickDescentOnGameThread()
    {
        _descentLoopScheduled = false;
        if (_activeDrops.Count == 0) return;

        var now = DateTime.UtcNow;
        var serverSession = Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());

        for (var i = _activeDrops.Count - 1; i >= 0; i--)
        {
            var drop = _activeDrops[i];
            if (!Se2DefinitionHelper.IsEntityActive(drop.Entity) ||
                Se2DefinitionHelper.IsNpcRagdolledOrMalfunctioning(drop.Entity))
            {
                _npcPatcher.SetWeaponFireSuppressed(drop.Entity, ParatrooperDescentHoldFireReason, suppressed: false, serverSession);
                _activeDrops.RemoveAt(i);
                continue;
            }

            var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(drop.Entity);
            if (life is not null && !life.IsAlive)
            {
                _npcPatcher.SetWeaponFireSuppressed(drop.Entity, ParatrooperDescentHoldFireReason, suppressed: false, serverSession);
                _activeDrops.RemoveAt(i);
                continue;
            }

            if (!Se2WorldContextScanner.TryReadWorldTransform(drop.Entity, out var wt))
            {
                _npcPatcher.SetWeaponFireSuppressed(drop.Entity, ParatrooperDescentHoldFireReason, suppressed: false, serverSession);
                _activeDrops.RemoveAt(i);
                continue;
            }

            var charPhys = Se2DefinitionHelper.FindComponentOnEntity<CharacterPhysicsComponent>(drop.Entity);
            RigidBodyComponent? rigidBody = charPhys ?? Se2DefinitionHelper.FindComponentOnEntity<RigidBodyComponent>(drop.Entity);

            if (drop.IsZeroGravityDrop)
            {
                var elapsedSec = (now - drop.SpawnedUtc).TotalSeconds;
                var brakeVec = drop.GroundTarget - wt.Position;
                var brakeDist = brakeVec.Length();
                var spaceInserted = elapsedSec >= ZeroGravityInsertionBrakeSeconds || brakeDist <= 2.2;

                if (!drop.ArrivalSmokeTriggered && _settings.SpawnArrivalSmokeAndFlare && (spaceInserted || elapsedSec >= 0.7))
                {
                    drop.ArrivalSmokeTriggered = true;
                    _smokeAndWeather.SpawnFlashBurst(drop.ClientSession, wt.Position, wt.Orientation);
                }

                if (spaceInserted)
                {
                    _npcPatcher.SetWeaponFireSuppressed(drop.Entity, ParatrooperDescentHoldFireReason, suppressed: false, serverSession);
                    Se2DefinitionHelper.TryWriteInitialThreat(drop.Entity, serverSession, drop.CombatAnchorTarget, 90.0);
                    _activeDrops.RemoveAt(i);
                    continue;
                }

                _npcPatcher.SetWeaponFireSuppressed(drop.Entity, ParatrooperDescentHoldFireReason, suppressed: true, serverSession);
                if (rigidBody is not null && brakeDist > 0.25 && rigidBody.Data.TryGet<RigidBodyData>(out var spaceRb))
                {
                    var dirF = new Vector3((float)(brakeVec.X / brakeDist), (float)(brakeVec.Y / brakeDist), (float)(brakeVec.Z / brakeDist));
                    var glideSpeed = (float)Math.Clamp(ZeroGravityInsertionGlideSpeedMps * (1.0 - (elapsedSec / (ZeroGravityInsertionBrakeSeconds + 0.35))), 1.2, ZeroGravityInsertionGlideSpeedMps);
                    spaceRb.LinearVelocity = dirF * glideSpeed;
                    rigidBody.Data.Set(spaceRb);
                }

                continue;
            }

            var agl = Vector3D.Dot(wt.Position - drop.GroundTarget, drop.LocalUp);
            if (serverSession is not null &&
                Se2DefinitionHelper.TrySnapToPlanetSurface(
                    serverSession,
                    wt.Position,
                    drop.GroundTarget,
                    drop.LocalUp,
                    maxVerticalDeltaMeters: 250.0,
                    out var liveGround))
            {
                agl = Math.Min(agl, Vector3D.Dot(wt.Position - liveGround, drop.LocalUp));
                drop.GroundTarget = liveGround;
            }

            var landed = agl <= 1.8 || (now - drop.SpawnedUtc).TotalSeconds >= MaxDescentDurationSeconds;
            if (!landed && charPhys is not null && charPhys.Data.TryGet<CharacterPhysicsState>(out var physState))
            {
                if (physState.State == CharacterState.OnGround || physState.Supported)
                {
                    landed = true;
                }
            }

            if (!drop.ArrivalSmokeTriggered && _settings.SpawnArrivalSmokeAndFlare && (landed || agl <= 4.5))
            {
                drop.ArrivalSmokeTriggered = true;
                _smokeAndWeather.SpawnFlashBurst(drop.ClientSession, drop.GroundTarget + (drop.LocalUp * 0.8), wt.Orientation);
            }

            if (landed)
            {
                _npcPatcher.SetWeaponFireSuppressed(drop.Entity, ParatrooperDescentHoldFireReason, suppressed: false, serverSession);
                Se2DefinitionHelper.TryWriteInitialThreat(drop.Entity, serverSession, drop.CombatAnchorTarget, 90.0);
                _activeDrops.RemoveAt(i);
                continue;
            }

            // Keep rifle fire locked while airborne on descent thrusters / jetpack.
            _npcPatcher.SetWeaponFireSuppressed(drop.Entity, ParatrooperDescentHoldFireReason, suppressed: true, serverSession);

            if (rigidBody is not null && rigidBody.Data.TryGet<RigidBodyData>(out var rb))
            {
                var upF = new Vector3((float)drop.LocalUp.X, (float)drop.LocalUp.Y, (float)drop.LocalUp.Z);
                var verticalVel = Vector3.Dot(rb.LinearVelocity, upF);
                // 20% faster visible parachute / retro-thruster glide (~5.4 m/s cruise, easing to 2.65 m/s near touchdown).
                var targetDescentSpeed = agl <= 18.0 ? RetroDescentSpeedMetersPerSec : CruiseDescentSpeedMetersPerSec;
                var minDownwardSpeed = agl <= 18.0 ? 1.8f : 4.2f;
                var horizontalVel = rb.LinearVelocity - (upF * verticalVel);
                var horizontalSpeed = horizontalVel.Length();
                var velocityAdjusted = false;

                if (verticalVel < -targetDescentSpeed || verticalVel > -minDownwardSpeed)
                {
                    verticalVel = -targetDescentSpeed;
                    velocityAdjusted = true;
                }

                if (horizontalSpeed > 3.2f)
                {
                    horizontalVel *= (3.2f / horizontalSpeed);
                    velocityAdjusted = true;
                }

                if (velocityAdjusted)
                {
                    rb.LinearVelocity = horizontalVel + (upF * verticalVel);
                    rigidBody.Data.Set(rb);
                }
            }
        }

        if (_activeDrops.Count > 0)
        {
            ScheduleDescentTickIfNeeded();
        }
    }

    private void PruneInvalidDrops()
    {
        for (var i = _activeDrops.Count - 1; i >= 0; i--)
        {
            var e = _activeDrops[i].Entity;
            if (!Se2DefinitionHelper.IsEntityActive(e))
            {
                _activeDrops.RemoveAt(i);
                continue;
            }

            var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(e);
            if (life is not null && !life.IsAlive)
            {
                _activeDrops.RemoveAt(i);
            }
        }
    }

    private sealed class ActiveParatrooper
    {
        public ActiveParatrooper(
            Entity entity,
            Vector3D groundTarget,
            Vector3D combatAnchorTarget,
            Vector3D localUp,
            Quaternion initialOrientation,
            Session? clientSession,
            DateTime spawnedUtc,
            bool isZeroGravityDrop)
        {
            Entity = entity;
            GroundTarget = groundTarget;
            CombatAnchorTarget = combatAnchorTarget;
            LocalUp = localUp;
            InitialOrientation = initialOrientation;
            ClientSession = clientSession;
            SpawnedUtc = spawnedUtc;
            IsZeroGravityDrop = isZeroGravityDrop;
        }

        public Entity Entity { get; }
        public Vector3D GroundTarget { get; set; }
        public Vector3D CombatAnchorTarget { get; }
        public Vector3D LocalUp { get; }
        public Quaternion InitialOrientation { get; }
        public Session? ClientSession { get; }
        public DateTime SpawnedUtc { get; }
        public bool IsZeroGravityDrop { get; }
        public bool ArrivalSmokeTriggered { get; set; }
    }
}
