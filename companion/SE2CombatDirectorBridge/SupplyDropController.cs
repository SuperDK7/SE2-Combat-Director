namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.FloatingObjects;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.AI.Perception;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Client.Effects.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Implements Phase 6 contested Supply Air-Drops (Decision D6-3): drops a high-visibility lit orange
/// <see cref="ProceduralEncounterGridFactory.BuildSupplyAirDropPod"/> from ~78 m altitude into the player's
/// forward field of view on a 33 ms kinematic descent loop (falling back to <see cref="FloatingObjectSpawnerSessionComponent.TrySpawnContainer"/>
/// if grid construction is unavailable), attaches a live HUD <see cref="Se2GpsHelper.MarkerHandle"/> plus sky &amp; ground
/// flare/smoke beacons, and directs nearby hostile NPCs to contest the supplies.
/// </summary>
internal sealed class SupplyDropController
{
    private static readonly TimeSpan DescentTickInterval = TimeSpan.FromMilliseconds(33);
    private const double InitialAirDropAltitudeMeters = 78.0;
    private const double CruiseDescentSpeedMetersPerSec = 13.5;
    private const double RetroDescentSpeedMetersPerSec = 5.0;
    private const double DefaultBurnDurationSeconds = 90.0;
    private const double NpcClaimDistanceMeters = 3.2;
    private const double PlayerProximityIgnoreMeters = 25.0;
    private const int MaxActiveDrops = 2;

    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly SmokeAndWeatherDirector _smokeAndWeather;
    private readonly VirtualEffectiveHpController _virtualHp;
    private readonly ProceduralEncounterGridFactory? _gridFactory;
    private readonly Func<Action, TimeSpan, bool>? _tryEnqueueDelayed;
    private readonly List<ActiveSupplyDrop> _activeDrops = new();

    private SupplyDropSettings _settings = new();
    private DateTime? _nextAutoDropAtUtc;
    private DateTime _lastDescentTickUtc = DateTime.MinValue;
    private bool _descentLoopScheduled;
    private int _dropsSpawnedThisSession;

    public SupplyDropController(
        NpcDefinitionPatcher npcPatcher,
        SmokeAndWeatherDirector smokeAndWeather,
        VirtualEffectiveHpController virtualHp,
        ProceduralEncounterGridFactory? gridFactory = null,
        Func<Action, TimeSpan, bool>? tryEnqueueDelayed = null)
    {
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
        _smokeAndWeather = smokeAndWeather ?? throw new ArgumentNullException(nameof(smokeAndWeather));
        _virtualHp = virtualHp ?? throw new ArgumentNullException(nameof(virtualHp));
        _gridFactory = gridFactory;
        _tryEnqueueDelayed = tryEnqueueDelayed;
    }

    public int ActiveSupplyDropsCount
    {
        get
        {
            PruneInactiveDrops(null);
            return _activeDrops.Count;
        }
    }

    public void Apply(SupplyDropSettings settings, Random rng)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;

        if (!settings.Enabled)
        {
            _nextAutoDropAtUtc = null;
            return;
        }

