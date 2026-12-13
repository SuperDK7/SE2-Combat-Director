namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Components;
using Keen.VRage.Physics.Data;

/// <summary>
/// Constructs compact, 100% vanilla-block <see cref="Entity"/> grids via <see cref="GridBuilder"/>
/// for Phase 7 crashed pods, derelict satellites, enemy command bunkers, convoy rovers,
/// crashed SPERA shuttles, and orbital drop-pods. Tracks unclaimed grids so Reset/Unload leaves
/// zero orphaned entities in the world save, while letting captured grids persist cleanly.
/// </summary>
internal sealed class ProceduralEncounterGridFactory
{
    private static readonly MethodInfo? SetGridMotionTypeMethod =
        typeof(GridPhysicsComponent).GetMethod(
            "set_GridMotionType",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

    private static readonly MethodInfo? SetRigidBodyMotionTypeMethod =
        typeof(RigidBodyComponent).GetMethod(
            "SetMotionType",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

    private readonly HashSet<Entity> _unclaimedGrids = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Entity, List<Entity>> _splitChildrenByRoot = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Entity, Entity> _rootBySplitChild = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Entity> _airborneProtectedGrids = new(ReferenceEqualityComparer.Instance);
    private readonly CubeGridComponent.SplitGridSpawnedSignal.ExternalApi _onGridSplitDelegate;

    public ProceduralEncounterGridFactory()
    {
        _onGridSplitDelegate = OnPluginGridSplit;
    }

    public int UnclaimedGridCount
    {
        get
        {
            PruneInactiveGrids();
            return _unclaimedGrids.Count;
        }
    }

    public Entity? BuildCrashedSupplyPod(
        Session serverSession,
        WorldTransform transform,
        IdentityId owner,
        IReadOnlyList<ItemStack> loot,
        string name = "Crashed Supply Pod")
    {
        var blocks = new List<BlockSpec>
        {
            new(new Vector3I(0, -1, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockMagneticPlate250, 0.75f),
            new(new Vector3I(0, 0, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorLightCube250, 0.72f),
            new(new Vector3I(1, 0, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorLightCube250, 0.65f),
            new(new Vector3I(0, 1, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockCargoContainer150, 0.85f),
            new(new Vector3I(1, 1, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockBattery150, 0.80f),
            new(new Vector3I(0, 2, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockAntenna150, 0.90f),
            new(new Vector3I(1, 2, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockLightPanel150, 0.95f)
        };

        var grid = BuildGrid(serverSession, name, transform, BodyArgs.Motion.Static, owner, blocks, new ColorHSV(0.08f, 0.65f, 0.55f, 1f));
        if (grid is not null)
        {
            SeedGridCargo(serverSession, grid, loot);
        }

        return grid;
    }

    public Entity? BuildDerelictSatellite(
        Session serverSession,
        WorldTransform transform,
        IdentityId owner,
        IReadOnlyList<ItemStack> loot,
        string name = "Derelict Recon Satellite")
    {
        var blocks = new List<BlockSpec>
        {
            new(new Vector3I(0, 0, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockBattery150, 0.75f),
            new(new Vector3I(0, 1, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockCargoContainer150, 0.85f),
            new(new Vector3I(0, 2, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockAntenna150, 0.80f),
            new(new Vector3I(-2, 1, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockSolarPanel500, 0.65f),
            new(new Vector3I(1, 1, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockSolarPanel500, 0.60f),
            new(new Vector3I(0, 1, -1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockNeonTubeFlat250, 0.85f),
            new(new Vector3I(0, 1, 1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockLightPanel150, 0.85f)
        };

        var grid = BuildGrid(serverSession, name, transform, BodyArgs.Motion.Static, owner, blocks, new ColorHSV(0.58f, 0.45f, 0.55f, 1f));
        if (grid is not null)
        {
            SeedGridCargo(serverSession, grid, loot);
        }

        return grid;
    }

    public Entity? BuildEnemyCommandBunker(
        Session serverSession,
        WorldTransform transform,
        IdentityId hostileOwner,
        string name = "Renegade Command Bunker")
    {
        var blocks = new List<BlockSpec>();
        for (var x = -1; x <= 1; x++)
        {
            for (var z = -1; z <= 1; z++)
            {
                blocks.Add(new BlockSpec(new Vector3I(x, 0, z), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorHeavyCube250, 1f));
                var isEdge = Math.Abs(x) == 1 || Math.Abs(z) == 1;
                if (isEdge && !(x == 0 && z == 1))
                {
                    blocks.Add(new BlockSpec(new Vector3I(x, 1, z), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorHeavyCube250, 1f));
                }
            }
        }

        blocks.Add(new BlockSpec(new Vector3I(0, 1, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockBattery250, 1f));
        blocks.Add(new BlockSpec(new Vector3I(-1, 2, -1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockInteriorTurret150, 1f));
        blocks.Add(new BlockSpec(new Vector3I(1, 2, 1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockSpotlight250, 1f));
        blocks.Add(new BlockSpec(new Vector3I(0, 2, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockAntenna150, 1f));
        blocks.Add(new BlockSpec(new Vector3I(0, 2, -1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockWindowCurved250, 1f));
        blocks.Add(new BlockSpec(new Vector3I(0, 2, 1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockLightPanel250, 1f));
        blocks.Add(new BlockSpec(new Vector3I(1, 2, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockNeonTubeFlat250, 1f));

        return BuildGrid(serverSession, name, transform, BodyArgs.Motion.Static, hostileOwner, blocks, new ColorHSV(0.02f, 0.72f, 0.42f, 1f));
    }

    public Entity? BuildConvoyTransportRover(
        Session serverSession,
        WorldTransform transform,
        IdentityId owner,
        IReadOnlyList<ItemStack> cargo,
        bool isFriendly,
        string name)
    {
        var blocks = new List<BlockSpec>
        {
            new(new Vector3I(0, 0, -1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorHeavyCube250, 1f),
            new(new Vector3I(0, 0, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorHeavyCube250, 1f),
            new(new Vector3I(0, 0, 1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorHeavyCube250, 1f),
            new(new Vector3I(-1, 0, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorHeavyCorner250, 1f),
            new(new Vector3I(1, 0, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorHeavyCorner250, 1f),
            new(new Vector3I(0, 1, -1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockCockpit150, 1f),
            new(new Vector3I(-1, 1, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockLightPanel50, 1f),
            new(new Vector3I(0, 1, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockCargoContainer150, 1f),
            new(new Vector3I(1, 1, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockNeonTubeFlat250, 1f),
            new(new Vector3I(0, 1, 1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockBattery150, 1f),
            new(new Vector3I(0, 2, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockSpotlight250, 1f),
            new(new Vector3I(0, 2, 1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockAntenna150, 1f)
        };

        var color = isFriendly
            ? new ColorHSV(0.55f, 0.70f, 0.65f, 1f)
            : new ColorHSV(0.04f, 0.75f, 0.45f, 1f);

        var grid = BuildGrid(serverSession, name, transform, BodyArgs.Motion.Kinematic, owner, blocks, color);
        if (grid is not null)
        {
            SeedGridCargo(serverSession, grid, cargo);
        }

        return grid;
    }

    public Entity? BuildCrashedFriendlyShuttle(
        Session serverSession,
        WorldTransform transform,
        IdentityId allyOwner,
        string name = "Downed SPERA Shuttle")
    {
        var blocks = new List<BlockSpec>
        {
            new(new Vector3I(0, -1, -1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockMagneticPlate250, 0.85f),
            new(new Vector3I(0, -1, 1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockMagneticPlate250, 0.85f),
            new(new Vector3I(0, 0, -2), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorLightCube250, 0.65f),
            new(new Vector3I(0, 0, -1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorLightCube250, 0.60f),
            new(new Vector3I(0, 0, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorLightCube250, 0.55f),
            new(new Vector3I(0, 0, 1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorLightCube250, 0.50f),
            new(new Vector3I(-1, 0, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorLightCube250, 0.60f),
            new(new Vector3I(1, 0, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorLightCube250, 0.60f),
            new(new Vector3I(0, 1, -2), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockFighterCockpit300, 0.85f),
            new(new Vector3I(-1, 1, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockWindowCurved250, 0.80f),
            new(new Vector3I(0, 1, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockPassengerSeat150, 0.85f),
            new(new Vector3I(1, 1, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockWindowCurved250, 0.80f),
            new(new Vector3I(0, 1, 1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockSurvivalKit250, 0.75f),
            new(new Vector3I(0, 2, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockLightPanel50, 0.90f),
            new(new Vector3I(0, 2, 1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockAntenna150, 0.80f)
        };

        return BuildGrid(serverSession, name, transform, BodyArgs.Motion.Static, allyOwner, blocks, new ColorHSV(0.56f, 0.68f, 0.68f, 1f));
    }

    public Entity? BuildOrbitalDropPod(
        Session serverSession,
        WorldTransform airTransform,
        IdentityId hostileOwner,
        string name = "Raider Drop Pod")
    {
        var blocks = new List<BlockSpec>
        {
            // Unified 25 cm grid cells: MagneticPlate250 (0,0,0), ArmorHeavyCube250 (10x10x10) at (0,2,0),
            // Battery150 (6x6x6) at (2,12,2), Antenna150 at (2,18,2), and flush LightPanel150 strips at (2,4,-1) & (2,4,10).
            new(new Vector3I(0, 0, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockMagneticPlate250, 1f),
            new(new Vector3I(0, 2, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockArmorHeavyCube250, 1f),
            new(new Vector3I(2, 12, 2), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockBattery150, 1f),
            new(new Vector3I(2, 18, 2), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockAntenna150, 1f),
            new(new Vector3I(2, 4, -1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockLightPanel150, 1f),
            new(new Vector3I(2, 4, 10), Base6Directions.Direction.Backward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockLightPanel150, 1f)
        };

        return BuildGrid(serverSession, name, airTransform, BodyArgs.Motion.Kinematic, hostileOwner, blocks, new ColorHSV(0.03f, 0.80f, 0.42f, 1f));
    }

    public Entity? BuildSupplyAirDropPod(
        Session serverSession,
        WorldTransform airTransform,
        IdentityId owner,
        IReadOnlyList<ItemStack> loot,
        string name = "Supply Air-Drop Pod")
    {
        var blocks = new List<BlockSpec>
        {
            // Grid cell unit is 25 cm: MagneticPlate250 at (0,0,0), CargoContainer250 (10x10x10 cells, Z=0..9) at (0,2,0),
            // Battery150 (6x6x6) at (2,12,2), Antenna150 at (2,18,2), and flush 1-cell LightPanel150 strips at Z=-1 & Z=10.
            new(new Vector3I(0, 0, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockMagneticPlate250, 1f),
            new(new Vector3I(0, 2, 0), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockCargoContainer250, 1f),
            new(new Vector3I(2, 12, 2), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockBattery150, 1f),
            new(new Vector3I(2, 18, 2), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockAntenna150, 1f),
            new(new Vector3I(2, 4, -1), Base6Directions.Direction.Forward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockLightPanel150, 1f),
            new(new Vector3I(2, 4, 10), Base6Directions.Direction.Backward, Base6Directions.Direction.Up, Se2DefinitionHelper.VanillaGuids.BlockLightPanel150, 1f)
        };

        var pod = BuildGrid(serverSession, name, airTransform, BodyArgs.Motion.Kinematic, owner, blocks, new ColorHSV(0.08f, 0.90f, 0.95f, 1f));
        if (pod is not null)
        {
            SeedGridCargo(serverSession, pod, loot);
        }

        return pod;
    }

    public void MarkGridCapturedByPlayer(Entity grid)
    {
        _unclaimedGrids.Remove(grid);
        _airborneProtectedGrids.Remove(grid);
        if (_splitChildrenByRoot.Remove(grid, out var children))
        {
            foreach (var child in children)
            {
                _unclaimedGrids.Remove(child);
                _rootBySplitChild.Remove(child);
                TryUnsubscribeSplitSignal(child);
            }
        }

        TryUnsubscribeSplitSignal(grid);
    }

    public void UntrackGrid(Entity grid)
    {
        MarkGridCapturedByPlayer(grid);
    }

    public void SetAirborneSplitProtection(Entity? grid, bool isProtected)
    {
        if (grid is null)
        {
            return;
        }

        if (isProtected)
        {
            _airborneProtectedGrids.Add(grid);
        }
        else
        {
            _airborneProtectedGrids.Remove(grid);
        }
    }

    public void DespawnSplitChildren(Session? serverSession, Entity? rootGrid)
    {
        if (rootGrid is null || !_splitChildrenByRoot.TryGetValue(rootGrid, out var children) || children.Count == 0)
        {
            return;
        }

        foreach (var child in children.ToArray())
        {
            _unclaimedGrids.Remove(child);
            _rootBySplitChild.Remove(child);
            TryUnsubscribeSplitSignal(child);
            if (serverSession is not null && Se2DefinitionHelper.IsEntityActive(child))
            {
                Se2DefinitionHelper.SafeCloseServerEntity(serverSession, child);
            }
        }

        children.Clear();
    }

    public void DespawnGrid(Session? serverSession, Entity? grid)
    {
        if (grid is null) return;
        _unclaimedGrids.Remove(grid);
        _airborneProtectedGrids.Remove(grid);
        TryUnsubscribeSplitSignal(grid);

        DespawnSplitChildren(serverSession, grid);
        _splitChildrenByRoot.Remove(grid);
        _rootBySplitChild.Remove(grid);

        if (serverSession is null || !Se2DefinitionHelper.IsEntityActive(grid))
        {
            return;
        }

        Se2DefinitionHelper.SafeCloseServerEntity(serverSession, grid);
    }

    public int DespawnAllUnclaimedGrids(Session? serverSession)
    {
        var count = 0;
        foreach (var grid in _unclaimedGrids.ToArray())
        {
            if (Se2DefinitionHelper.IsEntityActive(grid))
            {
                DespawnGrid(serverSession, grid);
                count++;
            }
            else
            {
                TryUnsubscribeSplitSignal(grid);
            }
        }

        _unclaimedGrids.Clear();
        _airborneProtectedGrids.Clear();
        _splitChildrenByRoot.Clear();
        _rootBySplitChild.Clear();
        return count;
    }

    public static bool IsOrphanedKinematicSplitDebris(Entity? gridEntity)
    {
        if (!Se2DefinitionHelper.IsEntityActive(gridEntity))
        {
            return false;
        }

        try
        {
            var cubeGrid = Se2DefinitionHelper.FindComponentOnEntity<CubeGridComponent>(gridEntity!);
            if (cubeGrid is not { SpawnedFromSplit: true })
            {
                return false;
            }

            if (Se2DefinitionHelper.FindComponentOnEntity<GridPhysicsComponent>(gridEntity!) is { } gridPhys &&
                gridPhys.GridMotionType == BodyArgs.Motion.Kinematic)
            {
                return true;
            }

            if (Se2DefinitionHelper.FindComponentOnEntity<RigidBodyComponent>(gridEntity!) is { } rb &&
                rb.CurrentMotionType == BodyArgs.Motion.Kinematic)
            {
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    public static void SetGridMotionType(Entity? gridEntity, BodyArgs.Motion motionType)
    {
        if (!Se2DefinitionHelper.IsEntityActive(gridEntity))
        {
            return;
        }

        try
        {
            if (Se2DefinitionHelper.FindComponentOnEntity<GridPhysicsComponent>(gridEntity!) is { } gridPhys)
            {
                if (motionType == BodyArgs.Motion.Dynamic)
                {
                    gridPhys.SetGridMotion(true);
                }
                else if (motionType == BodyArgs.Motion.Static)
                {
                    gridPhys.SetGridMotion(false);
                }

                SetGridMotionTypeMethod?.Invoke(gridPhys, [motionType]);
            }

            if (Se2DefinitionHelper.FindComponentOnEntity<RigidBodyComponent>(gridEntity!) is { } rb)
            {
                SetRigidBodyMotionTypeMethod?.Invoke(rb, [motionType]);
            }
        }
        catch
        {
        }
    }

    public static void RepairAllBlockFractures(Session? serverSession, Entity? gridEntity)
    {
        if (serverSession is null || serverSession.IsUnloading || !Se2DefinitionHelper.IsEntityActive(gridEntity))
        {
            return;
        }

        try
        {
            foreach (var breakable in FindComponentsOnGrid<BreakableBlockComponent>(serverSession, gridEntity!))
            {
                try
                {
                    if (breakable.IsBroken())
                    {
                        breakable.FixFractures();
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    public static List<T> FindComponentsOnGrid<T>(Session serverSession, Entity gridEntity) where T : class
    {
        var results = new List<T>();
        if (serverSession is null || serverSession.IsUnloading || !Se2DefinitionHelper.IsEntityActive(gridEntity))
        {
            return results;
        }

        // Hard session-boundary guard: never traverse a clientSession grid entity when serverSession components were requested!
        var resolvedServerGridEntity = gridEntity;
        if (!Se2DefinitionHelper.IsEntityInServerScene(serverSession, resolvedServerGridEntity))
        {
            var sourceGrid = Se2DefinitionHelper.FindComponentOnEntity<CubeGridComponent>(resolvedServerGridEntity)
                             ?? Se2WorldContextScanner.TryResolveOwningCubeGrid(resolvedServerGridEntity);
            var counterpart = Se2WorldContextScanner.TryResolveServerCounterpartGrid(serverSession, sourceGrid);
            if (counterpart?.Entity is not { } serverCounterpartEntity ||
                !Se2DefinitionHelper.IsEntityInServerScene(serverSession, serverCounterpartEntity))
            {
                return results;
            }

            resolvedServerGridEntity = serverCounterpartEntity;
        }

        var seenComponents = new HashSet<T>(ReferenceEqualityComparer.Instance);
        var visitedEntities = new HashSet<Entity>(ReferenceEqualityComparer.Instance);
        var pending = new Queue<Entity>();
        pending.Enqueue(resolvedServerGridEntity);

        while (pending.Count > 0)
        {
            var cur = pending.Dequeue();
            if (!Se2DefinitionHelper.IsEntityInServerScene(serverSession, cur) || !visitedEntities.Add(cur))
            {
                continue;
            }

            foreach (var comp in Se2WorldContextScanner.EnumerateEntityComponents(cur))
            {
                if (comp is T match && seenComponents.Add(match))
                {
                    results.Add(match);
                }
            }

            if (Se2DefinitionHelper.FindComponentOnEntity<CubeGridComponent>(cur) is { CubeBlockStorage: { } storage })
            {
                try
                {
                    foreach (var block in storage.GetAllCubeBlocks())
                    {
                        if (block?.Entity is { } blockEntity && Se2DefinitionHelper.IsEntityInServerScene(serverSession, blockEntity))
                        {
                            pending.Enqueue(blockEntity);
                        }
                    }
                }
                catch
                {
                }
            }

            if (Se2DefinitionHelper.FindComponentOnEntity<HierarchyComponent>(cur) is { Children: { } children })
            {
                try
                {
                    foreach (var child in children)
                    {
                        if (child is not null && Se2DefinitionHelper.IsEntityInServerScene(serverSession, child))
                        {
                            pending.Enqueue(child);
                        }
                    }
                }
                catch
                {
                }
            }
        }

        foreach (var entity in Se2WorldContextScanner.SafeEnumerateEntities(serverSession.Entities))
        {
            if (!Se2DefinitionHelper.IsEntityInServerScene(serverSession, entity)) continue;
            var owning = Se2WorldContextScanner.TryResolveOwningCubeGrid(entity);
            if (!ReferenceEquals(owning?.Entity, resolvedServerGridEntity) && !ReferenceEquals(entity, resolvedServerGridEntity))
            {
                continue;
            }

            foreach (var comp in Se2WorldContextScanner.EnumerateEntityComponents(entity))
            {
                if (comp is T match && seenComponents.Add(match))
                {
                    results.Add(match);
                }
            }
        }

        return results;
    }

    private Entity? BuildGrid(
        Session serverSession,
        string name,
        WorldTransform transform,
        BodyArgs.Motion motionType,
        IdentityId owner,
        IReadOnlyList<BlockSpec> blocks,
        ColorHSV color)
    {
        try
        {
            var dm = Singleton<DefinitionManager>.Instance;
            if (dm is null) return null;

            var gridConfig = dm.GetDefinitionsOfTypeAndDescendants<GridSerializationConfiguration>().FirstOrDefault();
            var gridComposite = gridConfig?.GridPrefab?.Get();
            if (gridComposite is null) return null;

            var builder = new GridBuilder(serverSession, gridComposite);
            builder.SetName(name);
            builder.SetDebugName($"CD_{name}");
            builder.SetTransform(transform);
            builder.SetMotionType(motionType);
            builder.SetOwner(owner);

            var addedAny = false;
            foreach (var b in blocks)
            {
                var blockPrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, b.PrefabGuid);
                if (blockPrefab is null) continue;

                var idx = builder.AddBlock(b.Position, new IntegerOrientation(b.Forward, b.Up), blockPrefab);
                builder.SetBlockColor(idx, color);
                builder.SetBuildProgress(idx, Math.Clamp(b.BuildProgress, 0.1f, 1f));
                addedAny = true;
            }

            if (!addedAny) return null;

            var gridEntity = builder.BuildOne();
            if (Se2DefinitionHelper.IsEntityActive(gridEntity))
            {
                try
                {
                    Se2DefinitionHelper.FindComponentOnEntity<CubeGridComponent>(gridEntity)?.CommitBlockChanges();
                }
                catch
                {
                }

                _unclaimedGrids.Add(gridEntity);
                TrySubscribeSplitSignal(gridEntity);
                return gridEntity;
            }

            return null;
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("GridFactory", $"Failed spawning encounter grid '{name}'.", ex);
            return null;
        }
    }

    internal static void SeedGridCargo(Session serverSession, Entity gridEntity, IReadOnlyList<ItemStack> loot)
    {
        if (loot.Count == 0) return;

        var inventories = FindComponentsOnGrid<InventoryComponent>(serverSession, gridEntity);
        if (inventories.Count == 0) return;

        foreach (var stack in loot)
        {
            if (stack.Definition is null || stack.Amount <= FixedPoint.Zero) continue;
            foreach (var inv in inventories)
            {
                try
                {
                    if (InventoryComponent.IsItemCompatibleWithInventory(stack.Definition.Type, inv.StaticWhitelistedTypes) &&
                        inv.AddItem(stack, allowPartial: true) > FixedPoint.Zero)
                    {
                        break;
                    }
                }
                catch
                {
                }
            }
        }
    }

    private void TrySubscribeSplitSignal(Entity gridEntity)
    {
        try
        {
            CubeGridComponent.SplitGridSpawnedSignal.Subscribe(gridEntity, _onGridSplitDelegate);
        }
        catch
        {
        }
    }

    private void TryUnsubscribeSplitSignal(Entity gridEntity)
    {
        try
        {
            CubeGridComponent.SplitGridSpawnedSignal.Unsubscribe(gridEntity, _onGridSplitDelegate);
        }
        catch
        {
        }
    }

    private void OnPluginGridSplit(Entity parentGrid, Entity splitGrid)
    {
        if (splitGrid is null || !Se2DefinitionHelper.IsEntityActive(splitGrid))
        {
            return;
        }

        try
        {
            var root = _rootBySplitChild.TryGetValue(parentGrid, out var mappedRoot) ? mappedRoot : parentGrid;
            if (string.IsNullOrWhiteSpace(splitGrid.DebugName) ||
                !splitGrid.DebugName.StartsWith("CD_", StringComparison.OrdinalIgnoreCase))
            {
                var splitTag = !string.IsNullOrWhiteSpace(root.DebugName) &&
                               root.DebugName.StartsWith("CD_", StringComparison.OrdinalIgnoreCase)
                    ? $"{root.DebugName}_Split"
                    : "CD_SplitDebris";
                BridgeReflectionHelpers.SetMemberValue(splitGrid, nameof(Entity.DebugName), splitTag);
            }

            // If a descending kinematic air-drop pod splits while still in the atmosphere, despawn the detached
            // fragment immediately so batteries or broken containers never hang frozen 100 m in the sky.
            if (_airborneProtectedGrids.Contains(root))
            {
                var activeServer = Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());
                if (activeServer is not null && !activeServer.IsUnloading)
                {
                    Se2DefinitionHelper.SafeCloseServerEntity(activeServer, splitGrid);
                    return;
                }
            }

            // Never leave split fragments with Kinematic motion (which freezes debris motionless in mid-air).
            SetGridMotionType(splitGrid, BodyArgs.Motion.Dynamic);

            if (_unclaimedGrids.Contains(root) || _unclaimedGrids.Contains(parentGrid))
            {
                _unclaimedGrids.Add(splitGrid);
                _rootBySplitChild[splitGrid] = root;
                if (!_splitChildrenByRoot.TryGetValue(root, out var list))
                {
                    list = new List<Entity>(4);
                    _splitChildrenByRoot[root] = list;
                }

                list.Add(splitGrid);
                TrySubscribeSplitSignal(splitGrid);
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("GridFactory", "Error handling split fragment on plugin encounter grid.", ex);
        }
    }

    private void PruneInactiveGrids()
    {
        _unclaimedGrids.RemoveWhere(g => !Se2DefinitionHelper.IsEntityActive(g));
        _airborneProtectedGrids.RemoveWhere(g => !Se2DefinitionHelper.IsEntityActive(g));
    }

    private readonly record struct BlockSpec(
        Vector3I Position,
        Base6Directions.Direction Forward,
        Base6Directions.Direction Up,
        Guid PrefabGuid,
        float BuildProgress);
}
