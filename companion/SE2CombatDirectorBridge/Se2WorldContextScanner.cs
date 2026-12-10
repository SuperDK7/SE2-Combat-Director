namespace SE2CombatDirectorBridge;

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.GameSystems.Render;
using Keen.Game2.Client.UI.Library;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.AI.Definitions;
using Keen.Game2.Simulation.GameSystems.AI.NPC;
using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.AI.Perception;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Components;

/// <summary>
/// Game-thread world context scanner ported from the read-only helpers in
/// <c>SE1-SE2 Grid Design Studio</c> (<c>LivePreviewAndBlueprintService.cs</c>),
/// extended with <see cref="GameCoreScene.GameServer"/> session lookup for server-side
/// NPC, ownership, weather, loot, and explosion APIs.
/// </summary>
internal static class Se2WorldContextScanner
{
    public sealed record WorldGridInfo(
        Entity Entity,
        CubeGridComponent Grid,
        string EntityId,
        string DisplayName,
        int BlockCount,
        bool IsStatic,
        string MotionType,
        string OwnerId,
        bool IsOwnedByLocalPlayer,
        double? DistanceMeters,
        Vector3D WorldPosition,
        Vector3D LocalAabbMin,
        Vector3D LocalAabbMax,
        Quaternion Orientation);

    public sealed record PlayerContextInfo(
        Entity? CharacterEntity,
        CubeGridComponent? PilotedGrid,
        Vector3D? PlayerPosition,
        Vector3D? CameraOrigin,
        Vector3D? CameraForward,
        string? LocalOwnerId);

    public sealed record PlayerAntennaInfo(
        Entity AntennaEntity,
        CubeGridComponent? OwningGrid,
        string DisplayName,
        Vector3D WorldPosition,
        double BroadcastRange,
        double DistanceMeters);

    public sealed record BaseInfrastructureSnapshot(
        int TotalBlocks,
        int ActivePowerBlocks,
        int ActiveTurrets,
        int ActiveBroadcastingAntennas,
        IReadOnlyList<Vector3D> PowerTargets,
        IReadOnlyList<Vector3D> TurretTargets,
        IReadOnlyList<Vector3D> DecoyTargets);

    public readonly record struct WorldReadinessEvaluation(
        bool IsWorldLoading,
        bool IsSimulationAndPlayerReady,
        string StatusReason);