        var intervalSec = Math.Clamp(settings.IntervalMinutes.Resolve(rng) * 60.0, 15.0, 3600.0);
        var kickoffSec = _dropsSpawnedThisSession == 0 ? Math.Min(intervalSec, 35.0) : intervalSec;
        var now = DateTime.UtcNow;
        if (!_nextAutoDropAtUtc.HasValue || (_nextAutoDropAtUtc.Value - now).TotalSeconds > intervalSec)
        {
            _nextAutoDropAtUtc = now.AddSeconds(kickoffSec);
        }
    }

    public void ProcessRuntimeTick(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading)
        {
            return;
        }

        var now = DateTime.UtcNow;
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
        var hostiles = identities is not null
            ? Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities)
            : [];

        var contestRadius = Math.Clamp(_settings.NpcContestRadiusMeters, 0.0, 350.0);

        for (var i = _activeDrops.Count - 1; i >= 0; i--)
        {
            var drop = _activeDrops[i];
            if (!Se2DefinitionHelper.IsEntityActive(drop.DropEntity))
            {
                CloseAndExtinguishDrop(serverSession, drop, clearInventory: false);
                _activeDrops.RemoveAt(i);
                continue;
            }

            // Single-burn expiry: once the signal fire burns out, extinguish beacon and despawn the supply drop pod/crate.
            if (now >= drop.BurnExpiresUtc)
            {
                CloseAndExtinguishDrop(serverSession, drop, clearInventory: true);
                _activeDrops.RemoveAt(i);
                BridgeDiagnosticsLogger.Info("SupplyDrop", "Supply Drop fire burned out; despawned pod.");
                continue;
            }

            if (drop.IsDescending)
            {
                EnsureDescentLoopIfNeeded();
                continue;
            }

            var inventories = ResolveDropInventories(serverSession, drop);
            var pastTouchdownGrace = drop.TouchdownUtc.HasValue && (now - drop.TouchdownUtc.Value).TotalSeconds >= 15.0;
            if (!HasAnyItemInInventories(inventories) && pastTouchdownGrace)
            {
                CloseAndExtinguishDrop(serverSession, drop, clearInventory: false);
                _activeDrops.RemoveAt(i);
                continue;
            }

            if (!drop.IsGridPod && Se2WorldContextScanner.TryReadWorldTransform(drop.DropEntity, out var liveWt))
            {
                drop.GroundPos = liveWt.Position;
            }

            if (contestRadius > 0.5 && hostiles.Count > 0)
            {
                if (TryProcessNpcInterception(serverSession, drop, inventories, hostiles, perception, player, contestRadius))
                {
                    CloseAndExtinguishDrop(serverSession, drop, clearInventory: false);
                    _activeDrops.RemoveAt(i);
                }
            }
        }

        if (!_settings.Enabled || !player.PlayerPosition.HasValue || _activeDrops.Count >= MaxActiveDrops)
        {
            return;
        }

        var defaultIntervalSec = Math.Clamp(_settings.IntervalMinutes.Resolve(rng) * 60.0, 15.0, 3600.0);
        _nextAutoDropAtUtc ??= now.AddSeconds(_dropsSpawnedThisSession == 0 ? Math.Min(defaultIntervalSec, 35.0) : defaultIntervalSec);
        if (now < _nextAutoDropAtUtc.Value)
        {
            return;
        }

        SpawnSupplyDropInternal(serverSession, clientSession, player, profile, overrideMinDist: null, overrideMaxDist: null, rng);
        _nextAutoDropAtUtc = DateTime.UtcNow.AddSeconds(Math.Clamp(_settings.IntervalMinutes.Resolve(rng) * 60.0, 15.0, 3600.0));
    }

    public (bool Ok, string Message) SpawnSupplyDropNow(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        JsonElement? parameters,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot spawn supply drop — no active server session or player position.");
        }

        var minDist = Se2DefinitionHelper.TryReadDouble(parameters, "minDistanceMeters");
        var maxDist = Se2DefinitionHelper.TryReadDouble(parameters, "maxDistanceMeters");

        var (ok, message) = SpawnSupplyDropInternal(serverSession, clientSession, player, profile, minDist, maxDist, rng);
        if (ok && _settings.Enabled)
        {
            _nextAutoDropAtUtc = DateTime.UtcNow.AddSeconds(Math.Clamp(_settings.IntervalMinutes.Resolve(rng) * 60.0, 15.0, 3600.0));
        }

        return (ok, message);
    }

    public void ClearActiveDrops(Session? serverSession)
    {
        foreach (var drop in _activeDrops)
        {
            CloseAndExtinguishDrop(serverSession, drop, clearInventory: true);
        }

        _activeDrops.Clear();
        SweepOrphanedSupplyDropRemnants(serverSession);
    }

    public void Reset(Session? serverSession)
    {
        ClearActiveDrops(serverSession);
        _settings = new SupplyDropSettings();
        _nextAutoDropAtUtc = null;
        _dropsSpawnedThisSession = 0;
    }

    private (bool Ok, string Message) SpawnSupplyDropInternal(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        double? overrideMinDist,
        double? overrideMaxDist,
        Random rng)
    {
        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null)
        {
            return (false, "Cannot spawn supply drop — DefinitionManager unavailable.");
        }

        var stacks = BuildSupplyCrateStacks(dm, profile.Loot, rng);
        if (stacks.Count == 0)
        {
            return (false, "Cannot spawn supply drop — no vanilla supply item definitions found.");
        }

        var minDist = Math.Clamp(overrideMinDist ?? _settings.DropMinDistanceMeters, 10.0, 350.0);
        var maxDist = Math.Clamp(overrideMaxDist ?? _settings.DropMaxDistanceMeters, minDist, 400.0);
        var distance = minDist + (rng.NextDouble() * (maxDist - minDist));

        var playerPos = player.PlayerPosition!.Value;
        var dropTransform = ResolveForwardLandingTransform(serverSession, player, playerPos, distance, rng);
        var groundPos = dropTransform.Position;
        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, groundPos, player);
        var hoverHeight = Math.Clamp(_settings.SignalHoverHeightMeters, 1.5, 25.0);

        var burnDurationSeconds = Math.Clamp(
            _settings.FireBurnDurationSeconds > 0 ? _settings.FireBurnDurationSeconds : DefaultBurnDurationSeconds,
            15.0,
            600.0);

        Entity? dropEntity = null;
        var isGridPod = false;
        var isDescending = false;

        // Primary path: bright orange lit 3D Supply Air-Drop Pod descending visibly from ~78 m altitude!
        if (_gridFactory is not null)
        {
            var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
            var podOwner = ownership is not null ? ownership.GetDefaultOwner() : default;
            var airPos = groundPos + (localUp * (_tryEnqueueDelayed is not null ? InitialAirDropAltitudeMeters : 0.45));
            var airTransform = new WorldTransform(airPos, dropTransform.Orientation);
            dropEntity = _gridFactory.BuildSupplyAirDropPod(serverSession, airTransform, podOwner, stacks);
            if (Se2DefinitionHelper.IsEntityActive(dropEntity))
            {
                isGridPod = true;
                isDescending = _tryEnqueueDelayed is not null;
                if (isDescending)
                {
                    _gridFactory.SetAirborneSplitProtection(dropEntity, true);
                    _smokeAndWeather.SpawnFlashBurst(clientSession, airPos, dropTransform.Orientation);
                }
                else
                {
                    ProceduralEncounterGridFactory.SetGridMotionType(dropEntity, BodyArgs.Motion.Static);
                }
            }
        }

        // Fallback path if GridBuilder is unavailable: floating container crate on the ground.
        if (!Se2DefinitionHelper.IsEntityActive(dropEntity))
        {
            dropEntity = TrySpawnFallbackSupplyContainer(
                serverSession,
                stacks,
                dropTransform,
                burnDurationSeconds + 10.0,
                "Supply Air-Drop",
                out var spawnError);
            if (dropEntity is null)
            {
                return (false, spawnError ?? "Cannot spawn supply drop — FloatingObjectSpawnerSessionComponent unavailable.");
            }
        }

        if (!Se2DefinitionHelper.IsEntityActive(dropEntity))
        {
            return (false, "Supply Air-Drop failed to create an active pod or container entity.");
        }

        var signalPos = groundPos + (localUp * hoverHeight);
        var orient = Se2DefinitionHelper.CreateOrientedTransform(signalPos, signalPos + localUp, localUp).Orientation;

        ParticleEffectHandle? fireHandle = null;
        ParticleEffectHandle? smokeHandle = null;
        if (!isDescending)
        {
            (fireHandle, smokeHandle) = _smokeAndWeather.SpawnSingleBurnSupplyBeacon(
                clientSession,
                signalPos,
                orient,
                burnDurationSeconds,
                smokeScale: 0.85f);
        }

        var hudMarker = Se2GpsHelper.TryCreateMarker(
            serverSession,
            "SUPPLY AIR-DROP",
            "Contested Supply Air-Drop — loot cargo pod before hostile patrols intercept it.",
            isDescending ? groundPos + (localUp * InitialAirDropAltitudeMeters) : signalPos,
            new ColorSRGB(1f, 0.72f, 0.12f, 1f),
            attachToEntity: dropEntity,
            entityOffset: new Vector3(0f, 2.4f, 0f),
            removeWithEntity: true);

        var now = DateTime.UtcNow;
        var drop = new ActiveSupplyDrop(
            DropEntity: dropEntity!,
            IsGridPod: isGridPod,
            IsDescending: isDescending,
            TouchdownUtc: isDescending ? null : now,
            GroundPos: groundPos,
            LocalUp: localUp,
            HoverHeightMeters: hoverHeight,
            BurnDurationSeconds: burnDurationSeconds,
            BurnExpiresUtc: now.AddSeconds(burnDurationSeconds + (isDescending ? 10.0 : 0.0)),
            ClientSession: clientSession,
            LootStacks: stacks,
            FireHandle: fireHandle,
            SmokeHandle: smokeHandle,
            HudMarker: hudMarker);

        _activeDrops.Add(drop);
        _dropsSpawnedThisSession++;

        if (isDescending)
        {
            EnsureDescentLoopIfNeeded();
        }

        BridgeDiagnosticsLogger.Info(
            "SupplyDrop",
            $"Launched Supply Air-Drop {Math.Round(distance)} m ahead (gridPod={isGridPod}, descending={isDescending}, stacks={stacks.Count}, HUDMarker={hudMarker is not null}).");

        return (true, $"Supply Air-Drop descending {Math.Round(distance)} m ahead ({burnDurationSeconds:0}s signal burn).");
    }

    private static WorldTransform ResolveForwardLandingTransform(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Vector3D playerPos,
        double distance,
        Random rng)
    {
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);

        // Bias strongly into the player's forward viewing cone (+/- 50 deg ahead of CameraForward) so the player sees it drop out of the sky!
        var baseAngle = (rng.NextDouble() - 0.5) * 1.75;
        WorldTransform fallback = default;

        for (var attempt = 0; attempt < 8; attempt++)
        {
            var angle = attempt == 0
                ? baseAngle
                : baseAngle + ((attempt % 2 == 1 ? 1 : -1) * (attempt * 0.38));
            var candidateWt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
                serverSession,
                player,
                playerPos,
                playerPos,
                Math.Cos(angle) * distance,
                Math.Sin(angle) * distance,
                heightAboveSurface: 0.45);
            if (attempt == 0)
            {
                fallback = candidateWt;
            }

            var grids = Se2WorldContextScanner.CollectWorldGridCandidates(coreScene, serverSession, candidateWt.Position, ownership, player.LocalOwnerId);
            var blockedByGrid = false;
            foreach (var g in grids)
            {
                if ((g.DistanceMeters ?? double.PositiveInfinity) <= 7.5)
                {
                    blockedByGrid = true;
                    break;
                }
            }

            if (!blockedByGrid)
            {
                return candidateWt;
            }
        }

        return fallback;
    }

    private void EnsureDescentLoopIfNeeded()
    {
        if (_descentLoopScheduled || _tryEnqueueDelayed is null) return;
        var hasDescending = false;
        foreach (var d in _activeDrops)
        {
            if (d.IsDescending)
            {
                hasDescending = true;
                break;
            }
        }

        if (!hasDescending) return;
        _lastDescentTickUtc = DateTime.UtcNow;
        if (_tryEnqueueDelayed(TickSupplyPodDescentOnGameThread, DescentTickInterval))
        {
            _descentLoopScheduled = true;
        }
    }

    private void TickSupplyPodDescentOnGameThread()
    {
        _descentLoopScheduled = false;
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - _lastDescentTickUtc).TotalSeconds, 0.01, 0.25);
        _lastDescentTickUtc = now;

        var serverSession = Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());
        var anyStillDescending = false;
        for (var i = _activeDrops.Count - 1; i >= 0; i--)
        {
            var drop = _activeDrops[i];
            if (!drop.IsDescending) continue;

            if (!Se2DefinitionHelper.IsEntityActive(drop.DropEntity))
            {
                drop.IsDescending = false;
                continue;
            }

            var wtComp = Se2DefinitionHelper.FindComponentOnEntity<WorldTransformComponent>(drop.DropEntity);
            if (wtComp is null)
            {
                drop.IsDescending = false;
                continue;
            }

            var curPos = wtComp.WorldTransform.Position;
            var agl = Vector3D.Dot(curPos - drop.GroundPos, drop.LocalUp);

            if (agl > 0.45)
            {
                if (drop.IsGridPod)
                {
                    ProceduralEncounterGridFactory.RepairAllBlockFractures(serverSession, drop.DropEntity);
                    _gridFactory?.DespawnSplitChildren(serverSession, drop.DropEntity);
                }

                var speed = agl <= 18.0 ? RetroDescentSpeedMetersPerSec : CruiseDescentSpeedMetersPerSec;
                var nextPos = curPos - (drop.LocalUp * Math.Min(agl - 0.40, speed * dt));
                wtComp.WorldTransform = new WorldTransform(nextPos, wtComp.WorldTransform.Orientation);
                anyStillDescending = true;
                continue;
            }

            // Touchdown! Snap cleanly onto landing pad height, lock pod as Static on the ground (releasing airborne
            // split protection), re-verify or re-seed pod cargo (with ground crate fallback), and ignite beacon.
            var landedPos = drop.GroundPos + (drop.LocalUp * 0.45);
            wtComp.WorldTransform = new WorldTransform(landedPos, wtComp.WorldTransform.Orientation);
            if (drop.IsGridPod)
            {
                ProceduralEncounterGridFactory.RepairAllBlockFractures(serverSession, drop.DropEntity);
                _gridFactory?.DespawnSplitChildren(serverSession, drop.DropEntity);
                _gridFactory?.SetAirborneSplitProtection(drop.DropEntity, false);
                ProceduralEncounterGridFactory.SetGridMotionType(drop.DropEntity, BodyArgs.Motion.Static);
            }

            drop.GroundPos = landedPos;
            drop.IsDescending = false;
            drop.TouchdownUtc ??= now;

            if (serverSession is not null && !serverSession.IsUnloading && drop.IsGridPod && drop.LootStacks.Count > 0)
            {
                var invs = ResolveDropInventories(serverSession, drop);
                if (!HasAnyItemInInventories(invs))
                {
                    ProceduralEncounterGridFactory.SeedGridCargo(serverSession, drop.DropEntity, drop.LootStacks);
                    invs = ResolveDropInventories(serverSession, drop);
                }

                if (!HasAnyItemInInventories(invs))
                {
                    var crateEntity = TrySpawnFallbackSupplyContainer(
                        serverSession,
                        drop.LootStacks,
                        new WorldTransform(landedPos + (drop.LocalUp * 0.55), wtComp.WorldTransform.Orientation),
                        drop.BurnDurationSeconds + 15.0,
                        "Supply Air-Drop Crate",
                        out _);
                    if (Se2DefinitionHelper.IsEntityActive(crateEntity))
                    {
                        var oldPod = drop.DropEntity;
                        Se2GpsHelper.TryRemoveMarker(drop.HudMarker);
                        drop.DropEntity = crateEntity!;
                        drop.IsGridPod = false;
                        drop.HudMarker = Se2GpsHelper.TryCreateMarker(
                            serverSession,
                            "SUPPLY AIR-DROP",
                            "Contested Supply Air-Drop — loot supply crate before hostile patrols intercept it.",
                            landedPos + (drop.LocalUp * drop.HoverHeightMeters),
                            new ColorSRGB(1f, 0.72f, 0.12f, 1f),
                            attachToEntity: crateEntity,
                            entityOffset: new Vector3(0f, 1.4f, 0f),
                            removeWithEntity: true);
                        _gridFactory?.DespawnGrid(serverSession, oldPod);
                        BridgeDiagnosticsLogger.Warn("SupplyDrop", "Pod grid inventory empty after touchdown re-seed; deployed floating Supply Air-Drop Crate fallback.");
                    }
                }
            }

            var signalPos = landedPos + (drop.LocalUp * drop.HoverHeightMeters);
            var orient = Se2DefinitionHelper.CreateOrientedTransform(signalPos, signalPos + drop.LocalUp, drop.LocalUp).Orientation;
            _smokeAndWeather.SpawnFlashBurst(drop.ClientSession, landedPos + (drop.LocalUp * 1.2), wtComp.WorldTransform.Orientation);
            var (fireHandle, smokeHandle) = _smokeAndWeather.SpawnSingleBurnSupplyBeacon(
                drop.ClientSession,
                signalPos,
                orient,
                drop.BurnDurationSeconds,
                smokeScale: 0.85f);
            drop.FireHandle = fireHandle;
            drop.SmokeHandle = smokeHandle;
        }

        if (anyStillDescending)
        {
            EnsureDescentLoopIfNeeded();
        }
    }

    private static List<InventoryComponent> ResolveDropInventories(Session serverSession, ActiveSupplyDrop drop)
    {
        if (drop.IsGridPod)
        {
            return ProceduralEncounterGridFactory.FindComponentsOnGrid<InventoryComponent>(serverSession, drop.DropEntity);
        }

        return Se2DefinitionHelper.FindAllComponentsOnEntity<InventoryComponent>(drop.DropEntity);
    }

    private static bool HasAnyItemInInventories(IReadOnlyList<InventoryComponent> inventories)
    {
        foreach (var inv in inventories)
        {
            try
            {
                if (inv.HasAnyItem())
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

    private bool TryProcessNpcInterception(
        Session serverSession,
        ActiveSupplyDrop drop,
        IReadOnlyList<InventoryComponent> inventories,
        IReadOnlyList<CharacterLifeComponent> hostiles,
        PerceptionSessionComponent? perception,
        Se2WorldContextScanner.PlayerContextInfo player,
        double contestRadius)
    {
        var contenders = new List<(Entity Npc, double Dist)>();

        foreach (var life in hostiles)
        {
            var npc = life.Entity;
            if (npc is null || !Se2WorldContextScanner.TryReadWorldTransform(npc, out var npcWt))
            {
                continue;
            }

            var distToCrate = Se2DefinitionHelper.DistanceBetween(npcWt.Position, drop.GroundPos);
            if (distToCrate <= NpcClaimDistanceMeters)
            {
                TransferDropLootToNpc(inventories, npc);
                try
                {
                    life.Heal(life.MaxHealth);
                }
                catch
                {
                }

                _virtualHp.RegisterOrUpdateNpc(npc, 1.5f);
                BridgeDiagnosticsLogger.Info("SupplyDrop", "Hostile NPC intercepted Supply Air-Drop!");
                return true;
            }

            if (distToCrate > contestRadius)
            {
                continue;
            }

            if (player.PlayerPosition.HasValue &&
                Se2DefinitionHelper.DistanceBetween(npcWt.Position, player.PlayerPosition.Value) <= PlayerProximityIgnoreMeters)
            {
                continue;
            }

            var percState = perception?.GetPerceptionState(npc);
            if (percState is not null && percState.TakingFire)
            {
                continue;
            }

            contenders.Add((npc, distToCrate));
        }

        if (contenders.Count == 0)
        {
            return false;
        }

        contenders.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        var limit = Math.Min(3, contenders.Count);
        for (var c = 0; c < limit; c++)
        {
            Se2DefinitionHelper.TryWriteInitialThreat(contenders[c].Npc, serverSession, drop.GroundPos, durationSeconds: 8.0);
        }

        return false;
    }

    private static void TransferDropLootToNpc(IReadOnlyList<InventoryComponent> inventories, Entity npc)
    {
        try
        {
            foreach (var containerInv in inventories)
            {
                var itemsCopy = new List<ItemStack>();
                foreach (var item in containerInv.Items)
                {
                    if (item.Definition is not null && item.Amount > FixedPoint.Zero)
                    {
                        itemsCopy.Add(item);
                    }
                }

                foreach (var stack in itemsCopy)
                {
                    Se2DefinitionHelper.TryAddItemToCompatibleInventory(npc, stack);
                }

                containerInv.RemoveAllItems();
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("SupplyDrop", "Failed transferring supply drop contents to intercepting NPC.", ex);
        }
    }

    private static Entity? TrySpawnFallbackSupplyContainer(
        Session serverSession,
        IReadOnlyList<ItemStack> stacks,
        WorldTransform transform,
        double lifetimeSeconds,
        string containerName,
        out string? errorMessage)
    {
        errorMessage = null;
        var floatingSpawner = Se2WorldContextScanner.TryFindComponent<FloatingObjectSpawnerSessionComponent>(serverSession);
        if (floatingSpawner is null)
        {
            errorMessage = "Cannot spawn supply drop — FloatingObjectSpawnerSessionComponent unavailable.";
            return null;
        }

        var serializableStacks = new List<InventoryObjectBuilder.ItemStackSerializable>(stacks.Count);
        foreach (var stack in stacks)
        {
            serializableStacks.Add(new InventoryObjectBuilder.ItemStackSerializable(stack));
        }

        try
        {
            return floatingSpawner.TrySpawnContainer(new IFloatingObjectSpawner.ContainerParameters
            {
                Items = serializableStacks,
                Transform = transform,
                ContainerName = containerName,
                OverrideDespawnTime = TimeSpan.FromSeconds(Math.Max(30.0, lifetimeSeconds))
            });
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("SupplyDrop", "TrySpawnContainer threw an exception.", ex);
            errorMessage = $"Failed spawning supply drop container: {ex.Message}";
            return null;
        }
    }

    private void CloseAndExtinguishDrop(Session? serverSession, ActiveSupplyDrop drop, bool clearInventory)
    {
        _smokeAndWeather.ExtinguishSupplyBeacon(drop.FireHandle, drop.SmokeHandle, killParticlesImmediately: true);
        drop.FireHandle = null;
        drop.SmokeHandle = null;
        Se2GpsHelper.TryRemoveMarker(drop.HudMarker);
        drop.HudMarker = null;

        try
        {
            if (drop.IsGridPod && _gridFactory is not null)
            {
                _gridFactory.SetAirborneSplitProtection(drop.DropEntity, false);
                _gridFactory.DespawnSplitChildren(serverSession, drop.DropEntity);
            }

            if (Se2DefinitionHelper.IsEntityActive(drop.DropEntity))
            {
                if (clearInventory && serverSession is not null)
                {
                    foreach (var inv in ResolveDropInventories(serverSession, drop))
                    {
                        try { inv.RemoveAllItems(); } catch { }
                    }
                }

                if (drop.IsGridPod && _gridFactory is not null)
                {
                    _gridFactory.DespawnGrid(serverSession, drop.DropEntity);
                }
                else
                {
                    Se2DefinitionHelper.SafeCloseServerEntity(serverSession, drop.DropEntity);
                }
            }
        }
        catch
        {
        }
    }

    private static List<ItemStack> BuildSupplyCrateStacks(DefinitionManager dm, LootDropSettings loot, Random rng)
    {
        var stacks = new List<ItemStack>(5);

        var medCount = Math.Max(2, RollCount(loot.MedkitMinStack, loot.MedkitMaxStack, 3, rng));
        var fuelCount = Math.Max(2, RollCount(loot.JetpackFuelMinStack, loot.JetpackFuelMaxStack, 3, rng));
        var batCount = Math.Max(2, RollCount(loot.SuitBatteryMinStack, loot.SuitBatteryMaxStack, 3, rng));
        var ammoCount = Math.Max(4, RollCount(loot.AmmoMinStack, loot.AmmoMaxStack, 6, rng));

        TryAddStack(stacks, dm, Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall, medCount);
        TryAddStack(stacks, dm, Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank, fuelCount);
        TryAddStack(stacks, dm, Se2DefinitionHelper.VanillaGuids.ConsumableSuitBattery, batCount);
        TryAddStack(stacks, dm, Se2DefinitionHelper.VanillaGuids.RifleAmmoItem, ammoCount);
        Se2DefinitionHelper.AppendCrateBonusLootStacks(dm, loot, rng, stacks, guaranteedSchematic: false);

        return stacks;
    }

    private static int RollCount(int minStack, int maxStack, int fallback, Random rng)
    {
        var lo = Math.Clamp(minStack, 0, 20);
        var hi = Math.Clamp(Math.Max(lo, maxStack), lo, 20);
        if (hi <= 0) return fallback;
        return hi > lo ? rng.Next(lo, hi + 1) : lo;
    }

    private static void TryAddStack(List<ItemStack> target, DefinitionManager dm, Guid itemGuid, int count)
    {
        if (count <= 0) return;
        if (Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, itemGuid) is { } def)
        {
            target.Add(new ItemStack(def, FixedPoint.MultiplySafe(FixedPoint.One, count)));
        }
    }

    private static void SweepOrphanedSupplyDropRemnants(Session? serverSession)
    {
        if (serverSession is null || serverSession.IsUnloading)
        {
            return;
        }

        try
        {
            var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
            var clientSession = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
            var player = Se2WorldContextScanner.ResolvePlayerContext(coreScene, clientSession, serverSession);
            var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
            var grids = Se2WorldContextScanner.CollectWorldGridCandidates(
                coreScene,
                serverSession,
                player.PlayerPosition,
                ownership,
                player.LocalOwnerId);
            foreach (var grid in grids)
            {
                if (grid.IsOwnedByLocalPlayer || grid.Entity is null)
                {
                    continue;
                }

                var debugName = grid.Entity.DebugName ?? string.Empty;
                var displayName = grid.DisplayName ?? string.Empty;
                if (debugName.StartsWith("CD_Supply Air-Drop", StringComparison.OrdinalIgnoreCase) ||
                    displayName.StartsWith("Supply Air-Drop", StringComparison.OrdinalIgnoreCase) ||
                    ProceduralEncounterGridFactory.IsOrphanedKinematicSplitDebris(grid.Entity))
                {
                    Se2DefinitionHelper.SafeCloseServerEntity(serverSession, grid.Entity);
                }
            }
        }
        catch
        {
        }
    }

    private void PruneInactiveDrops(Session? serverSession)
    {
        for (var i = _activeDrops.Count - 1; i >= 0; i--)
        {
            var drop = _activeDrops[i];
            if (!Se2DefinitionHelper.IsEntityActive(drop.DropEntity))
            {
                _smokeAndWeather.ExtinguishSupplyBeacon(drop.FireHandle, drop.SmokeHandle, killParticlesImmediately: true);
                Se2GpsHelper.TryRemoveMarker(drop.HudMarker);
                _activeDrops.RemoveAt(i);
            }
        }
    }

    private sealed class ActiveSupplyDrop(
        Entity DropEntity,
        bool IsGridPod,
        bool IsDescending,
        DateTime? TouchdownUtc,
        Vector3D GroundPos,
        Vector3D LocalUp,
        double HoverHeightMeters,
        double BurnDurationSeconds,
        DateTime BurnExpiresUtc,
        Session? ClientSession,
        IReadOnlyList<ItemStack> LootStacks,
        ParticleEffectHandle? FireHandle,
        ParticleEffectHandle? SmokeHandle,
        Se2GpsHelper.MarkerHandle? HudMarker)
    {
        public Entity DropEntity { get; set; } = DropEntity;
        public bool IsGridPod { get; set; } = IsGridPod;
        public bool IsDescending { get; set; } = IsDescending;
        public DateTime? TouchdownUtc { get; set; } = TouchdownUtc;
        public Vector3D GroundPos { get; set; } = GroundPos;
        public Vector3D LocalUp { get; } = LocalUp;
        public double HoverHeightMeters { get; } = HoverHeightMeters;
        public double BurnDurationSeconds { get; } = BurnDurationSeconds;
        public DateTime BurnExpiresUtc { get; } = BurnExpiresUtc;
        public Session? ClientSession { get; } = ClientSession;
        public IReadOnlyList<ItemStack> LootStacks { get; } = LootStacks;
        public ParticleEffectHandle? FireHandle { get; set; } = FireHandle;
        public ParticleEffectHandle? SmokeHandle { get; set; } = SmokeHandle;
        public Se2GpsHelper.MarkerHandle? HudMarker { get; set; } = HudMarker;
    }
}
