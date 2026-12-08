namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Doors;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Implements Phase 3 "False Safety" ambush behavior: detects when the player lingers near a cleared,
/// non-player-owned grid (&lt;= 30 m, zero nearby hostiles) for <see cref="AmbushSettings.LingerMinutes"/>,
/// then spawns an immediate-alert ambush squad just outside the nearest exterior door or grid AABB face.
/// </summary>
internal sealed class AmbushDirector
{
    private const double TriggerGridDistanceMeters = 30.0;
    private const double KeepTrackingDistanceMeters = 45.0;
    private const double ResetDistanceMeters = 60.0;
    private const double ClearedHostileCheckRadiusMeters = 70.0;
    private const int MinClearedGridBlockCount = 15;

    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly Dictionary<string, DateTime> _gridCooldownsUtc = new(StringComparer.Ordinal);

    private AmbushSettings _settings = new();

    public event Action<string>? AmbushCueRaised;
    private string? _trackedGridId;
    private double _lingerSeconds;
    private double _targetLingerSeconds;
    private DateTime _lastTickUtc = DateTime.UtcNow;

    public AmbushDirector(NpcDefinitionPatcher npcPatcher)
    {
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
    }

    public double CurrentLingerSeconds => _lingerSeconds;

    public void Apply(AmbushSettings settings, Random rng)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;

        if (!settings.Enabled)
        {
            ClearCurrentLinger();
            return;
        }