    private static readonly FieldInfo? WatchdogTransitionInProgressField =
        typeof(WatchdogTransitionComponent).GetField("_transitionInProgress", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? AssetJournalTransitionInProgressField =
        typeof(AssetJournalSaveComponent).GetField("_isTransitionToGameInProgress", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? SharedUiLoadingScreenField =
        typeof(SharedUIComponent).GetField("_loadingTransitionScreen", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? SharedUiLoadingVmField =
        typeof(SharedUIComponent).GetField("_loadingTransitionScreenViewModel", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly ConcurrentDictionary<Type, (FieldInfo? FirstReplicationField, PropertyInfo? IsSyncLoadingProp)> WorldTickTypeAccessors = new();

    // ------------------------------------------------------------------------------------------------
    // Generic scene/session/entity discovery lives in SE2-ProtoBridge-Core (Se2SceneDiscoveryHelpers) and is shared
    // with every other SE2 plugin. The members below are thin forwards that keep this class's existing call sites
    // unchanged; only Combat-specific player/grid context logic remains implemented here.
    // ------------------------------------------------------------------------------------------------

    public static GameCoreScene? TryResolveGameCoreScene() =>
        Se2SceneDiscoveryHelpers.TryResolveGameCoreScene();

    public static Session? TryGetActiveClientSession(GameCoreScene? coreScene) =>
        Se2SceneDiscoveryHelpers.TryGetActiveClientSession(coreScene);

    public static Session? TryGetActiveServerSession(GameCoreScene? coreScene) =>
        Se2SceneDiscoveryHelpers.TryGetActiveServerSession(coreScene);

    public static Session? TryExtractSessionFromEntity(Entity? entity) =>
        Se2SceneDiscoveryHelpers.TryExtractSessionFromEntity(entity);

    public static T? TryFindComponent<T>(Session? session) where T : class =>
        Se2SceneDiscoveryHelpers.TryFindSessionComponent<T>(session);

    public static List<T> FindAllComponents<T>(Session? session) where T : class =>
        Se2SceneDiscoveryHelpers.FindAllSessionComponents<T>(session);

    public static IEnumerable<Entity> EnumerateCandidateCoreAndSessionEntities(GameCoreScene coreScene) =>
        Se2SceneDiscoveryHelpers.EnumerateCandidateCoreAndSessionEntities(coreScene);

    public static IEnumerable<Entity> SafeEnumerateEntities(IEnumerable? entities) =>
        Se2SceneDiscoveryHelpers.SafeEnumerateEntities(entities);

    public static IEnumerable<object> EnumerateEntityComponents(Entity entity) =>
        Se2SceneDiscoveryHelpers.EnumerateEntityComponents(entity);

    public static CubeGridComponent? TryResolveOwningCubeGrid(Entity startEntity) =>
        Se2SceneDiscoveryHelpers.TryResolveOwningCubeGrid(startEntity);

    public static bool TryReadWorldTransform(Entity entity, out WorldTransform worldTransform) =>
        Se2SceneDiscoveryHelpers.TryReadWorldTransform(entity, out worldTransform);

    public static string TryReadEntityPackedId(Entity entity, object fallbackKey) =>
        Se2SceneDiscoveryHelpers.TryReadEntityPackedId(entity, fallbackKey);

    public static string ResolveLocalizableDisplayName(object? displayName) =>
        Se2SceneDiscoveryHelpers.ResolveLocalizableDisplayName(displayName, "Unnamed Grid");

    public static Vector3D RotateVectorByQuaternion(Vector3D v, Quaternion q) =>
        Se2SceneDiscoveryHelpers.RotateVectorByQuaternion(v, q);

    public static double ComputePointToAabbDistance(Vector3D p, Vector3D min, Vector3D max) =>
        Se2SceneDiscoveryHelpers.ComputePointToAabbDistance(p, min, max);

    public static PlayerContextInfo ResolvePlayerContext(GameCoreScene? coreScene, Session? clientSession, Session? serverSession)
    {
        CubeGridComponent? pilotedGrid = null;
        CubeGridComponent? clientPilotedGrid = null;
        Vector3D? playerRefPos = null;
        Vector3D? camOrigin = null;
        Vector3D? camForward = null;
        Entity? characterEntity = null;
        Entity? clientBodyEntity = null;
        string? localOwnerId = null;

        try
        {
            PlayerControllerComponent? controller = null;
            var candidateEntities = new HashSet<Entity>();
            if (clientSession is not null)
            {
                foreach (var e in SafeEnumerateEntities(clientSession.Entities)) candidateEntities.Add(e);
            }

            if (coreScene is not null)
            {
                foreach (var e in EnumerateCandidateCoreAndSessionEntities(coreScene)) candidateEntities.Add(e);
            }

            foreach (var entity in candidateEntities)
            {
                foreach (var comp in EnumerateEntityComponents(entity))
                {
                    if (comp is PlayerControllerComponent pc)
                    {
                        controller = pc;
                        break;
                    }
                }

                if (controller is not null) break;
            }

            if (controller is not null)
            {
                var topControllableEntity = controller.GetTopControllable()?.Entity;
                if (topControllableEntity is not null)
                {
                    clientPilotedGrid = TryResolveOwningCubeGrid(topControllableEntity);
                }

                var camSys = controller.CameraSystem;
                Entity? cameraEntity = camSys?.RenderCameraEntity ?? camSys?.ActiveCameraController ?? camSys?.ObservedEntity;
                if (cameraEntity is not null && TryReadWorldTransform(cameraEntity, out var camWt))
                {
                    camOrigin = camWt.Position;
                    var fwd3 = Vector3.Transform(Vector3.Forward, camWt.Orientation);
                    var fwd = new Vector3D(fwd3.X, fwd3.Y, fwd3.Z);
                    if (fwd.Normalize() > 1e-6)
                    {
                        camForward = fwd;
                    }
                }

                clientBodyEntity = controller.GetTopObservableEntity() ?? camSys?.ObservedEntity ?? topControllableEntity;
                if (clientBodyEntity is not null && TryReadWorldTransform(clientBodyEntity, out var bodyWt))
                {
                    playerRefPos = bodyWt.Position;
                }
                else if (camOrigin.HasValue)
                {
                    playerRefPos = camOrigin.Value;
                }
            }

            if (serverSession is { IsUnloading: false })
            {
                var ownership = TryFindComponent<OwnershipSessionComponent>(serverSession);
                if (ownership is not null)
                {
                    // Prefer the server's default/local player owner identity
                    var defOwner = ownership.GetDefaultOwner();
                    localOwnerId = defOwner.ToString();
                }

                // Always expose server-session CharacterEntity and server-session PilotedGrid when serverSession is active.
                // Never store clientSession entities/grids here, or server seat/grid/projectile directors will cross DCS scenes!
                var serverPlayerChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, playerRefPos);
                characterEntity = serverPlayerChar;
                pilotedGrid = ResolveServerPilotedGrid(serverSession, serverPlayerChar, clientPilotedGrid, playerRefPos);

                if (!playerRefPos.HasValue)
                {
                    if (serverPlayerChar is not null && TryReadWorldTransform(serverPlayerChar, out var srvBodyWt))
                    {
                        playerRefPos = srvBodyWt.Position;
                    }
                    else if (pilotedGrid?.Entity is { } srvGridEntity && TryReadWorldTransform(srvGridEntity, out var srvGridWt))
                    {
                        playerRefPos = srvGridWt.Position;
                    }
                }
            }
            else
            {
                characterEntity = clientBodyEntity;
                pilotedGrid = clientPilotedGrid;
            }
        }
        catch
        {
        }

        return new PlayerContextInfo(characterEntity, pilotedGrid, playerRefPos, camOrigin, camForward, localOwnerId);
    }

    /// <summary>
    /// Resolves the <paramref name="serverSession"/> <see cref="CubeGridComponent"/> currently piloted by the local player.
    /// Never returns a <c>clientSession</c> <see cref="CubeGridComponent"/>, whose child <see cref="SeatComponent"/>s are
    /// client-only <c>ModelChangingSeatComponent</c> instances with <c>CockpitControllableComponent</c>.
    /// </summary>
    public static CubeGridComponent? ResolveServerPilotedGrid(
        Session? serverSession,
        Entity? serverPlayerChar,
        CubeGridComponent? clientPilotedGrid,
        Vector3D? playerRefPos)
    {
        if (serverSession is null || serverSession.IsUnloading)
        {
            return null;
        }

        // 1. Exact O(1) DCS lookup via the server player character's SeatableComponent.CurrentSeat.
        if (Se2DefinitionHelper.IsEntityInServerScene(serverSession, serverPlayerChar) &&
            Se2DefinitionHelper.FindComponentOnEntity<SeatableComponent>(serverPlayerChar!) is { CurrentSeat: { Entity: { } currentSeatEntity } } &&
            Se2DefinitionHelper.IsEntityInServerScene(serverSession, currentSeatEntity))
        {
            var gridFromSeat = TryResolveOwningCubeGrid(currentSeatEntity);
            if (gridFromSeat is not null && Se2DefinitionHelper.IsEntityInServerScene(serverSession, gridFromSeat.Entity))
            {
                return gridFromSeat;
            }
        }

        // 2. Fallback scan of server SeatComponents piloted by serverPlayerChar.
        if (Se2DefinitionHelper.IsEntityInServerScene(serverSession, serverPlayerChar))
        {
            foreach (var seat in FindAllComponents<SeatComponent>(serverSession))
            {
                if (seat.Entity is not null &&
                    seat.HasPilot &&
                    ReferenceEquals(seat.Pilot, serverPlayerChar) &&
                    Se2DefinitionHelper.IsEntityInServerScene(serverSession, seat.Entity))
                {
                    var grid = TryResolveOwningCubeGrid(seat.Entity);
                    if (grid is not null && Se2DefinitionHelper.IsEntityInServerScene(serverSession, grid.Entity))
                    {
                        return grid;
                    }
                }
            }
        }

        // 3. If clientSession reports an active piloted grid (e.g., remote control or 1-tick seat replication transition),
        // map it to its matching serverSession CubeGridComponent counterpart by world transform + block count.
        if (clientPilotedGrid?.Entity is { } clientGridEntity && Se2DefinitionHelper.IsEntityActive(clientGridEntity))
        {
            return TryResolveServerCounterpartGrid(serverSession, clientPilotedGrid, playerRefPos);
        }

        return null;
    }

    public static CubeGridComponent? TryResolveServerCounterpartGrid(
        Session? serverSession,
        CubeGridComponent? gridFromAnySession,
        Vector3D? fallbackPosition = null)
    {
        if (serverSession is null || serverSession.IsUnloading || gridFromAnySession?.Entity is not { } sourceEntity)
        {
            return null;
        }

        if (Se2DefinitionHelper.IsEntityInServerScene(serverSession, sourceEntity))
        {
            return gridFromAnySession;
        }

        Vector3D? targetPos = TryReadWorldTransform(sourceEntity, out var srcWt)
            ? srcWt.Position
            : fallbackPosition;
        var expectedBlocks = gridFromAnySession.CubeBlockStorage?.CubeBlockCount ?? 0;

        CubeGridComponent? best = null;
        var bestScore = double.MaxValue;

        foreach (var entity in SafeEnumerateEntities(serverSession.Entities))
        {
            if (!Se2DefinitionHelper.IsEntityInServerScene(serverSession, entity))
            {
                continue;
            }

            CubeGridComponent? candidateGrid = null;
            var isPreview = false;
            foreach (var comp in EnumerateEntityComponents(entity))
            {
                if (comp is CubeGridComponent cg)
                {
                    candidateGrid = cg;
                }
                else if (comp is PreviewHostComponent ||
                         comp.GetType().Name.Contains("Preview", StringComparison.OrdinalIgnoreCase))
                {
                    isPreview = true;
                }
            }

            if (candidateGrid is null || isPreview)
            {
                continue;
            }

            var blockCount = candidateGrid.CubeBlockStorage?.CubeBlockCount ?? 0;
            if (blockCount <= 0)
            {
                continue;
            }

            if (targetPos.HasValue)
            {
                if (!TryReadWorldTransform(entity, out var candWt))
                {
                    continue;
                }

                var dist = Se2DefinitionHelper.DistanceBetween(candWt.Position, targetPos.Value);
                if (dist > 12.0)
                {
                    continue;
                }

                var blockPenalty = expectedBlocks > 0 ? Math.Abs(blockCount - expectedBlocks) * 0.25 : 0.0;
                var score = dist + blockPenalty;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = candidateGrid;
                }
            }
            else if (expectedBlocks > 0 && blockCount == expectedBlocks && best is null)
            {
                best = candidateGrid;
            }
        }

        return best;
    }

    public static List<WorldGridInfo> CollectWorldGridCandidates(
        GameCoreScene? coreScene,
        Session? session,
        Vector3D? playerRefPos,
        OwnershipSessionComponent? ownership,
        string? localOwnerId)
    {
        var results = new List<WorldGridInfo>();
        if (session is null) return results;

        var seenGrids = new HashSet<CubeGridComponent>(ReferenceEqualityComparer.Instance);
        foreach (var entity in SafeEnumerateEntities(session.Entities))
        {
            CubeGridComponent? grid = null;
            WorldTransformComponent? worldTransformComp = null;
            RigidBodyComponent? rigidBody = null;
            var isPreviewEntity = false;

            try
            {
                foreach (var comp in EnumerateEntityComponents(entity))
                {
                    if (comp is CubeGridComponent cg)
                    {
                        grid = cg;
                    }
                    else if (comp is WorldTransformComponent wt)
                    {
                        worldTransformComp = wt;
                    }
                    else if (comp is RigidBodyComponent rb)
                    {
                        rigidBody = rb;
                    }
                    else if (comp is PreviewHostComponent ||
                             comp.GetType().Name.Contains("Preview", StringComparison.OrdinalIgnoreCase))
                    {
                        isPreviewEntity = true;
                    }
                }
            }
            catch
            {
            }

            if (grid is null || isPreviewEntity || !seenGrids.Add(grid))
            {
                continue;
            }

            var storage = grid.CubeBlockStorage;
            var count = storage?.CubeBlockCount ?? 0;
            if (storage is null || count <= 0)
            {
                continue;
            }

            var motionName = rigidBody?.CurrentMotionType.ToString() ?? "Unknown";
            var isStatic = motionName.Equals("Static", StringComparison.OrdinalIgnoreCase) ||
                           motionName.Equals("Fixed", StringComparison.OrdinalIgnoreCase);

            var ownerStr = "None";
            var ownedByPlayer = false;
            if (ownership is not null)
            {
                try
                {
                    var owner = ownership.TryGetOwnerOf(entity);
                    ownerStr = owner.ToString();
                    if (!string.IsNullOrWhiteSpace(localOwnerId) &&
                        !ownerStr.Equals("0", StringComparison.Ordinal) &&
                        ownerStr.Equals(localOwnerId, StringComparison.OrdinalIgnoreCase))
                    {
                        ownedByPlayer = true;
                    }
                }
                catch
                {
                }
            }

            double? distanceMeters = null;
            var worldPos = Vector3D.Zero;
            var orient = Quaternion.Identity;
            var boundary = storage.Boundary;
            var minLocal = new Vector3D(boundary.Min.X * 0.25, boundary.Min.Y * 0.25, boundary.Min.Z * 0.25);
            var maxLocal = new Vector3D((boundary.Max.X + 1) * 0.25, (boundary.Max.Y + 1) * 0.25, (boundary.Max.Z + 1) * 0.25);

            if (worldTransformComp is not null)
            {
                var wt = worldTransformComp.WorldTransform;
                worldPos = wt.Position;
                orient = wt.Orientation;

                if (playerRefPos.HasValue)
                {
                    var invQ = Quaternion.Conjugate(wt.Orientation);
                    var localPlayer = RotateVectorByQuaternion(playerRefPos.Value - wt.Position, invQ);
                    distanceMeters = ComputePointToAabbDistance(localPlayer, minLocal, maxLocal);
                }
            }

            results.Add(new WorldGridInfo(
                Entity: entity,
                Grid: grid,
                EntityId: TryReadEntityPackedId(entity, grid),
                DisplayName: ResolveLocalizableDisplayName(grid.DisplayName),
                BlockCount: count,
                IsStatic: isStatic,
                MotionType: motionName,
                OwnerId: ownerStr,
                IsOwnedByLocalPlayer: ownedByPlayer,
                DistanceMeters: distanceMeters,
                WorldPosition: worldPos,
                LocalAabbMin: minLocal,
                LocalAabbMax: maxLocal,
                Orientation: orient));
        }

        results.Sort((a, b) =>
        {
            var da = a.DistanceMeters ?? double.PositiveInfinity;
            var db = b.DistanceMeters ?? double.PositiveInfinity;
            return da.CompareTo(db);
        });

        return results;
    }

    public static List<PlayerAntennaInfo> CollectPlayerAntennas(
        Session? serverSession,
        Vector3D? playerRefPos,
        OwnershipSessionComponent? ownership,
        string? localOwnerId)
    {
        var results = new List<PlayerAntennaInfo>();
        if (serverSession is null || string.IsNullOrWhiteSpace(localOwnerId) || ownership is null)
        {
            return results;
        }

        foreach (var antenna in FindAllComponents<AntennaComponent>(serverSession))
        {
            try
            {
                var antennaEntity = antenna.Entity;
                if (antennaEntity is null) continue;

                var owningGrid = TryResolveOwningCubeGrid(antennaEntity);
                var ownerEntity = owningGrid?.Entity ?? antennaEntity;
                var ownerStr = ownership.TryGetOwnerOf(ownerEntity).ToString();
                if (ownerStr.Equals("0", StringComparison.Ordinal) ||
                    !ownerStr.Equals(localOwnerId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!TryReadWorldTransform(antennaEntity, out var wt))
                {
                    continue;
                }

                var dist = playerRefPos.HasValue
                    ? Se2DefinitionHelper.DistanceBetween(playerRefPos.Value, wt.Position)
                    : 0.0;
                var name = owningGrid is not null
                    ? ResolveLocalizableDisplayName(owningGrid.DisplayName) + " Antenna"
                    : "Player Antenna";
                var broadcastRange = antenna.Definition?.MaxBroadcastRange ?? 0f;

                results.Add(new PlayerAntennaInfo(
                    AntennaEntity: antennaEntity,
                    OwningGrid: owningGrid,
                    DisplayName: name,
                    WorldPosition: wt.Position,
                    BroadcastRange: broadcastRange,
                    DistanceMeters: dist));
            }
            catch
            {
            }
        }

        results.Sort((a, b) => a.DistanceMeters.CompareTo(b.DistanceMeters));
        return results;
    }

    public static BaseInfrastructureSnapshot ScanPlayerBaseInfrastructure(
        Session? serverSession,
        WorldGridInfo? baseGrid,
        OwnershipSessionComponent? ownership,
        string? localOwnerId)
    {
        if (serverSession is null || string.IsNullOrWhiteSpace(localOwnerId) || ownership is null)
        {
            return new BaseInfrastructureSnapshot(baseGrid?.BlockCount ?? 0, 0, 0, 0, [], [], []);
        }

        var powerTargets = new List<Vector3D>();
        var turretTargets = new List<Vector3D>();
        var decoyTargets = new List<Vector3D>();
        var activeAntennas = 0;

        foreach (var entity in SafeEnumerateEntities(serverSession.Entities))
        {
            if (entity.DEntity.IsEmpty || entity.Scene is null) continue;

            var owningGrid = TryResolveOwningCubeGrid(entity);
            var ownerEntity = owningGrid?.Entity ?? entity;
            if (ownerEntity.DEntity.IsEmpty || ownerEntity.Scene is null) continue;

            string? ownerStr;
            try
            {
                ownerStr = ownership.TryGetOwnerOf(ownerEntity).ToString();
            }
            catch
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(ownerStr) ||
                ownerStr.Equals("0", StringComparison.Ordinal) ||
                !ownerStr.Equals(localOwnerId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryReadWorldTransform(entity, out var wt)) continue;

            var hasPowerComp = false;
            var hasTurret = false;
            var hasAntenna = false;
            var powerEnabled = true;

            foreach (var comp in EnumerateEntityComponents(entity))
            {
                if (comp is AutoTargetingComponent turret)
                {
                    if (turret.IsPowered)
                    {
                        hasTurret = true;
                    }
                }
                else if (comp is AntennaComponent)
                {
                    hasAntenna = true;
                }
                else if (comp is PowerableBlockComponent pbc)
                {
                    powerEnabled = pbc.Enabled;
                }
                else if (comp is ResourceContainerComponent || comp is ItemToResourceConverterComponent)
                {
                    hasPowerComp = true;
                }
            }

            var typeName = entity.DebugName ?? string.Empty;
            if (typeName.Contains("Decoy", StringComparison.OrdinalIgnoreCase))
            {
                decoyTargets.Add(wt.Position);
            }

            if (hasTurret)
            {
                turretTargets.Add(wt.Position);
            }

            if (hasAntenna && powerEnabled)
            {
                activeAntennas++;
            }

            if (hasPowerComp ||
                typeName.Contains("Solar", StringComparison.OrdinalIgnoreCase) ||
                typeName.Contains("Wind", StringComparison.OrdinalIgnoreCase) ||
                typeName.Contains("Battery", StringComparison.OrdinalIgnoreCase) ||
                typeName.Contains("Reactor", StringComparison.OrdinalIgnoreCase) ||
                typeName.Contains("HydrogenEngine", StringComparison.OrdinalIgnoreCase))
            {
                powerTargets.Add(wt.Position);
            }
        }

        return new BaseInfrastructureSnapshot(
            TotalBlocks: baseGrid?.BlockCount ?? 0,
            ActivePowerBlocks: powerTargets.Count,
            ActiveTurrets: turretTargets.Count,
            ActiveBroadcastingAntennas: activeAntennas,
            PowerTargets: powerTargets,
            TurretTargets: turretTargets,
            DecoyTargets: decoyTargets);
    }

    /// <summary>
    /// Verifies that Space Engineers 2 has not merely left the Main Menu, but has completed world transition,
    /// closed <see cref="SharedUIComponent"/>'s loading screen, finished synchronous loading phases and first
    /// server-to-client replication, initialized core AI/spawner session components, and spawned an active,
    /// living local player character (or piloted grid) at a valid 3D position.
    /// </summary>
    public static WorldReadinessEvaluation EvaluateWorldReadiness(
        GameCoreScene? coreScene,
        Session? clientSession,
        Session? serverSession,
        PlayerContextInfo player,
        DefinitionManager? dm)
    {
        if (coreScene is null)
        {
            return new WorldReadinessEvaluation(false, false, "Main Menu");
        }

        var mainMenuActive = Se2DefinitionHelper.IsEntityActive(coreScene.MainMenu);
        var isTransitioning = false;
        var isLoadingScreenOpen = false;
        var isSyncLoading = false;
        var waitingForFirstReplication = false;

        try
        {
            foreach (var entity in EnumerateCandidateCoreAndSessionEntities(coreScene))
            {
                foreach (var comp in EnumerateEntityComponents(entity))
                {
                    if (comp is WatchdogTransitionComponent wtc)
                    {
                        if (WatchdogTransitionInProgressField?.GetValue(wtc) is not null)
                        {
                            isTransitioning = true;
                        }
                    }
                    else if (comp is AssetJournalSaveComponent ajc)
                    {
                        if (AssetJournalTransitionInProgressField?.GetValue(ajc) is true)
                        {
                            isTransitioning = true;
                        }
                    }
                    else if (comp is SharedUIComponent sui)
                    {
                        if (SharedUiLoadingScreenField?.GetValue(sui) is not null ||
                            SharedUiLoadingVmField?.GetValue(sui) is not null)
                        {
                            isLoadingScreenOpen = true;
                        }
                    }
                    else
                    {
                        var compType = comp.GetType();
                        if (compType.Name is "InProcessServerWorldTickComponent" or "WorldTickComponent" ||
                            compType.BaseType?.Name == "WorldTickComponent")
                        {
                            var accessors = WorldTickTypeAccessors.GetOrAdd(compType, static t => (
                                t.GetField("FirstReplicationFinished", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance),
                                t.GetProperty("IsSyncLoadingFrame", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)));

                            if (accessors.FirstReplicationField?.GetValue(comp) is false)
                            {
                                waitingForFirstReplication = true;
                            }

                            if (accessors.IsSyncLoadingProp?.GetValue(comp) is true)
                            {
                                isSyncLoading = true;
                            }
                        }
                    }
                }
            }
        }
        catch
        {
        }

        if (mainMenuActive && !isTransitioning && !isLoadingScreenOpen && serverSession is null && clientSession is null)
        {
            return new WorldReadinessEvaluation(false, false, "Main Menu");
        }

        if (serverSession is null && clientSession is null)
        {
            return isTransitioning || isLoadingScreenOpen
                ? new WorldReadinessEvaluation(true, false, "Loading World...")
                : new WorldReadinessEvaluation(false, false, "Main Menu");
        }

        if (mainMenuActive)
        {
            return new WorldReadinessEvaluation(false, false, "Main Menu");
        }

        if (serverSession is not { IsUnloading: false } || clientSession is not { IsUnloading: false })
        {
            return new WorldReadinessEvaluation(true, false, "Initializing World Sessions...");
        }

        if (isTransitioning || isLoadingScreenOpen)
        {
            return new WorldReadinessEvaluation(true, false, "Loading World & Streaming Terrain...");
        }

        if (isSyncLoading || waitingForFirstReplication)
        {
            return new WorldReadinessEvaluation(true, false, "Synchronizing Simulation & Initial Replication...");
        }

        try
        {
            foreach (var lp in FindAllComponents<ILoadingPhase>(serverSession))
            {
                if (lp.SyncLoading)
                {
                    return new WorldReadinessEvaluation(true, false, "Finishing Server Loading Phase...");
                }
            }

            foreach (var lp in FindAllComponents<ILoadingPhase>(clientSession))
            {
                if (lp.SyncLoading)
                {
                    return new WorldReadinessEvaluation(true, false, "Finishing Client Loading Phase...");
                }
            }
        }
        catch
        {
        }

        if (dm is null ||
            Se2DefinitionHelper.TryGetDef<GunToolDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleGunTool) is null ||
            Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PerceptionProfile) is null ||
            TryFindComponent<NPCSpawnerSessionComponent>(serverSession) is null ||
            TryFindComponent<PerceptionSessionComponent>(serverSession) is null ||
            TryFindComponent<OwnershipSessionComponent>(serverSession) is null ||
            TryFindComponent<IdentitiesSessionComponent>(serverSession) is null)
        {
            return new WorldReadinessEvaluation(true, false, "Initializing Combat & AI Systems...");
        }

        if (player.PlayerPosition is not { } pos ||
            double.IsNaN(pos.X) || double.IsInfinity(pos.X) ||
            double.IsNaN(pos.Y) || double.IsInfinity(pos.Y) ||
            double.IsNaN(pos.Z) || double.IsInfinity(pos.Z))
        {
            return new WorldReadinessEvaluation(true, false, "Waiting for Player Spawn...");
        }

        var hasActivePilotedGrid = player.PilotedGrid is not null && Se2DefinitionHelper.IsEntityActive(player.PilotedGrid.Entity);
        var serverPlayerChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, pos) ?? player.CharacterEntity;
        var hasLivingCharacter = Se2DefinitionHelper.IsEntityActive(serverPlayerChar) &&
                                 Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(serverPlayerChar!) is { IsAlive: true };

        if (!hasActivePilotedGrid && !hasLivingCharacter)
        {
            return new WorldReadinessEvaluation(true, false, "Waiting for Player Character Readiness...");
        }

        return new WorldReadinessEvaluation(false, true, "World Ready");
    }