        if (_trackedGridId is not null)
        {
            _targetLingerSeconds = ResolveTargetLingerSeconds(rng);
        }
    }

    public void ProcessRuntimeTick(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Random rng)
    {
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - _lastTickUtc).TotalSeconds, 0.05, 2.0);
        _lastTickUtc = now;

        if (!_settings.Enabled ||
            serverSession is null ||
            serverSession.IsUnloading ||
            !player.PlayerPosition.HasValue)
        {
            ClearCurrentLinger();
            return;
        }

        PruneExpiredCooldowns(now);

        var playerPos = player.PlayerPosition.Value;
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
        var grids = Se2WorldContextScanner.CollectWorldGridCandidates(
            coreScene,
            serverSession,
            playerPos,
            ownership,
            player.LocalOwnerId);

        if (grids.Count == 0)
        {
            ClearCurrentLinger();
            return;
        }

        Se2WorldContextScanner.WorldGridInfo? candidate = null;
        if (_trackedGridId is not null)
        {
            foreach (var g in grids)
            {
                if (string.Equals(g.EntityId, _trackedGridId, StringComparison.Ordinal) &&
                    !g.IsOwnedByLocalPlayer &&
                    g.BlockCount >= MinClearedGridBlockCount &&
                    (g.DistanceMeters ?? double.PositiveInfinity) <= ResetDistanceMeters)
                {
                    candidate = g;
                    break;
                }
            }

            if (candidate is null || (candidate.DistanceMeters ?? double.PositiveInfinity) > KeepTrackingDistanceMeters)
            {
                ClearCurrentLinger();
                candidate = null;
            }
        }

        if (candidate is null)
        {
            foreach (var g in grids)
            {
                if (g.IsOwnedByLocalPlayer || g.BlockCount < MinClearedGridBlockCount) continue;
                if ((g.DistanceMeters ?? double.PositiveInfinity) > TriggerGridDistanceMeters) continue;
                if (_gridCooldownsUtc.ContainsKey(g.EntityId)) continue;

                candidate = g;
                break;
            }

            if (candidate is null)
            {
                return;
            }
        }

        var gridCenter = Se2DefinitionHelper.GetGridWorldCenter(candidate);
        if (HasHostilesNear(serverSession, gridCenter, playerPos))
        {
            ClearCurrentLinger();
            return;
        }

        if (!string.Equals(_trackedGridId, candidate.EntityId, StringComparison.Ordinal))
        {
            _trackedGridId = candidate.EntityId;
            _lingerSeconds = 0.0;
            _targetLingerSeconds = ResolveTargetLingerSeconds(rng);
        }

        _lingerSeconds += dt;
        if (_lingerSeconds < _targetLingerSeconds)
        {
            return;
        }

        TriggerAmbushOnGrid(serverSession, player, profile, candidate, gridCenter, rng);

        var cooldownSeconds = Math.Max(120.0, _targetLingerSeconds);
        _gridCooldownsUtc[candidate.EntityId] = now.AddSeconds(cooldownSeconds);
        ClearCurrentLinger();
    }

    public void Reset()
    {
        _settings = new AmbushSettings();
        _gridCooldownsUtc.Clear();
        ClearCurrentLinger();
    }

    private void ClearCurrentLinger()
    {
        _trackedGridId = null;
        _lingerSeconds = 0.0;
        _targetLingerSeconds = 0.0;
    }

    private double ResolveTargetLingerSeconds(Random rng) =>
        Math.Clamp(_settings.LingerMinutes.Resolve(rng) * 60.0, 10.0, 1800.0);

    private void PruneExpiredCooldowns(DateTime now)
    {
        if (_gridCooldownsUtc.Count == 0) return;

        var expired = new List<string>();
        foreach (var (id, until) in _gridCooldownsUtc)
        {
            if (now >= until)
            {
                expired.Add(id);
            }
        }

        foreach (var id in expired)
        {
            _gridCooldownsUtc.Remove(id);
        }
    }

    private static bool HasHostilesNear(Session serverSession, Vector3D gridCenter, Vector3D playerPos)
    {
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        if (identities is null) return false;

        foreach (var life in Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities))
        {
            var entity = life.Entity;
            if (entity is null || !Se2WorldContextScanner.TryReadWorldTransform(entity, out var wt)) continue;

            if (Se2DefinitionHelper.DistanceBetween(gridCenter, wt.Position) <= ClearedHostileCheckRadiusMeters ||
                Se2DefinitionHelper.DistanceBetween(playerPos, wt.Position) <= ClearedHostileCheckRadiusMeters)
            {
                return true;
            }
        }

        return false;
    }

    private void TriggerAmbushOnGrid(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Se2WorldContextScanner.WorldGridInfo grid,
        Vector3D gridCenter,
        Random rng)
    {
        var playerPos = player.PlayerPosition!.Value;
        var cap = Math.Clamp(profile.Safety.MaxActivePluginNpcs, BridgeProtocolConstants.MinActiveNpcCap, BridgeProtocolConstants.MaxActiveNpcCap);
        var squadSize = Math.Clamp((int)Math.Round(_settings.SquadSize.Resolve(rng), MidpointRounding.AwayFromZero), 1, cap);

        var entryPoint = ResolveExteriorBreachAnchor(serverSession, player, grid, gridCenter, playerPos, rng);
        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, entryPoint, player);

        var radial = entryPoint - playerPos;
        var radialHoriz = radial - localUp * Vector3D.Dot(radial, localUp);
        if (radialHoriz.Normalize() < 1e-4)
        {
            (radialHoriz, _) = Se2DefinitionHelper.BuildTangentFrame(localUp, player.CameraForward);
        }

        var tangentSide = Vector3D.Cross(localUp, radialHoriz);
        if (tangentSide.Normalize() < 1e-4)
        {
            (_, tangentSide) = Se2DefinitionHelper.BuildTangentFrame(localUp, radialHoriz);
        }

        var requests = new List<DirectedSpawnRequest>(squadSize);
        var halfSpread = (squadSize - 1) * 0.5;
        for (var i = 0; i < squadSize; i++)
        {
            var lateral = (i - halfSpread) * 3.2 + ((rng.NextDouble() - 0.5) * 1.2);
            var depthJitter = (rng.NextDouble() - 0.5) * 4.0;
            var candidatePos = entryPoint + tangentSide * lateral + radialHoriz * depthJitter;

            var snapUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, candidatePos, player);
            var groundPos = Se2DefinitionHelper.TrySnapToPlanetSurface(
                serverSession,
                candidatePos,
                playerPos,
                snapUp,
                maxVerticalDeltaMeters: 120.0,
                out var snapped)
                ? snapped
                : candidatePos;

            var wt = Se2DefinitionHelper.CreateOrientedTransform(groundPos + snapUp * 0.4, playerPos, snapUp);
            requests.Add(new DirectedSpawnRequest(
                Transform: wt,
                Category: PluginSpawnCategory.Ambush,
                DebugName: $"CD_Ambush_{i + 1}",
                InitialThreatPosition: playerPos));
        }

        var enqueued = _npcPatcher.EnqueueDirectedSpawns(requests, serverSession, evictAmbientIfFull: true);
        _npcPatcher.TriggerImmediateDrain(serverSession, player, rng);
        if (enqueued > 0)
        {
            AmbushCueRaised?.Invoke("BogiesApproaching");
        }
    }

    private static Vector3D ResolveExteriorBreachAnchor(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Se2WorldContextScanner.WorldGridInfo grid,
        Vector3D gridCenter,
        Vector3D playerPos,
        Random rng)
    {
        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, gridCenter, player);

        // Prefer stepping just outside a door on the target grid closest to the player.
        if (grid.Grid is not null)
        {
            Vector3D? bestDoorPos = null;
            var bestDoorDist = double.PositiveInfinity;

            foreach (var door in Se2WorldContextScanner.FindAllComponents<DoorComponent>(serverSession))
            {
                if (door.Entity is null) continue;
                var ownerGrid = Se2WorldContextScanner.TryResolveOwningCubeGrid(door.Entity);
                if (!ReferenceEquals(ownerGrid, grid.Grid)) continue;
                if (!Se2WorldContextScanner.TryReadWorldTransform(door.Entity, out var doorWt)) continue;

                var dist = Se2DefinitionHelper.DistanceBetween(playerPos, doorWt.Position);
                if (dist < bestDoorDist)
                {
                    bestDoorDist = dist;
                    bestDoorPos = doorWt.Position;
                }
            }

            if (bestDoorPos.HasValue)
            {
                var outward = bestDoorPos.Value - gridCenter;
                outward -= localUp * Vector3D.Dot(outward, localUp);
                if (outward.Normalize() < 1e-4)
                {
                    outward = playerPos - gridCenter;
                    outward -= localUp * Vector3D.Dot(outward, localUp);
                    if (outward.Normalize() < 1e-4)
                    {
                        (outward, _) = Se2DefinitionHelper.BuildTangentFrame(localUp, player.CameraForward);
                    }
                }

                var standOff = 10.0 + (rng.NextDouble() * 6.0);
                return PushOutsideGridAabb(bestDoorPos.Value + outward * standOff, grid, outward, standOff);
            }
        }

        // Fallback: closest face of grid's oriented local AABB pushed 12-20 m outward toward player side.
        var invQ = Quaternion.Conjugate(grid.Orientation);
        var localPlayer = Se2WorldContextScanner.RotateVectorByQuaternion(playerPos - grid.WorldPosition, invQ);
        var clampedLocal = new Vector3D(
            Math.Clamp(localPlayer.X, grid.LocalAabbMin.X, grid.LocalAabbMax.X),
            Math.Clamp(localPlayer.Y, grid.LocalAabbMin.Y, grid.LocalAabbMax.Y),
            Math.Clamp(localPlayer.Z, grid.LocalAabbMin.Z, grid.LocalAabbMax.Z));

        var closestWorld = grid.WorldPosition + Se2WorldContextScanner.RotateVectorByQuaternion(clampedLocal, grid.Orientation);
        var dir = playerPos - gridCenter;
        dir -= localUp * Vector3D.Dot(dir, localUp);
        if (dir.Normalize() < 1e-4)
        {
            (dir, _) = Se2DefinitionHelper.BuildTangentFrame(localUp, player.CameraForward);
        }

        var extra = 12.0 + (rng.NextDouble() * 8.0);
        return PushOutsideGridAabb(closestWorld + dir * extra, grid, dir, extra);
    }

    private static Vector3D PushOutsideGridAabb(
        Vector3D worldCandidate,
        Se2WorldContextScanner.WorldGridInfo grid,
        Vector3D outwardDir,
        double standoffMeters)
    {
        var invQ = Quaternion.Conjugate(grid.Orientation);
        var localPt = Se2WorldContextScanner.RotateVectorByQuaternion(worldCandidate - grid.WorldPosition, invQ);
        var distToBox = Se2WorldContextScanner.ComputePointToAabbDistance(localPt, grid.LocalAabbMin, grid.LocalAabbMax);
        if (distToBox >= 8.0)
        {
            return worldCandidate;
        }

        var halfSize = (grid.LocalAabbMax - grid.LocalAabbMin) * 0.5;
        var extentAlong = Math.Max(halfSize.Length(), 8.0);
        return worldCandidate + outwardDir * (extentAlong + standoffMeters - distToBox);
    }
}