    /// <summary>
    /// Checks SE2's <see cref="GameModeSessionComponent"/> to determine whether the loaded world
    /// (global Creative mode or local player Creative mode) is currently in Creative Mode.
    /// </summary>
    public static bool IsCreativeModeActive(Session? serverSession, PlayerContextInfo player)
    {
        if (serverSession is null || serverSession.IsUnloading)
        {
            return false;
        }

        var gameMode = TryFindComponent<GameModeSessionComponent>(serverSession);
        if (gameMode is null)
        {
            return false;
        }

        if (gameMode.CreativeGlobal)
        {
            return true;
        }

        if (player.CharacterEntity is { } characterEntity &&
            Se2DefinitionHelper.IsEntityInServerScene(serverSession, characterEntity))
        {
            try
            {
                if (gameMode.IsCreative(characterEntity))
                {
                    return true;
                }
            }
            catch
            {
            }
        }

        if (player.PilotedGrid?.Entity is { } gridEntity &&
            Se2DefinitionHelper.IsEntityInServerScene(serverSession, gridEntity))
        {
            try
            {
                if (gameMode.IsCreative(gridEntity))
                {
                    return true;
                }
            }
            catch
            {
            }
        }

        var ownership = TryFindComponent<OwnershipSessionComponent>(serverSession);
        if (ownership is not null)
        {
            try
            {
                var defaultOwner = ownership.GetDefaultOwner();
                if (gameMode.IsCreative(defaultOwner) || gameMode.IsPersonalCreative(defaultOwner))
                {
                    return true;
                }
            }
            catch
            {
            }
        }

        return false;
    }
}
