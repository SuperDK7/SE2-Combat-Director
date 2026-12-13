namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.AI.NPC;
using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.Game2.Simulation.GameSystems.Explosions;
using Keen.Game2.Simulation.GameSystems.FloatingObjects;
using Keen.Game2.Simulation.GameSystems.GameTimes;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.AI.BehaviorTree.Definitions;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Audio;
using SE2CombatDirector.Contracts.Calculations;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Serialization;

/// <summary>
/// Orchestrates Phase 7 planetary operations (Decisions D7-1, D7-3, D7-5, D7-7, D7-9, D7-10):
/// - Long-range Expedition Crashed Supply Pods &amp; Derelict Satellites (1.5-3.5 km) with salvage squads
/// - Surface Convoy Escort &amp; Ambush (33 ms terrain-snapped movement + seated Commander)
/// - Forward Enemy Command Bunkers dispatching scouting parties until Antenna destroyed/captured
/// - Emergency Evacuation / Meltdown Extraction countdown &amp; Safe Zone
/// - VIP / Downed SPERA Pilot Rescue with automatic vehicle passenger-seat boarding
/// - Descending Orbital Drop-Pods deploying enemy squads on touchdown
/// </summary>
internal sealed class WorldOperationsDirector
{
    private static readonly TimeSpan MotionTickInterval = TimeSpan.FromMilliseconds(33);

    private readonly VanillaDefinitionSnapshotStore _snapshots;
    private readonly ProceduralEncounterGridFactory _gridFactory;
    private readonly GridCaptureController _captureController;
    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly SmokeAndWeatherDirector _smokeAndWeather;
    private readonly VirtualEffectiveHpController _virtualHp;
    private readonly Func<Action, TimeSpan, bool> _tryEnqueueDelayed;

    private readonly List<ExpeditionDropState> _expeditionDrops = new();
    private readonly List<ConvoyState> _convoys = new();
    private readonly List<EnemyBunkerState> _bunkers = new();
    private readonly List<VipRescueState> _vipRescues = new();
    private readonly List<DropPodState> _dropPods = new();
    private readonly object _blackoutSync = new();
    private readonly List<PowerableBlockComponent> _blackoutDisabledBlocks = new();

    private EvacuationState? _evacuation;
    private Se2GpsHelper.MarkerHandle? _postEvacuationCoreMarker;
    private int _evacuationGeneration;
    private DateTime? _meltdownClimaxUntilUtc;
    private DateTime? _blackoutRestoreAtUtc;
    private WorldOperationsSettings _settings = new();
    private LootDropSettings _lootSettings = new();
    private bool _motionLoopScheduled;
    private DateTime _lastMotionTickUtc = DateTime.UtcNow;

    private DateTime? _nextExpeditionAtUtc;
    private DateTime? _nextConvoyAtUtc;
    private DateTime? _nextBunkerCheckAtUtc;
    private DateTime? _nextVipAtUtc;
    private DateTime? _nextLandingPodAtUtc;

    public WorldOperationsDirector(
        VanillaDefinitionSnapshotStore snapshots,
        ProceduralEncounterGridFactory gridFactory,
        GridCaptureController captureController,
        NpcDefinitionPatcher npcPatcher,
        SmokeAndWeatherDirector smokeAndWeather,
        VirtualEffectiveHpController virtualHp,
        Func<Action, TimeSpan, bool> tryEnqueueDelayed)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _gridFactory = gridFactory ?? throw new ArgumentNullException(nameof(gridFactory));
        _captureController = captureController ?? throw new ArgumentNullException(nameof(captureController));
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
        _smokeAndWeather = smokeAndWeather ?? throw new ArgumentNullException(nameof(smokeAndWeather));
        _virtualHp = virtualHp ?? throw new ArgumentNullException(nameof(virtualHp));
        _tryEnqueueDelayed = tryEnqueueDelayed ?? throw new ArgumentNullException(nameof(tryEnqueueDelayed));
    }

    public int ActiveObjectivesCount
    {
        get
        {
            var count = _expeditionDrops.Count + _convoys.Count + _bunkers.Count + _vipRescues.Count + _dropPods.Count;
            if (_evacuation is not null) count++;
            return count;
        }
    }

    public double? EvacuationCountdownSeconds => _evacuation is null
        ? null
        : Math.Max(0.0, (_evacuation.DeadlineUtc - DateTime.UtcNow).TotalSeconds);

    public bool IsHighIntensityOperationActive =>
        _evacuation is not null ||
        (_meltdownClimaxUntilUtc.HasValue && DateTime.UtcNow < _meltdownClimaxUntilUtc.Value) ||
        _convoys.Count > 0 ||
        _vipRescues.Count > 0 ||
        _dropPods.Count > 0;

    public event Action<int, string>? RequisitionEarned;

    public event Action<string>? TacticalCueRaised;

    public event Action<Entity>? VipPromotedToWingman;

    public void Apply(WorldOperationsSettings settings, Random rng, LootDropSettings? lootSettings = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        if (lootSettings is not null)
        {
            _lootSettings = lootSettings;
        }

        var now = DateTime.UtcNow;
        _nextExpeditionAtUtc = settings.ExpeditionDrops.Enabled
            ? (_nextExpeditionAtUtc ?? now.AddSeconds(Math.Min(35.0, Math.Clamp(settings.ExpeditionDrops.IntervalMinutes.Resolve(rng) * 60.0, 20.0, 3600.0))))
            : null;
        _nextConvoyAtUtc = settings.Convoys.Enabled
            ? (_nextConvoyAtUtc ?? now.AddSeconds(Math.Min(45.0, Math.Clamp(settings.Convoys.IntervalMinutes.Resolve(rng) * 60.0, 20.0, 3600.0))))
            : null;
        _nextBunkerCheckAtUtc = settings.EnemyBunkers.Enabled
            ? (_nextBunkerCheckAtUtc ?? now.AddSeconds(12.0))
            : null;
        _nextVipAtUtc = settings.VipRescue.Enabled
            ? (_nextVipAtUtc ?? now.AddSeconds(Math.Min(55.0, Math.Clamp(settings.VipRescue.IntervalMinutes.Resolve(rng) * 60.0, 20.0, 3600.0))))
            : null;
        _nextLandingPodAtUtc = settings.LandingEncounters.Enabled
            ? (_nextLandingPodAtUtc ?? now.AddSeconds(Math.Min(40.0, Math.Clamp(settings.LandingEncounters.IntervalMinutes.Resolve(rng) * 60.0, 20.0, 3600.0))))
            : null;
    }

    public string? BuildActiveObjectiveSummary()
    {
        if (_evacuation is { } ev)
        {
            var rem = TimeSpan.FromSeconds(Math.Max(0.0, (ev.DeadlineUtc - DateTime.UtcNow).TotalSeconds));
            return $"EVACUATE [{rem:mm\\:ss}] -> Safe Zone";
        }

        if (_vipRescues.Count > 0)
        {
            return _vipRescues[0].VipBoarded ? "VIP Rescue: Return Pilot to Base" : "VIP Rescue: Extract Downed SPERA Pilot";
        }

        if (_convoys.Count > 0)
        {
            var c = _convoys[0];
            return c.IsFriendly ? "Escort SPERA Convoy" : "Intercept Hostile Convoy";
        }

        if (_expeditionDrops.Count > 0)
        {
            var d = _expeditionDrops[0];
            var rem = TimeSpan.FromSeconds(Math.Max(0.0, (d.DeadlineUtc - DateTime.UtcNow).TotalSeconds));
            return $"{d.Label} [{rem:mm\\:ss}]";
        }

        if (_bunkers.Count > 0)
        {
            return $"Enemy Bunkers Active: {_bunkers.Count}";
        }

        return _captureController.ActiveCaptureStatus;
    }

    public IReadOnlyList<string> BuildActiveObjectivesList()
    {
        var list = new List<string>();
        if (_evacuation is { } ev)
        {
            var rem = TimeSpan.FromSeconds(Math.Max(0.0, (ev.DeadlineUtc - DateTime.UtcNow).TotalSeconds));
            list.Add($"Emergency Evacuation: reach Safe Zone in {rem:mm\\:ss}");
        }

        foreach (var d in _expeditionDrops)
        {
            var rem = TimeSpan.FromSeconds(Math.Max(0.0, (d.DeadlineUtc - DateTime.UtcNow).TotalSeconds));
            list.Add($"{d.Label} (Salvage timer {rem:mm\\:ss})");
        }

        foreach (var c in _convoys)
        {
            list.Add(c.IsFriendly ? "Escort Friendly SPERA Convoy" : "Ambush Hostile Transport Convoy");
        }

        foreach (var v in _vipRescues)
        {
            list.Add(v.VipBoarded ? "VIP Pilot aboard — return to Base" : "Rescue Downed SPERA Pilot");
        }

        foreach (var b in _bunkers)
        {
            list.Add($"Command Bunker ({b.Name}) — destroy or capture Antenna");
        }

        if (!string.IsNullOrWhiteSpace(_captureController.ActiveCaptureStatus))
        {
            list.Add(_captureController.ActiveCaptureStatus);
        }

        return list;
    }

    public void ProcessRuntimeTick(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        bool isNighttime,
        int activePlayerAntennas,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return;
        }

        var now = DateTime.UtcNow;

        TickScheduledSpawns(serverSession, clientSession, player, profile, now, rng);
        TickExpeditionDrops(serverSession, clientSession, player, profile, now, rng);
        TickBunkers(serverSession, player, profile, isNighttime, activePlayerAntennas, now, rng);
        TickVipRescues(serverSession, clientSession, player, profile, now, rng);
        TickEvacuation(serverSession, clientSession, player, profile, now, rng);
        TickBlackoutRestore(serverSession, now);
        EnsureMotionLoopIfNeeded();
    }

    public (bool Ok, string Message) SpawnExpeditionDropNow(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot spawn expedition drop: no active server session or player position.");
        }

        if (_expeditionDrops.Count >= 2)
        {
            return (true, "Two expedition drops are already active on radar.");
        }

        var dm = Singleton<DefinitionManager>.Instance;
        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        if (dm is null || ownership is null || identities is null)
        {
            return (false, "Required SE2 services unavailable for expedition drop.");
        }

        var distMeters = Math.Clamp(_settings.ExpeditionDrops.DistanceKilometers.Resolve(rng) * 1000.0, 200.0, 15000.0);
        var angle = rng.NextDouble() * Math.PI * 2.0;
        var anchor = _npcPatcher.ResolvedBaseCenterPosition ?? player.PlayerPosition.Value;
        var dropTransform = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
            serverSession,
            player,
            anchor,
            anchor,
            Math.Cos(angle) * distMeters,
            Math.Sin(angle) * distMeters,
            heightAboveSurface: 0.4);

        var loot = BuildHighTierLootList(dm, profile.Loot, multiplier: 3, rng: rng);
        var isSatellite = _settings.ExpeditionDrops.IncludeDerelictSatellites && rng.Next(2) == 0;
        var label = isSatellite ? "DERELICT SATELLITE" : "CRASHED CARGO POD";
        var hostileIdentity = Se2DefinitionHelper.ResolveNpcIdentity(identities, hostile: true);
        var grid = isSatellite
            ? _gridFactory.BuildDerelictSatellite(serverSession, dropTransform, hostileIdentity, loot, "Derelict Recon Satellite")
            : _gridFactory.BuildCrashedSupplyPod(serverSession, dropTransform, hostileIdentity, loot, "Crashed Cargo Pod");

        if (grid is null)
        {
            return (false, "Failed to construct expedition grid.");
        }

        var countdownSec = Math.Clamp(_settings.ExpeditionDrops.SalvageCountdownMinutes.Resolve(rng) * 60.0, 30.0, 1800.0);
        var marker = Se2GpsHelper.TryCreateMarker(
            serverSession,
            label,
            $"High-value salvage ({Math.Round(distMeters / 1000.0, 1)} km) — claim before NPC salvage squad arrives.",
            dropTransform.Position,
            new ColorSRGB(1f, 0.78f, 0.2f, 1f),
            grid,
            new Vector3(0, 4f, 0));

        var up = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, dropTransform.Position, player);
        _smokeAndWeather.SpawnArrivalSmokeAndFlare(clientSession, dropTransform.Position + up * 2.5, dropTransform.Orientation);

        _expeditionDrops.Add(new ExpeditionDropState(
            grid,
            label,
            dropTransform.Position,
            DateTime.UtcNow.AddSeconds(countdownSec),
            SalvageSquadSpawned: false,
            marker));

        TacticalCueRaised?.Invoke("ExpeditionDrop");
        return (true, $"Spawned {label} {Math.Round(distMeters / 1000.0, 2)} km away ({Math.Round(countdownSec / 60.0, 1)} min salvage timer).");
    }

    public (bool Ok, string Message) SpawnConvoyNow(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        JsonElement? parameters,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot spawn convoy: no active server session or player position.");
        }

        if (_convoys.Count >= 1)
        {
            return (true, "An active planetary convoy is already en route.");
        }

        var dm = Singleton<DefinitionManager>.Instance;
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        var spawner = Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(serverSession);
        if (dm is null || identities is null)
        {
            return (false, "Identities or DefinitionManager unavailable.");
        }

        var requestedMode = Se2DefinitionHelper.TryReadEnum<ConvoyMissionType>(parameters, "missionType") ?? _settings.Convoys.MissionType;
        var isFriendly = requestedMode switch
        {
            ConvoyMissionType.FriendlyEscort => true,
            ConvoyMissionType.HostileAmbushTarget => false,
            _ => rng.Next(2) == 0
        };

        var routeMeters = Math.Clamp(_settings.Convoys.RouteLengthKilometers.Resolve(rng) * 1000.0, 400.0, 15000.0);
        var midOffset = Math.Clamp(routeMeters * 0.35, 350.0, 1400.0);
        var bearing = rng.NextDouble() * Math.PI * 2.0;
        var perp = bearing + (Math.PI * 0.5);
        var center = _npcPatcher.ResolvedBaseCenterPosition ?? player.PlayerPosition.Value;

        var upCenter = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, center, player);
        var (fwd, right) = Se2DefinitionHelper.BuildTangentFrame(upCenter);
        var midPoint = center + (fwd * Math.Cos(perp) + right * Math.Sin(perp)) * midOffset;
        var dirVec = fwd * Math.Cos(bearing) + right * Math.Sin(bearing);

        var startCandidate = midPoint - dirVec * (routeMeters * 0.5);
        var endCandidate = midPoint + dirVec * (routeMeters * 0.5);

        var startUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, startCandidate, player);
        var endUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, endCandidate, player);
        var startPos = Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, startCandidate, startCandidate, startUp, 300.0, out var sSnap)
            ? sSnap + startUp * 0.8
            : startCandidate;
        var endPos = Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, endCandidate, endCandidate, endUp, 300.0, out var eSnap)
            ? eSnap + endUp * 0.8
            : endCandidate;

        var startTransform = Se2DefinitionHelper.CreateOrientedTransform(startPos, endPos, startUp);
        var owner = Se2DefinitionHelper.ResolveNpcIdentity(identities, hostile: !isFriendly);
        var cargo = BuildHighTierLootList(dm, profile.Loot, multiplier: 4, rng: rng, guaranteedSchematic: !isFriendly);
        var grid = _gridFactory.BuildConvoyTransportRover(
            serverSession,
            startTransform,
            owner,
            cargo,
            isFriendly,
            isFriendly ? "SPERA Supply Convoy" : "Renegade Armored Convoy");

        if (grid is null)
        {
            return (false, "Failed to construct convoy rover grid.");
        }

        if (!isFriendly)
        {
            _captureController.RegisterCapturableGrid(grid, "Renegade Convoy Rover");
        }

        var marker = Se2GpsHelper.TryCreateMarker(
            serverSession,
            isFriendly ? "ESCORT: SPERA CONVOY" : "AMBUSH: HOSTILE CONVOY",
            isFriendly ? "Protect the SPERA convoy until it reaches the extraction depot." : "Intercept and capture or loot the hostile supply convoy!",
            startPos,
            isFriendly ? new ColorSRGB(0.25f, 0.85f, 1f, 1f) : new ColorSRGB(1f, 0.35f, 0.25f, 1f),
            grid,
            new Vector3(0, 4.5f, 0));

        // Seat a Commander inside the Control Seat if possible
        Entity? commander = null;
        if (spawner is not null)
        {
            var pilotPrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(
                dm,
                isFriendly ? Se2DefinitionHelper.VanillaGuids.SperaMaleNpcPrefab : Se2DefinitionHelper.VanillaGuids.BoatmanMalePrefab);
            var riflePrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleServerPrefab);
            var bt = Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PatrolAndRestBt);
            if (pilotPrefab is not null && riflePrefab is not null && bt is not null)
            {
                var pilotWt = startTransform;
                var spawned = spawner.SpawnNPC(pilotPrefab, in pilotWt, !isFriendly, bt, "CD_ConvoyCommander", riflePrefab);
                if (Se2DefinitionHelper.IsEntityActive(spawned.Character))
                {
                    commander = spawned.Character;
                    Se2DefinitionHelper.SuppressFtueBarkOnNpc(commander);
                    var seats = ProceduralEncounterGridFactory.FindComponentsOnGrid<SeatComponent>(serverSession, grid);
                    foreach (var seat in seats)
                    {
                        if (Se2DefinitionHelper.IsServerSimulationSeat(serverSession, seat) &&
                            !seat.HasPilot &&
                            seat.IsFunctional &&
                            seat.CanSeat(commander))
                        {
                            Se2DefinitionHelper.TryBoardSeatOnServerThread(serverSession, seat, commander);
                            break;
                        }
                    }
                }
            }
        }

        // Spawn flanking guards
        var guardCount = Math.Clamp((int)Math.Round(_settings.Convoys.EscortGuardCount.Resolve(rng)), 0, 8);
        if (guardCount > 0 && !isFriendly)
        {
            var reqs = new List<DirectedSpawnRequest>(guardCount);
            for (var i = 0; i < guardCount; i++)
            {
                var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, startPos, endPos, (i - 1) * 4.5, 6.0, 0.3);
                reqs.Add(new DirectedSpawnRequest(wt, PluginSpawnCategory.Wave, $"CD_ConvoyGuard_{i + 1}", InitialThreatPosition: endPos));
            }

            _npcPatcher.EnqueueDirectedSpawns(reqs, serverSession, evictAmbientIfFull: true);
            _npcPatcher.TriggerImmediateDrain(serverSession, player, rng);
        }

        var speed = Math.Clamp(_settings.Convoys.ConvoySpeedMetersPerSecond.Resolve(rng), 2.0, 35.0);
        _convoys.Add(new ConvoyState(grid, commander, isFriendly, startPos, endPos, speed, marker));
        EnsureMotionLoopIfNeeded();
        TacticalCueRaised?.Invoke(isFriendly ? "FriendlyConvoy" : "HostileConvoy");

        return (true, $"Spawned {(isFriendly ? "Friendly Escort" : "Hostile Ambush")} Convoy along a {Math.Round(routeMeters / 1000.0, 1)} km route at {speed:0.#} m/s.");
    }

    public (bool Ok, string Message) SpawnEnemyBunkerNow(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot spawn command bunker: no active server session or player position.");
        }

        if (_bunkers.Count >= Math.Clamp(_settings.EnemyBunkers.MaxActiveBunkers, 1, 5))
        {
            return (true, $"Maximum active enemy bunkers ({_bunkers.Count}) already deployed.");
        }

        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        if (identities is null) return (false, "IdentitiesSessionComponent unavailable.");

        var dist = Math.Clamp(_settings.EnemyBunkers.SpawnDistanceMeters.Resolve(rng), 200.0, 6000.0);
        var angle = rng.NextDouble() * Math.PI * 2.0;
        var anchor = _npcPatcher.ResolvedBaseCenterPosition ?? player.PlayerPosition.Value;
        var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
            serverSession,
            player,
            anchor,
            anchor,
            Math.Cos(angle) * dist,
            Math.Sin(angle) * dist,
            heightAboveSurface: 0.3);

        var bunkerName = $"Renegade Outpost #{_bunkers.Count + 1}";
        var grid = _gridFactory.BuildEnemyCommandBunker(serverSession, wt, Se2DefinitionHelper.ResolveNpcIdentity(identities, hostile: true), bunkerName);
        if (grid is null) return (false, "Failed to construct enemy command bunker.");

        _captureController.RegisterCapturableGrid(grid, bunkerName);

        // Garrison defenders around bunker
        var reqs = new List<DirectedSpawnRequest>(4);
        for (var i = 0; i < 4; i++)
        {
            var gWt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, wt.Position, anchor, Math.Cos(i * 1.57) * 9.0, Math.Sin(i * 1.57) * 9.0, 0.3);
            reqs.Add(new DirectedSpawnRequest(gWt, PluginSpawnCategory.Wave, $"CD_BunkerGuard_{i + 1}", InitialThreatPosition: anchor));
        }

        _npcPatcher.EnqueueDirectedSpawns(reqs, serverSession, evictAmbientIfFull: true);
        _npcPatcher.TriggerImmediateDrain(serverSession, player, rng);

        var marker = Se2GpsHelper.TryCreateMarker(
            serverSession,
            $"ENEMY BUNKER: {bunkerName}",
            "Destroy or capture the Command Antenna to stop enemy scouting patrols.",
            wt.Position,
            new ColorSRGB(0.95f, 0.25f, 0.25f, 1f),
            grid,
            new Vector3(0, 5f, 0));

        var scoutInterval = Math.Clamp(_settings.EnemyBunkers.ScoutIntervalMinutes.Resolve(rng) * 60.0, 30.0, 3600.0);
        _bunkers.Add(new EnemyBunkerState(grid, bunkerName, wt.Position, DateTime.UtcNow.AddSeconds(Math.Min(45.0, scoutInterval)), marker));
        TacticalCueRaised?.Invoke("EnemyBunker");

        return (true, $"Constructed {bunkerName} {Math.Round(dist)} m away with garrison & Command Antenna.");
    }

    public (bool Ok, string Message) RevealNearestBunkerMarker(Session serverSession)
    {
        if (_bunkers.Count == 0) return (false, "No active bunkers.");
        var b = _bunkers[0];
        if (b.Marker is null)
        {
            b.Marker = Se2GpsHelper.TryCreateMarker(
                serverSession,
                $"ENEMY BUNKER: {b.Name}",
                "Intel decrypted from eliminated Recon Scout.",
                b.Position,
                new ColorSRGB(1f, 0.3f, 0.2f, 1f),
                b.GridEntity,
                new Vector3(0, 5f, 0));
        }

        return (true, $"Revealed {b.Name}.");
    }

    public (bool Ok, string Message) StartEvacuationNow(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng,
        JsonElement? parameters = null)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot start evacuation: no active server session or player position.");
        }

        if (_evacuation is not null)
        {
            return (true, "Emergency Evacuation is already underway!");
        }

        if (parameters is { ValueKind: JsonValueKind.Object } root &&
            root.TryGetProperty("evacuation", out var evacProp) &&
            evacProp.ValueKind == JsonValueKind.Object)
        {
            try
            {
                var parsedEvac = JsonSerializer.Deserialize<EmergencyEvacuationSettings>(evacProp.GetRawText(), CombatJsonOptions.Default);
                if (parsedEvac is not null)
                {
                    _settings = _settings with
                    {
                        Evacuation = parsedEvac with
                        {
                            MeltdownBlastRadiusMeters = Math.Clamp(parsedEvac.MeltdownBlastRadiusMeters, 15.0, 80.0),
                            SubsurfaceDepthMeters = Math.Clamp(parsedEvac.SubsurfaceDepthMeters, 1.0, 15.0)
                        }
                    };
                }
            }
            catch
            {
            }
        }

        // Clean up any lingering post-evacuation core marker, fallout storm, or active blackout before starting a new sequence.
        Se2GpsHelper.TryRemoveMarker(_postEvacuationCoreMarker);
        _postEvacuationCoreMarker = null;
        _meltdownClimaxUntilUtc = null;
        _smokeAndWeather.EndMeltdownFalloutAndAftermath(serverSession, immediateKillParticles: true);
        RestoreBlackoutBlocksNow(serverSession);
        RestoreMeltdownExplosionHardnessOverrides();
        _evacuationGeneration++;

        var playerPos = player.PlayerPosition.Value;
        var coreLocalUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, playerPos, player);
        var snappedPlayerPos = Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, playerPos, playerPos, coreLocalUp, 12.0, out var snappedCore)
            ? snappedCore
            : playerPos;

        // Lock the meltdown epicenter ONCE at activation: default to exact player activation position;
        // only target nearest base center when explicitly selected via CoreCenterMode.NearestPlayerBase.
        var meltdownCorePos = _settings.Evacuation.CoreCenterMode == MeltdownCenterMode.NearestPlayerBase &&
                              _npcPatcher.ResolvedBaseCenterPosition is { } basePos
            ? basePos
            : snappedPlayerPos;

        var distMeters = Math.Clamp(_settings.Evacuation.ExtractionDistanceKilometers.Resolve(rng) * 1000.0, 300.0, 15000.0);
        var angle = rng.NextDouble() * Math.PI * 2.0;
        var zoneWt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
            serverSession,
            player,
            meltdownCorePos,
            meltdownCorePos,
            Math.Cos(angle) * distMeters,
            Math.Sin(angle) * distMeters,
            heightAboveSurface: 0.5);

        var minutes = Math.Clamp(_settings.Evacuation.CountdownMinutes.Resolve(rng), 1.0, 60.0);
        var totalSeconds = minutes * 60.0;
        var blastRadius = Math.Clamp(_settings.Evacuation.MeltdownBlastRadiusMeters, 15.0, 80.0);
        var placement = _settings.Evacuation.DetonationPlacement;
        var subsurfaceDepth = Math.Clamp(_settings.Evacuation.SubsurfaceDepthMeters, 1.0, 15.0);
        var safeZoneMarker = Se2GpsHelper.TryCreateMarker(
            serverSession,
            "EXTRACTION SAFE ZONE",
            $"Evacuate the meltdown perimeter and reach this safe zone within {minutes:0.#} min!",
            zoneWt.Position,
            new ColorSRGB(0.2f, 1f, 0.55f, 1f),
            removeWithEntity: false);

        var hardcoreMode = _settings.Evacuation.HardcoreDestroyGridOnMeltdown;
        var depthSummary = placement == MeltdownDetonationPlacement.BelowGround
            ? $"-{subsurfaceDepth:0.#} m subsurface"
            : "ground level";
        var coreDescription = hardcoreMode
            ? $"HARDCORE REACTOR MELTDOWN EPICENTER — {blastRadius:0} m blast radius ({depthSummary}) will destroy grids & terrain at T-0!"
            : $"REACTOR MELTDOWN EPICENTER — {blastRadius:0} m shockwave, fallout storm, 45 s base blackout & Omega wave at T-0!";
        var meltdownCoreMarker = Se2GpsHelper.TryCreateMarker(
            serverSession,
            "MELTDOWN CORE",
            coreDescription,
            meltdownCorePos,
            new ColorSRGB(1f, 0.18f, 0.12f, 1f),
            removeWithEntity: false);

        var safeUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, zoneWt.Position, player);
        _smokeAndWeather.SpawnArrivalSmokeAndFlare(clientSession, zoneWt.Position + safeUp * 2.0, zoneWt.Orientation);

        // Fire an immediate non-destructive ignition tremor & smoke plume at MELTDOWN CORE so activation is felt right away.
        TriggerWarningTremorAtCore(serverSession, clientSession, player, meltdownCorePos, intenseCameraShake: false, rng);

        var now = DateTime.UtcNow;
        _evacuation = new EvacuationState(
            meltdownCorePos: meltdownCorePos,
            safeZonePos: zoneWt.Position,
            extractionDistanceMeters: distMeters,
            deadlineUtc: now.AddMinutes(minutes),
            nextTremorAtUtc: now.AddSeconds(Math.Min(12.0, Math.Max(4.0, totalSeconds * 0.15))),
            safeZoneMarker: safeZoneMarker,
            meltdownCoreMarker: meltdownCoreMarker,
            announced120: totalSeconds <= 135.0,
            announced60: totalSeconds <= 70.0,
            announced30: totalSeconds <= 35.0,
            announced10: totalSeconds <= 12.0);

        BridgeDiagnosticsLogger.Info(
            "Evacuation",
            $"Started Emergency Evacuation: core=({meltdownCorePos.X:0.0},{meltdownCorePos.Y:0.0},{meltdownCorePos.Z:0.0}) [mode={_settings.Evacuation.CoreCenterMode}], radius={blastRadius:0}m, depth={depthSummary}, safeZoneDist={distMeters:0}m, countdown={minutes:0.#}m, hardcore={hardcoreMode}.");

        TacticalCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.EvacuationStarted);
        var modeLabel = hardcoreMode ? $"HARDCORE {blastRadius:0} m meltdown ({depthSummary})" : $"{blastRadius:0} m shockwave + fallout storm + 45 s blackout + Omega wave";
        return (true, $"EMERGENCY EVACUATION STARTED ({modeLabel}): Clear MELTDOWN CORE and reach Safe Zone ({Math.Round(distMeters / 1000.0, 2)} km away) in {minutes:0.#} min!");
    }

    public (bool Ok, string Message) CancelEvacuationNow()
    {
        var hadAny = _evacuation is not null ||
                     _postEvacuationCoreMarker is not null ||
                     _meltdownClimaxUntilUtc.HasValue ||
                     _smokeAndWeather.IsMeltdownFalloutStormActive;
        _evacuationGeneration++;
        _meltdownClimaxUntilUtc = null;
        _smokeAndWeather.EndMeltdownFalloutAndAftermath(serverSession: null, immediateKillParticles: false);
        RestoreMeltdownExplosionHardnessOverrides();

        if (_evacuation is not null)
        {
            Se2GpsHelper.TryRemoveMarker(_evacuation.SafeZoneMarker);
            Se2GpsHelper.TryRemoveMarker(_evacuation.MeltdownCoreMarker);
            _evacuation = null;
        }

        if (_postEvacuationCoreMarker is not null)
        {
            Se2GpsHelper.TryRemoveMarker(_postEvacuationCoreMarker);
            _postEvacuationCoreMarker = null;
        }

        if (!hadAny)
        {
            return (true, "No active evacuation countdown.");
        }

        BridgeDiagnosticsLogger.Info("Evacuation", "Cancelled active Emergency Evacuation countdown (no detonation).");
        return (true, "Cancelled active evacuation countdown.");
    }

    public (bool Ok, string Message) SpawnVipRescueNow(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot start VIP rescue: no active server session or player position.");
        }

        if (_vipRescues.Count >= 1)
        {
            return (true, "A VIP Pilot Rescue mission is already active.");
        }

        var dm = Singleton<DefinitionManager>.Instance;
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        var spawner = Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(serverSession);
        if (dm is null || identities is null || spawner is null)
        {
            return (false, "NPC Spawner or DefinitionManager unavailable.");
        }

        var distMeters = Math.Clamp(_settings.VipRescue.CrashDistanceKilometers.Resolve(rng) * 1000.0, 250.0, 12000.0);
        var angle = rng.NextDouble() * Math.PI * 2.0;
        var anchor = _npcPatcher.ResolvedBaseCenterPosition ?? player.PlayerPosition.Value;
        var crashWt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
            serverSession,
            player,
            anchor,
            anchor,
            Math.Cos(angle) * distMeters,
            Math.Sin(angle) * distMeters,
            heightAboveSurface: 0.4);

        var shuttle = _gridFactory.BuildCrashedFriendlyShuttle(serverSession, crashWt, Se2DefinitionHelper.ResolveNpcIdentity(identities, hostile: false));
        if (shuttle is null) return (false, "Failed to build crashed shuttle.");

        var vipGuid = rng.Next(2) == 0 ? Se2DefinitionHelper.VanillaGuids.SperaFemaleNpcPrefab : Se2DefinitionHelper.VanillaGuids.SperaMaleNpcPrefab;
        var vipPrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, vipGuid);
        var riflePrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleServerPrefab);
        var bt = Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PatrolAndRestBt);
        if (vipPrefab is null || riflePrefab is null || bt is null)
        {
            return (false, "SPERA Pilot prefab unavailable.");
        }

        var vipWt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, crashWt.Position, anchor, 3.0, 2.0, 0.3);
        var spawnedVip = spawner.SpawnNPC(vipPrefab, in vipWt, hostile: false, bt, "CD_VipPilot", riflePrefab);
        if (!Se2DefinitionHelper.IsEntityActive(spawnedVip.Character))
        {
            return (false, "Failed to spawn VIP Pilot NPC.");
        }

        Se2DefinitionHelper.SuppressFtueBarkOnNpc(spawnedVip.Character);
        Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(spawnedVip.Character)?.ClearPatrol();
        _virtualHp.RegisterOrUpdateNpc(spawnedVip.Character, 3.5f);

        // Spawn 3 hostile attackers harassing the crash site
        var attackers = new List<DirectedSpawnRequest>(3);
        for (var i = 0; i < 3; i++)
        {
            var aWt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, crashWt.Position, crashWt.Position, Math.Cos(i * 2.1) * 45.0, Math.Sin(i * 2.1) * 45.0, 0.3);
            attackers.Add(new DirectedSpawnRequest(aWt, PluginSpawnCategory.Wave, $"CD_CrashAttacker_{i + 1}", InitialThreatPosition: crashWt.Position));
        }

        _npcPatcher.EnqueueDirectedSpawns(attackers, serverSession, evictAmbientIfFull: true);
        _npcPatcher.TriggerImmediateDrain(serverSession, player, rng);

        var marker = Se2GpsHelper.TryCreateMarker(
            serverSession,
            "MAYDAY: DOWNED SPERA PILOT",
            "Rescue the surviving SPERA pilot and return them to Base (passenger seat supported).",
            crashWt.Position,
            new ColorSRGB(0.25f, 0.85f, 1f, 1f),
            spawnedVip.Character,
            new Vector3(0, 2.5f, 0));

        var up = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, crashWt.Position, player);
        _smokeAndWeather.SpawnArrivalSmokeAndFlare(clientSession, crashWt.Position + up * 2.0, crashWt.Orientation);

        _vipRescues.Add(new VipRescueState(shuttle, spawnedVip.Character, crashWt.Position, marker));
        TacticalCueRaised?.Invoke("VipRescue");
        return (true, $"MAYDAY: Spawned crashed SPERA Shuttle & VIP Pilot {Math.Round(distMeters / 1000.0, 2)} km away.");
    }

    public (bool Ok, string Message) SpawnLandingPodNow(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot spawn landing drop-pod: no active server session or player position.");
        }

        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        if (identities is null) return (false, "IdentitiesSessionComponent unavailable.");

        var anchor = _npcPatcher.ResolvedBaseCenterPosition ?? player.PlayerPosition.Value;
        var angle = rng.NextDouble() * Math.PI * 2.0;
        var dist = 55.0 + rng.NextDouble() * 65.0;
        var groundWt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, anchor, anchor, Math.Cos(angle) * dist, Math.Sin(angle) * dist, 0.35);
        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, groundWt.Position, player);
        var airPos = groundWt.Position + localUp * 110.0;
        var airWt = new WorldTransform(airPos, groundWt.Orientation);

        var pod = _gridFactory.BuildOrbitalDropPod(serverSession, airWt, Se2DefinitionHelper.ResolveNpcIdentity(identities, hostile: true));
        if (pod is null) return (false, "Failed to construct orbital drop-pod.");
        _gridFactory.SetAirborneSplitProtection(pod, true);

        var squadSize = Math.Clamp((int)Math.Round(_settings.LandingEncounters.SquadSize.Resolve(rng)), 1, 12);
        var marker = Se2GpsHelper.TryCreateMarker(
            serverSession,
            "INCOMING DROP POD",
            "Hostile orbital assault pod inbound!",
            groundWt.Position,
            new ColorSRGB(1f, 0.32f, 0.15f, 1f),
            pod,
            new Vector3(0, 2f, 0));

        _dropPods.Add(new DropPodState(pod, groundWt.Position, localUp, anchor, squadSize, marker));
        EnsureMotionLoopIfNeeded();
        TacticalCueRaised?.Invoke(SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.DropPodsAndAirborne);
        return (true, $"Launched Orbital Drop-Pod carrying {squadSize} raiders ({Math.Round(dist)} m away).");
    }

    public void Reset(Session? serverSession)
    {
        foreach (var d in _expeditionDrops) Se2GpsHelper.TryRemoveMarker(d.Marker);
        _expeditionDrops.Clear();

        foreach (var c in _convoys)
        {
            Se2GpsHelper.TryRemoveMarker(c.Marker);
            if (c.Commander is not null && serverSession is not null && Se2DefinitionHelper.IsEntityActive(c.Commander))
            {
                Se2DefinitionHelper.SafeCloseServerEntity(serverSession, c.Commander);
            }
        }
        _convoys.Clear();

        foreach (var b in _bunkers) Se2GpsHelper.TryRemoveMarker(b.Marker);
        _bunkers.Clear();

        foreach (var v in _vipRescues)
        {
            Se2GpsHelper.TryRemoveMarker(v.Marker);
            if (serverSession is not null && Se2DefinitionHelper.IsEntityActive(v.VipEntity))
            {
                Se2DefinitionHelper.SafeCloseServerEntity(serverSession, v.VipEntity);
            }
        }
        _vipRescues.Clear();

        foreach (var p in _dropPods) Se2GpsHelper.TryRemoveMarker(p.Marker);
        _dropPods.Clear();

        _evacuationGeneration++;
        _meltdownClimaxUntilUtc = null;
        _smokeAndWeather.EndMeltdownFalloutAndAftermath(serverSession, immediateKillParticles: true);
        if (_evacuation is not null)
        {
            Se2GpsHelper.TryRemoveMarker(_evacuation.SafeZoneMarker);
            Se2GpsHelper.TryRemoveMarker(_evacuation.MeltdownCoreMarker);
            _evacuation = null;
        }

        if (_postEvacuationCoreMarker is not null)
        {
            Se2GpsHelper.TryRemoveMarker(_postEvacuationCoreMarker);
            _postEvacuationCoreMarker = null;
        }

        RestoreBlackoutBlocksNow(serverSession);
        RestoreMeltdownExplosionHardnessOverrides();

        _gridFactory.DespawnAllUnclaimedGrids(serverSession);
        _lootSettings = new LootDropSettings();
    }

    private void TickScheduledSpawns(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        DateTime now,
        Random rng)
    {
        if (_settings.ExpeditionDrops.Enabled && _nextExpeditionAtUtc.HasValue && now >= _nextExpeditionAtUtc.Value)
        {
            SpawnExpeditionDropNow(serverSession, clientSession, player, profile, rng);
            _nextExpeditionAtUtc = now.AddSeconds(Math.Clamp(_settings.ExpeditionDrops.IntervalMinutes.Resolve(rng) * 60.0, 20.0, 3600.0));
        }

        if (_settings.Convoys.Enabled && _nextConvoyAtUtc.HasValue && now >= _nextConvoyAtUtc.Value)
        {
            SpawnConvoyNow(serverSession, player, profile, null, rng);
            _nextConvoyAtUtc = now.AddSeconds(Math.Clamp(_settings.Convoys.IntervalMinutes.Resolve(rng) * 60.0, 20.0, 3600.0));
        }

        if (_settings.EnemyBunkers.Enabled && _nextBunkerCheckAtUtc.HasValue && now >= _nextBunkerCheckAtUtc.Value)
        {
            if (_bunkers.Count < Math.Clamp(_settings.EnemyBunkers.MaxActiveBunkers, 1, 5))
            {
                SpawnEnemyBunkerNow(serverSession, player, rng);
            }

            _nextBunkerCheckAtUtc = now.AddSeconds(120.0);
        }

        if (_settings.VipRescue.Enabled && _nextVipAtUtc.HasValue && now >= _nextVipAtUtc.Value)
        {
            SpawnVipRescueNow(serverSession, clientSession, player, rng);
            _nextVipAtUtc = now.AddSeconds(Math.Clamp(_settings.VipRescue.IntervalMinutes.Resolve(rng) * 60.0, 20.0, 3600.0));
        }

        if (_settings.LandingEncounters.Enabled && _nextLandingPodAtUtc.HasValue && now >= _nextLandingPodAtUtc.Value)
        {
            SpawnLandingPodNow(serverSession, clientSession, player, rng);
            _nextLandingPodAtUtc = now.AddSeconds(Math.Clamp(_settings.LandingEncounters.IntervalMinutes.Resolve(rng) * 60.0, 20.0, 3600.0));
        }
    }

    private void TickExpeditionDrops(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        DateTime now,
        Random rng)
    {
        for (var i = _expeditionDrops.Count - 1; i >= 0; i--)
        {
            var drop = _expeditionDrops[i];
            if (!Se2DefinitionHelper.IsEntityActive(drop.GridEntity))
            {
                Se2GpsHelper.TryRemoveMarker(drop.Marker);
                _expeditionDrops.RemoveAt(i);
                continue;
            }

            var invs = ProceduralEncounterGridFactory.FindComponentsOnGrid<InventoryComponent>(serverSession, drop.GridEntity);
            var hasLoot = false;
            foreach (var inv in invs)
            {
                if (inv.HasAnyItem())
                {
                    hasLoot = true;
                    break;
                }
            }

            if (!hasLoot)
            {
                Se2GpsHelper.TryRemoveMarker(drop.Marker);
                RequisitionEarned?.Invoke(20, $"Claimed {drop.Label}");
                _expeditionDrops.RemoveAt(i);
                continue;
            }

            var remaining = (drop.DeadlineUtc - now).TotalSeconds;
            if (!drop.SalvageSquadSpawned && remaining <= 90.0)
            {
                drop.SalvageSquadSpawned = true;
                var squadCount = Math.Clamp((int)Math.Round(_settings.ExpeditionDrops.SalvageSquadSize.Resolve(rng)), 1, 10);
                var reqs = new List<DirectedSpawnRequest>(squadCount);
                for (var s = 0; s < squadCount; s++)
                {
                    var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, drop.Position, drop.Position, Math.Cos(s) * 45.0, Math.Sin(s) * 45.0, 0.3);
                    reqs.Add(new DirectedSpawnRequest(wt, PluginSpawnCategory.Wave, $"CD_Salvage_{s + 1}", InitialThreatPosition: drop.Position));
                }

                _npcPatcher.EnqueueDirectedSpawns(reqs, serverSession, evictAmbientIfFull: true);
                _npcPatcher.TriggerImmediateDrain(serverSession, player, rng);
            }

            if (remaining <= 0.0)
            {
                foreach (var inv in invs)
                {
                    try { inv.RemoveAllItems(); } catch { }
                }

                Se2GpsHelper.TryRemoveMarker(drop.Marker);
                _gridFactory.DespawnGrid(serverSession, drop.GridEntity);
                _expeditionDrops.RemoveAt(i);
                BridgeDiagnosticsLogger.Info("Operations", $"NPC salvage squad extracted '{drop.Label}'.");
            }
        }
    }

    private void TickBunkers(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        bool isNighttime,
        int activePlayerAntennas,
        DateTime now,
        Random rng)
    {
        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
        var localOwner = ownership?.GetDefaultOwner();

        for (var i = _bunkers.Count - 1; i >= 0; i--)
        {
            var b = _bunkers[i];
            if (!Se2DefinitionHelper.IsEntityActive(b.GridEntity))
            {
                Se2GpsHelper.TryRemoveMarker(b.Marker);
                _bunkers.RemoveAt(i);
                continue;
            }

            if (ownership is not null && localOwner is not null && ownership.TryGetOwnerOf(b.GridEntity).Equals(localOwner.Value))
            {
                Se2GpsHelper.TryRemoveMarker(b.Marker);
                _bunkers.RemoveAt(i);
                continue;
            }

            var antennas = ProceduralEncounterGridFactory.FindComponentsOnGrid<AntennaComponent>(serverSession, b.GridEntity);
            if (antennas.Count == 0)
            {
                Se2GpsHelper.TryRemoveMarker(b.Marker);
                RequisitionEarned?.Invoke(35, $"Neutralized {b.Name} Command Antenna");
                _bunkers.RemoveAt(i);
                continue;
            }

            if (now >= b.NextScoutAtUtc)
            {
                var target = _npcPatcher.ResolvedBaseCenterPosition ?? player.PlayerPosition!.Value;
                var scoutReqs = new List<DirectedSpawnRequest>(3);
                for (var s = 0; s < 3; s++)
                {
                    var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, b.Position, target, (s - 1) * 4.0, 12.0, 0.3);
                    scoutReqs.Add(new DirectedSpawnRequest(wt, PluginSpawnCategory.Wave, $"CD_BunkerScout_{s + 1}", InitialThreatPosition: target));
                }

                _npcPatcher.EnqueueDirectedSpawns(scoutReqs, serverSession, evictAmbientIfFull: false);
                var baseSec = Math.Clamp(_settings.EnemyBunkers.ScoutIntervalMinutes.Resolve(rng) * 60.0, 30.0, 3600.0);
                if (_settings.EnemyBunkers.EnableEmconRadioSilenceBonus && isNighttime && activePlayerAntennas == 0)
                {
                    baseSec *= 2.0; // EMCON radio silence slows enemy bunker scouts by 50%!
                }

                b.NextScoutAtUtc = now.AddSeconds(baseSec);
            }
        }
    }

    private void TickVipRescues(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        DateTime now,
        Random rng)
    {
        var baseCenter = _npcPatcher.ResolvedBaseCenterPosition ?? player.PlayerPosition!.Value;

        for (var i = _vipRescues.Count - 1; i >= 0; i--)
        {
            var vip = _vipRescues[i];
            if (!Se2DefinitionHelper.IsEntityActive(vip.VipEntity))
            {
                Se2GpsHelper.TryRemoveMarker(vip.Marker);
                _vipRescues.RemoveAt(i);
                continue;
            }

            var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(vip.VipEntity);
            if (life is null || !life.IsAlive)
            {
                Se2GpsHelper.TryRemoveMarker(vip.Marker);
                _vipRescues.RemoveAt(i);
                continue;
            }

            if (!Se2WorldContextScanner.TryReadWorldTransform(vip.VipEntity, out var vipWt)) continue;
            var playerPos = player.PlayerPosition!.Value;

            if (!vip.VipBoarded &&
                player.PilotedGrid is not null &&
                Se2DefinitionHelper.IsEntityInServerScene(serverSession, player.PilotedGrid.Entity) &&
                Se2DefinitionHelper.DistanceBetween(playerPos, vipWt.Position) <= 14.0)
            {
                var seats = ProceduralEncounterGridFactory.FindComponentsOnGrid<SeatComponent>(serverSession, player.PilotedGrid.Entity);
                foreach (var seat in seats)
                {
                    if (Se2DefinitionHelper.IsServerSimulationSeat(serverSession, seat) &&
                        !seat.HasPilot &&
                        seat.IsFunctional &&
                        seat.CanSeat(vip.VipEntity))
                    {
                        var capturedVip = vip;
                        var capturedSeat = seat;
                        if (Se2DefinitionHelper.TryBoardSeatOnServerThread(
                                serverSession,
                                capturedSeat,
                                capturedVip.VipEntity,
                                boarded =>
                                {
                                    if (!boarded)
                                    {
                                        capturedVip.VipBoarded = false;
                                        capturedVip.BoardedSeat = null;
                                    }
                                }))
                        {
                            vip.VipBoarded = true;
                            vip.BoardedSeat = seat;
                            TacticalCueRaised?.Invoke(SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.VipBoarded);
                            break;
                        }
                    }
                }
            }

            if (vip.VipBoarded && vip.BoardedSeat is not null && !vip.BoardedSeat.HasPilot && player.PilotedGrid is null)
            {
                vip.VipBoarded = false;
            }

            if (!vip.VipBoarded && Se2DefinitionHelper.DistanceBetween(playerPos, vipWt.Position) <= 35.0)
            {
                var aiMove = Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(vip.VipEntity);
                Se2DefinitionHelper.TryMoveNpcTo(aiMove, playerPos, true, true, MoveSpeed.Sprint, 0f, 4.0f);
            }

            // Extraction complete when player brings VIP within 45 m of Base (or 250 m from crash site on foot/rover)
            var effectiveVipPos = vip.VipBoarded &&
                                  vip.BoardedSeat?.Parent is { } vipGrid &&
                                  Se2WorldContextScanner.TryReadWorldTransform(vipGrid, out var vipGridWt)
                ? vipGridWt.Position
                : vipWt.Position;
            var distToBase = _npcPatcher.ResolvedBaseCenterPosition.HasValue
                ? Se2DefinitionHelper.DistanceBetween(effectiveVipPos, baseCenter)
                : double.MaxValue;
            var distFromCrash = Se2DefinitionHelper.DistanceBetween(effectiveVipPos, vip.CrashPos);

            if (distToBase <= 45.0 || (!_npcPatcher.ResolvedBaseCenterPosition.HasValue && distFromCrash >= 250.0))
            {
                if (vip.BoardedSeat is not null && vip.BoardedSeat.HasPilot)
                {
                    Se2DefinitionHelper.TryUnboardSeatOnServerThread(serverSession, vip.BoardedSeat, vip.VipEntity);
                    vip.BoardedSeat = null;
                    vip.VipBoarded = false;
                }

                Se2GpsHelper.TryRemoveMarker(vip.Marker);
                SpawnAlliedSupplyCache(serverSession, clientSession, playerPos, profile, rng, "VIP Rescue Reward Cache");
                RequisitionEarned?.Invoke(45, "Extracted Downed SPERA Pilot");
                TacticalCueRaised?.Invoke(SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.VipRescued);

                if (_settings.VipRescue.PromoteRescuedVipToWingman)
                {
                    VipPromotedToWingman?.Invoke(vip.VipEntity);
                }

                _vipRescues.RemoveAt(i);
            }
        }
    }

    private void TickEvacuation(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        DateTime now,
        Random rng)
    {
        if (_evacuation is null) return;

        var ev = _evacuation;
        var playerPos = player.PlayerPosition!.Value;
        var distToSafeZone = Se2DefinitionHelper.DistanceBetween(playerPos, ev.SafeZonePos);
        if (distToSafeZone <= 65.0)
        {
            Se2GpsHelper.TryRemoveMarker(ev.SafeZoneMarker);
            var corePos = ev.MeltdownCorePos;
            var coreMarker = ev.MeltdownCoreMarker;
            var extractionDist = ev.ExtractionDistanceMeters;
            var hardcore = _settings.Evacuation.HardcoreDestroyGridOnMeltdown;
            _evacuation = null;
            _postEvacuationCoreMarker = coreMarker;
            var capturedGen = _evacuationGeneration;

            SpawnAlliedSupplyCache(serverSession, clientSession, playerPos, profile, rng, "Extraction Cache");
            RequisitionEarned?.Invoke(75, "Completed Emergency Evacuation");
            TacticalCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.EvacuationSucceeded);

            BridgeDiagnosticsLogger.Info(
                "Evacuation",
                $"Player reached Extraction Safe Zone ({distToSafeZone:0.0} m). Scheduling distant meltdown detonation at core ({corePos.X:0.0},{corePos.Y:0.0},{corePos.Z:0.0}) [hardcore={hardcore}].");

            // Hold high-intensity combat state across the 2.5 s pre-detonation beat + blast wave travel + storm climax
            // so Sector All Clear fires only after the detonation, shockfront, and fallout storm climax have played out.
            _meltdownClimaxUntilUtc = DateTime.UtcNow.AddSeconds(22.0);

            // Detonate the meltdown core dramatically in the distance 2.5 s after safe arrival so the player can watch/hear it from safety.
            _ = _tryEnqueueDelayed(() =>
            {
                if (capturedGen != _evacuationGeneration || serverSession.IsUnloading) return;
                TriggerMeltdownSequence(
                    serverSession,
                    clientSession,
                    player,
                    profile,
                    corePos,
                    extractionDist,
                    hardcoreDestructive: hardcore,
                    spawnOmegaPursuitWave: false,
                    rng);
            }, TimeSpan.FromSeconds(2.5));

            ScheduleCoreMarkerCleanup(coreMarker, capturedGen, TimeSpan.FromSeconds(14.0));
            return;
        }

        var remainingSeconds = (ev.DeadlineUtc - now).TotalSeconds;
        if (remainingSeconds <= 0.0)
        {
            Se2GpsHelper.TryRemoveMarker(ev.SafeZoneMarker);
            var corePos = ev.MeltdownCorePos;
            var coreMarker = ev.MeltdownCoreMarker;
            var extractionDist = ev.ExtractionDistanceMeters;
            var hardcore = _settings.Evacuation.HardcoreDestroyGridOnMeltdown;
            _evacuation = null;
            _postEvacuationCoreMarker = coreMarker;
            var capturedGen = _evacuationGeneration;

            BridgeDiagnosticsLogger.Info(
                "Evacuation",
                $"Evacuation countdown expired at T-0! Triggering meltdown at core ({corePos.X:0.0},{corePos.Y:0.0},{corePos.Z:0.0}) [hardcore={hardcore}].");

            TacticalCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.EvacuationFailed);
            TriggerMeltdownSequence(
                serverSession,
                clientSession,
                player,
                profile,
                corePos,
                extractionDist,
                hardcoreDestructive: hardcore,
                spawnOmegaPursuitWave: !hardcore,
                rng);

            ScheduleCoreMarkerCleanup(coreMarker, capturedGen, TimeSpan.FromSeconds(12.0));
            return;
        }

        // Countdown voice warnings at 2 min, 60 s, 30 s, and 10 s (no extra enemy pursuit waves during countdown).
        if (!ev.Announced120 && remainingSeconds <= 120.5)
        {
            ev.Announced120 = true;
            TacticalCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.EvacuationCountdown120);
        }
        else if (!ev.Announced60 && remainingSeconds <= 60.5)
        {
            ev.Announced60 = true;
            TacticalCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.EvacuationCountdown60);
        }
        else if (!ev.Announced30 && remainingSeconds <= 30.5)
        {
            ev.Announced30 = true;
            TacticalCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.EvacuationCountdown30);
        }
        else if (!ev.Announced10 && remainingSeconds <= 10.5)
        {
            ev.Announced10 = true;
            TacticalCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.EvacuationCountdown10);
        }

        // Escalating non-destructive warning blasts/tremors around MELTDOWN CORE during the countdown.
        if (now >= ev.NextTremorAtUtc)
        {
            var nextInterval = CombatDirectorMath.ComputeMeltdownWarningIntervalSeconds(remainingSeconds);
            ev.NextTremorAtUtc = now.AddSeconds(nextInterval);
            TriggerWarningTremorAtCore(
                serverSession,
                clientSession,
                player,
                ev.MeltdownCorePos,
                intenseCameraShake: remainingSeconds <= 15.0,
                rng);
        }
    }

    /// <summary>
    /// Invoked when <see cref="CombatAudioAndVoiceController"/> reaches Sector All Clear:
    /// immediately terminates the Meltdown Fallout Windstorm and gracefully extinguishes
    /// lingering Firewall and Mushroom Cloud emitters so sideways wind never persists past All Clear.
    /// </summary>
    public void OnSectorAllClear(Session? serverSession)
    {
        _meltdownClimaxUntilUtc = null;
        if (_smokeAndWeather.IsMeltdownFalloutStormActive)
        {
            BridgeDiagnosticsLogger.Info("Evacuation", "Sector All Clear announced — ending Meltdown Fallout Windstorm and dissipating Firewall/Mushroom Cloud.");
        }

        _smokeAndWeather.EndMeltdownFalloutAndAftermath(serverSession, immediateKillParticles: false);
    }

    private void ScheduleCoreMarkerCleanup(Se2GpsHelper.MarkerHandle? coreMarker, int capturedGen, TimeSpan delay)
    {
        if (coreMarker is null) return;
        _ = _tryEnqueueDelayed(() =>
        {
            if (capturedGen != _evacuationGeneration) return;
            Se2GpsHelper.TryRemoveMarker(coreMarker);
            if (ReferenceEquals(_postEvacuationCoreMarker, coreMarker))
            {
                _postEvacuationCoreMarker = null;
            }
        }, delay);
    }

    private void EnsureMotionLoopIfNeeded()
    {
        if (_motionLoopScheduled || (_convoys.Count == 0 && _dropPods.Count == 0)) return;
        _motionLoopScheduled = true;
        _lastMotionTickUtc = DateTime.UtcNow;
        if (!_tryEnqueueDelayed(TickHighRateMotionOnGameThread, MotionTickInterval))
        {
            _motionLoopScheduled = false;
        }
    }

    private void TickHighRateMotionOnGameThread()
    {
        _motionLoopScheduled = false;
        if (_convoys.Count == 0 && _dropPods.Count == 0) return;

        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - _lastMotionTickUtc).TotalSeconds, 0.01, 0.25);
        _lastMotionTickUtc = now;

        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var serverSession = Se2WorldContextScanner.TryGetActiveServerSession(coreScene);
        var clientSession = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
        var player = Se2WorldContextScanner.ResolvePlayerContext(coreScene, clientSession, serverSession);

        if (serverSession is null || serverSession.IsUnloading)
        {
            return;
        }

        TickConvoysMotion(serverSession, clientSession, player, dt);
        TickDropPodsMotion(serverSession, clientSession, player, dt);

        if (_convoys.Count > 0 || _dropPods.Count > 0)
        {
            EnsureMotionLoopIfNeeded();
        }
    }

    private void TickConvoysMotion(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        double dt)
    {
        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
        var localOwner = ownership?.GetDefaultOwner();

        for (var i = _convoys.Count - 1; i >= 0; i--)
        {
            var convoy = _convoys[i];
            if (!Se2DefinitionHelper.IsEntityActive(convoy.GridEntity))
            {
                Se2GpsHelper.TryRemoveMarker(convoy.Marker);
                _convoys.RemoveAt(i);
                continue;
            }

            if (!convoy.IsFriendly && ownership is not null && localOwner is not null &&
                ownership.TryGetOwnerOf(convoy.GridEntity).Equals(localOwner.Value))
            {
                // Player captured the convoy!
                Se2GpsHelper.TryRemoveMarker(convoy.Marker);
                _convoys.RemoveAt(i);
                continue;
            }

            var commanderAlive = convoy.Commander is not null &&
                                 Se2DefinitionHelper.IsEntityActive(convoy.Commander) &&
                                 (Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(convoy.Commander)?.IsAlive ?? false);

            if (!convoy.IsFriendly && !commanderAlive)
            {
                // Commander eliminated -> convoy halts for capture/looting
                continue;
            }

            var wtComp = Se2DefinitionHelper.FindComponentOnEntity<WorldTransformComponent>(convoy.GridEntity);
            if (wtComp is null) continue;

            var curPos = wtComp.WorldTransform.Position;
            var (nx, ny, nz, arrived) = CombatDirectorMath.ComputeSurfaceWaypointStep(
                curPos.X, curPos.Y, curPos.Z,
                convoy.EndPos.X, convoy.EndPos.Y, convoy.EndPos.Z,
                convoy.SpeedMps,
                dt);

            if (arrived)
            {
                Se2GpsHelper.TryRemoveMarker(convoy.Marker);
                if (convoy.IsFriendly && player.PlayerPosition.HasValue)
                {
                    SpawnAlliedSupplyCache(serverSession, clientSession, player.PlayerPosition.Value, new CombatDirectorProfile { Loot = _lootSettings }, new Random(), "Convoy Escort Bonus");
                    RequisitionEarned?.Invoke(40, "Escorted SPERA Convoy");
                }
                else
                {
                    _gridFactory.DespawnGrid(serverSession, convoy.GridEntity);
                }

                _convoys.RemoveAt(i);
                continue;
            }

            var candPos = new Vector3D(nx, ny, nz);
            var up = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, candPos, player);
            if (Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, candPos, curPos, up, 120.0, out var snapped))
            {
                candPos = snapped + up * 0.8;
            }

            wtComp.WorldTransform = Se2DefinitionHelper.CreateOrientedTransform(candPos, convoy.EndPos, up);
        }
    }

    private void TickDropPodsMotion(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        double dt)
    {
        for (var i = _dropPods.Count - 1; i >= 0; i--)
        {
            var pod = _dropPods[i];
            if (!Se2DefinitionHelper.IsEntityActive(pod.GridEntity))
            {
                Se2GpsHelper.TryRemoveMarker(pod.Marker);
                _dropPods.RemoveAt(i);
                continue;
            }

            var wtComp = Se2DefinitionHelper.FindComponentOnEntity<WorldTransformComponent>(pod.GridEntity);
            if (wtComp is null) continue;

            var curPos = wtComp.WorldTransform.Position;
            var agl = Vector3D.Dot(curPos - pod.GroundPos, pod.LocalUp);
            if (agl > 0.5)
            {
                ProceduralEncounterGridFactory.RepairAllBlockFractures(serverSession, pod.GridEntity);
                _gridFactory.DespawnSplitChildren(serverSession, pod.GridEntity);
                var speed = agl <= 18.0 ? 8.0 : 28.0;
                var nextPos = curPos - pod.LocalUp * Math.Min(agl, speed * dt);
                wtComp.WorldTransform = new WorldTransform(nextPos, wtComp.WorldTransform.Orientation);
                continue;
            }

            // Touchdown!
            ProceduralEncounterGridFactory.RepairAllBlockFractures(serverSession, pod.GridEntity);
            _gridFactory.DespawnSplitChildren(serverSession, pod.GridEntity);
            _gridFactory.SetAirborneSplitProtection(pod.GridEntity, false);
            ProceduralEncounterGridFactory.SetGridMotionType(pod.GridEntity, Keen.VRage.Physics.Data.BodyArgs.Motion.Static);
            _smokeAndWeather.SpawnArrivalSmokeAndFlare(clientSession, pod.GroundPos + pod.LocalUp * 1.2, wtComp.WorldTransform.Orientation);
            if (_settings.LandingEncounters.EnableExplosiveDropPodTouchdown)
            {
                _smokeAndWeather.SpawnFlashBurst(clientSession, pod.GroundPos + pod.LocalUp * 0.8, wtComp.WorldTransform.Orientation);
            }

            var rng = new Random();
            var reqs = new List<DirectedSpawnRequest>(pod.SquadSize);
            for (var s = 0; s < pod.SquadSize; s++)
            {
                var angle = (Math.PI * 2.0 * s) / Math.Max(1, pod.SquadSize);
                var spawnWt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
                    serverSession,
                    player,
                    pod.GroundPos,
                    pod.ThreatAnchor,
                    Math.Cos(angle) * 4.5,
                    Math.Sin(angle) * 4.5,
                    heightAboveSurface: 0.35);
                reqs.Add(new DirectedSpawnRequest(spawnWt, PluginSpawnCategory.Paratrooper, $"CD_PodRaider_{s + 1}", InitialThreatPosition: pod.ThreatAnchor));
            }

            _npcPatcher.EnqueueDirectedSpawns(reqs, serverSession, evictAmbientIfFull: true);
            _npcPatcher.TriggerImmediateDrain(serverSession, player, rng);

            _captureController.RegisterCapturableGrid(pod.GridEntity, "Raider Drop Pod");
            Se2GpsHelper.TryRemoveMarker(pod.Marker);
            _dropPods.RemoveAt(i);
        }
    }

    public static List<ItemStack> BuildHighTierLootList(
        DefinitionManager dm,
        LootDropSettings settings,
        int multiplier,
        Random? rng = null,
        bool guaranteedSchematic = false)
    {
        var stacks = new List<ItemStack>();
        var mult = Math.Clamp(multiplier, 1, 6);

        AddStack(dm, stacks, Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall, 2 * mult);
        AddStack(dm, stacks, Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank, 2 * mult);
        AddStack(dm, stacks, Se2DefinitionHelper.VanillaGuids.ConsumableSuitBattery, 2 * mult);
        AddStack(dm, stacks, Se2DefinitionHelper.VanillaGuids.RifleAmmoItem, 4 * mult);
        if (mult >= 3)
        {
            AddStack(dm, stacks, Se2DefinitionHelper.VanillaGuids.RifleWeaponItem, 1);
        }

        Se2DefinitionHelper.AppendCrateBonusLootStacks(dm, settings, rng ?? Random.Shared, stacks, guaranteedSchematic);

        return stacks;
    }

    public static List<InventoryObjectBuilder.ItemStackSerializable> ToSerializableStacks(IReadOnlyList<ItemStack> stacks)
    {
        var serializable = new List<InventoryObjectBuilder.ItemStackSerializable>(stacks.Count);
        foreach (var s in stacks)
        {
            serializable.Add(new InventoryObjectBuilder.ItemStackSerializable(s));
        }

        return serializable;
    }

    private static void AddStack(DefinitionManager dm, List<ItemStack> target, Guid itemGuid, int count)
    {
        var def = Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, itemGuid);
        if (def is not null && count > 0)
        {
            target.Add(new ItemStack(def, (FixedPoint)count));
        }
    }

    private void SpawnAlliedSupplyCache(
        Session serverSession,
        Session? clientSession,
        Vector3D anchorPos,
        CombatDirectorProfile profile,
        Random rng,
        string name)
    {
        var dm = Singleton<DefinitionManager>.Instance;
        var spawner = Se2WorldContextScanner.TryFindComponent<FloatingObjectSpawnerSessionComponent>(serverSession);
        if (dm is null || spawner is null) return;

        var dummyPlayer = new Se2WorldContextScanner.PlayerContextInfo(null, null, anchorPos, null, null, null);
        var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, dummyPlayer, anchorPos, anchorPos, 4.0, 2.0, 0.35);
        var items = ToSerializableStacks(BuildHighTierLootList(dm, profile.Loot, 2, rng));
        spawner.TrySpawnContainer(new IFloatingObjectSpawner.ContainerParameters
        {
            Items = items,
            Transform = wt,
            ContainerName = name,
            OverrideDespawnTime = TimeSpan.FromMinutes(10)
        });

        _smokeAndWeather.SpawnArrivalSmokeAndFlare(clientSession, wt.Position, wt.Orientation);
    }

    private void TriggerWarningTremorAtCore(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Vector3D corePos,
        bool intenseCameraShake,
        Random rng)
    {
        var up = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, corePos, player);
        var (fwd, right) = Se2DefinitionHelper.BuildTangentFrame(up, player.CameraForward);
        var angle = rng.NextDouble() * Math.PI * 2.0;
        var radius = 4.0 + (rng.NextDouble() * 14.0);
        var candidate = corePos + (fwd * (Math.Cos(angle) * radius)) + (right * (Math.Sin(angle) * radius));
        var blastPos = Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, candidate, corePos, up, 16.0, out var snapped)
            ? snapped + (up * 1.2)
            : candidate + (up * 1.2);

        var orient = Se2DefinitionHelper.CreateOrientedTransform(blastPos, blastPos + fwd, up).Orientation;
        _smokeAndWeather.SpawnArrivalSmokeAndFlare(clientSession, blastPos, orient);
        _smokeAndWeather.SpawnSmokeCloud(clientSession, blastPos + (up * 1.5), orient, durationSeconds: 18.0, radiusMeters: 10.0, particleScale: 2.2f, debugTag: "CD_MeltdownWarningSmoke");

        TriggerMeltdownExplosionOnServerThread(
            serverSession,
            physicsBlastPos: blastPos,
            effectPos: blastPos,
            localUp: up,
            applyDamage: false,
            useWarhead250Def: true,
            playHeavyWarheadAudio: false,
            playLightAudio: true,
            radiusScalar: intenseCameraShake ? 0.9f : 0.6f,
            damageScalar: 0.0f,
            label: intenseCameraShake ? "MeltdownFinalTremor" : "MeltdownWarningTremor");
    }

    private void TriggerMeltdownSequence(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Vector3D corePos,
        double extractionDistanceMeters,
        bool hardcoreDestructive,
        bool spawnOmegaPursuitWave,
        Random rng)
    {
        if (serverSession.IsUnloading) return;

        var capturedGen = _evacuationGeneration;
        var blastRadius = Math.Clamp(_settings.Evacuation.MeltdownBlastRadiusMeters, 15.0, 80.0);
        var placement = _settings.Evacuation.DetonationPlacement;
        var subsurfaceDepth = Math.Clamp(_settings.Evacuation.SubsurfaceDepthMeters, 1.0, 15.0);
        var fireballScale = Math.Clamp((float)(blastRadius / 8.0), 3.5f, 11.0f);

        // Keep high-intensity state active across the 5.6 s blast chain + supersonic shockfront travel + ~15 s storm climax
        // so Sector All Clear announces naturally once the storm climax (and any Omega pursuit wave) concludes.
        var wavefrontTravelSec = Math.Clamp(extractionDistanceMeters / 300.0, 0.5, 16.0);
        _meltdownClimaxUntilUtc = DateTime.UtcNow.AddSeconds(Math.Clamp(16.0 + wavefrontTravelSec, 18.0, 34.0));

        var up = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, corePos, player);
        var (fwd, right) = Se2DefinitionHelper.BuildTangentFrame(up, player.CameraForward);
        var plan = CombatDirectorMath.BuildMeltdownDetonationPlan(hardcoreDestructive, rng, blastRadius, placement, subsurfaceDepth);

        if (hardcoreDestructive)
        {
            ApplyMeltdownExplosionHardnessOverrides();
            _ = _tryEnqueueDelayed(() =>
            {
                if (capturedGen == _evacuationGeneration)
                {
                    RestoreMeltdownExplosionHardnessOverrides();
                }
            }, TimeSpan.FromSeconds(7.5));
        }

        BridgeDiagnosticsLogger.Info(
            "Evacuation",
            $"Executing meltdown detonation plan: {plan.Count} staggered blasts around ({corePos.X:0.0},{corePos.Y:0.0},{corePos.Z:0.0}), radius={blastRadius:0}m, placement={placement}, depth={subsurfaceDepth:0.#}m, hardcoreDestructive={hardcoreDestructive}, omegaWave={spawnOmegaPursuitWave}.");

        // 1. Launch wide-radius 6-wave expanding 360-degree Thermal Firewall (reaching 3.2x blastRadius).
        ScheduleExpandingFirewallWaves(serverSession, clientSession, corePos, up, fwd, right, blastRadius, capturedGen);

        // 2. Sculpt towering vertical Grey Dirt/Ash Column (~44x44 m+ base vortex + 7 rising stem tiers + overhanging Mushroom Cap).
        ScheduleMeltdownMushroomCloud(clientSession, corePos, up, fwd, right, blastRadius, capturedGen);

        // 3. Spawn Category-5 Ground-Zero Fallout Windstorm spreading outward at 300 m/s (stops automatically on Sector All Clear).
        if (_settings.Evacuation.SpawnFalloutWindstormOnDetonation)
        {
            var stormTargetRadius = Math.Max(blastRadius * 4.0, extractionDistanceMeters * 1.20);
            _ = _smokeAndWeather.TriggerMeltdownFalloutStorm(
                serverSession,
                corePos,
                targetRadiusMeters: stormTargetRadius,
                initialRadiusMeters: Math.Max(35.0, blastRadius),
                durationSeconds: 90.0,
                rng);
        }

        var ashTint = new ColorSRGB(0.75f, 0.72f, 0.68f, 1.0f);
        foreach (var spec in plan)
        {
            var capturedSpec = spec;
            void FireSingleBlast()
            {
                if (capturedGen != _evacuationGeneration || serverSession.IsUnloading) return;

                var candidate = corePos + (fwd * capturedSpec.OffsetX) + (right * capturedSpec.OffsetZ);
                var surfacePos = Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, candidate, corePos, up, 24.0, out var snapped)
                    ? snapped
                    : candidate;

                // Physics vs. VFX Depth Split: place physics ExplosionHit at Ground Level (0 m) or Below Ground (-depth)
                // for deep cratering, while anchoring visual fireballs & vertical ash bursts at surface (+0.5 m) so terrain never hides them.
                var physicsBlastPos = surfacePos + (up * capturedSpec.HeightOffsetMeters);
                var vfxSurfacePos = surfacePos + (up * 0.5);

                var orient = Se2DefinitionHelper.CreateOrientedTransform(vfxSurfacePos, vfxSurfacePos + fwd, up).Orientation;
                var localFireballScale = capturedSpec.PlayHeavyWarheadAudio
                    ? fireballScale
                    : Math.Clamp(fireballScale * 0.72f, 2.4f, 8.0f);
                _smokeAndWeather.SpawnScaledExplosionBurst(
                    clientSession,
                    vfxSurfacePos,
                    orient,
                    scale: localFireballScale,
                    massiveFireball: true,
                    lifetimeSeconds: 9.0);
                _smokeAndWeather.SpawnMeltdownParticle(
                    clientSession,
                    Se2DefinitionHelper.VanillaGuids.VoxelExplosionParticle,
                    vfxSurfacePos,
                    orient,
                    scale: Math.Clamp(localFireballScale * 0.95f, 2.5f, 9.0f),
                    lifetimeSeconds: 6.0,
                    debugTag: "CD_MeltdownVoxelEjecta");
                // Wind-immune vertical crater column (MeteorSmokeV3 has WindMultiplier = 0 so it rises cleanly without blowing sideways).
                _smokeAndWeather.SpawnMeltdownParticle(
                    clientSession,
                    Se2DefinitionHelper.VanillaGuids.MeteorSmokeV3Particle,
                    vfxSurfacePos + (up * 3.0),
                    orient,
                    scale: Math.Clamp(localFireballScale * 0.85f, 3.0f, 8.5f),
                    lifetimeSeconds: 40.0,
                    debugTag: "CD_MeltdownCraterAsh",
                    colorTint: ashTint,
                    trackUntilAllClear: true);

                TriggerMeltdownExplosionOnServerThread(
                    serverSession,
                    physicsBlastPos: physicsBlastPos,
                    effectPos: vfxSurfacePos,
                    localUp: up,
                    applyDamage: hardcoreDestructive,
                    useWarhead250Def: capturedSpec.UseWarhead250,
                    playHeavyWarheadAudio: capturedSpec.PlayHeavyWarheadAudio,
                    playLightAudio: false,
                    radiusScalar: capturedSpec.RadiusScalar,
                    damageScalar: capturedSpec.DamageScalar,
                    label: hardcoreDestructive ? "MeltdownHardcoreBlast" : "MeltdownShockwaveBurst");
            }

            if (capturedSpec.DelaySeconds <= 0.01)
            {
                FireSingleBlast();
            }
            else
            {
                _ = _tryEnqueueDelayed(FireSingleBlast, TimeSpan.FromSeconds(capturedSpec.DelaySeconds));
            }
        }

        if (!hardcoreDestructive)
        {
            TriggerTemporaryBasePowerBlackout(serverSession, corePos, player.LocalOwnerId, TimeSpan.FromSeconds(45.0));
            if (spawnOmegaPursuitWave)
            {
                SpawnMeltdownOmegaWave(serverSession, clientSession, player, profile, corePos, rng);
            }
        }
    }

    private void ScheduleExpandingFirewallWaves(
        Session serverSession,
        Session? clientSession,
        Vector3D corePos,
        Vector3D up,
        Vector3D fwd,
        Vector3D right,
        double blastRadius,
        int capturedGen)
    {
        if (clientSession is null) return;

        var waves = CombatDirectorMath.BuildMeltdownFirewallPlan(blastRadius);
        for (var wIdx = 0; wIdx < waves.Count; wIdx++)
        {
            var captured = waves[wIdx];
            var phaseOffset = (wIdx % 2) * (Math.PI / Math.Max(4, captured.EmitterCount));

            void SpawnFirewallWave()
            {
                if (capturedGen != _evacuationGeneration || serverSession.IsUnloading || clientSession.IsUnloading)
                {
                    return;
                }

                for (var i = 0; i < captured.EmitterCount; i++)
                {
                    var angle = phaseOffset + (i * (Math.PI * 2.0 / captured.EmitterCount));
                    var dir = (fwd * Math.Cos(angle)) + (right * Math.Sin(angle));
                    var candidate = corePos + (dir * captured.RadiusMeters);
                    var surfacePos = Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, candidate, corePos, up, 36.0, out var snapped)
                        ? snapped + (up * 0.6)
                        : candidate + (up * 0.6);
                    var orient = Se2DefinitionHelper.CreateOrientedTransform(surfacePos, surfacePos + dir, up).Orientation;

                    // Alternating MassiveExplosion fireball wave + wind-immune MeteorExplosion thermal blast wave
                    var burstGuid = (i % 2 == 0)
                        ? Se2DefinitionHelper.VanillaGuids.MassiveExplosionParticle
                        : Se2DefinitionHelper.VanillaGuids.MeteorExplosionParticle;
                    _smokeAndWeather.SpawnMeltdownParticle(
                        clientSession,
                        burstGuid,
                        surfacePos,
                        orient,
                        scale: captured.BlastScale,
                        lifetimeSeconds: 6.5,
                        debugTag: "CD_MeltdownFirewallBurst",
                        useExtendedLightRadius: i % 3 == 0);

                    if (captured.SpawnSustainedFireWall && (i % 2 == 0))
                    {
                        // Standing roaring perimeter wall of fire (extinguishes cleanly when Sector All Clear sounds).
                        _smokeAndWeather.SpawnMeltdownParticle(
                            clientSession,
                            Se2DefinitionHelper.VanillaGuids.FireLargeV3Particle,
                            surfacePos,
                            orient,
                            scale: captured.FireScale,
                            lifetimeSeconds: 45.0,
                            debugTag: "CD_MeltdownStandingFirewall",
                            useExtendedLightRadius: i % 4 == 0,
                            trackUntilAllClear: true);
                    }
                }
            }

            if (captured.DelaySeconds <= 0.01)
            {
                SpawnFirewallWave();
            }
            else
            {
                _ = _tryEnqueueDelayed(SpawnFirewallWave, TimeSpan.FromSeconds(captured.DelaySeconds));
            }
        }
    }

    private void ScheduleMeltdownMushroomCloud(
        Session? clientSession,
        Vector3D corePos,
        Vector3D up,
        Vector3D fwd,
        Vector3D right,
        double blastRadius,
        int capturedGen)
    {
        if (clientSession is null) return;

        var nodes = CombatDirectorMath.BuildMeltdownMushroomCloudPlan(blastRadius);
        var ashSkirtTint = new ColorSRGB(0.68f, 0.64f, 0.58f, 1.0f);
        var greyColumnTint = new ColorSRGB(0.76f, 0.74f, 0.72f, 1.0f);
        var capCloudTint = new ColorSRGB(0.82f, 0.79f, 0.76f, 1.0f);
        var uprightOrient = Se2DefinitionHelper.CreateOrientedTransform(corePos, corePos + fwd, up).Orientation;

        foreach (var node in nodes)
        {
            var captured = node;
            void SpawnMushroomLayer()
            {
                if (capturedGen != _evacuationGeneration || clientSession.IsUnloading)
                {
                    return;
                }

                var layerCenter = corePos + (up * captured.AltitudeMeters);
                var tint = captured.Stage switch
                {
                    CombatDirectorMath.MeltdownMushroomStage.BaseSkirt => ashSkirtTint,
                    CombatDirectorMath.MeltdownMushroomStage.RisingStem => greyColumnTint,
                    _ => capCloudTint
                };

                if (captured.EmitterCount <= 1 || captured.RingRadiusMeters <= 0.5)
                {
                    _smokeAndWeather.SpawnMeltdownParticle(
                        clientSession,
                        Se2DefinitionHelper.VanillaGuids.MeteorExplosionParticle,
                        layerCenter,
                        uprightOrient,
                        scale: captured.SmokeScale,
                        lifetimeSeconds: 8.0,
                        debugTag: "CD_MushroomBaseCoreBurst",
                        useExtendedLightRadius: true);
                    _smokeAndWeather.SpawnMeltdownParticle(
                        clientSession,
                        Se2DefinitionHelper.VanillaGuids.MeteorSmokeV3Particle,
                        layerCenter,
                        uprightOrient,
                        scale: captured.SmokeScale,
                        lifetimeSeconds: 55.0,
                        debugTag: "CD_MushroomCoreSmoke",
                        colorTint: tint,
                        trackUntilAllClear: true);
                    return;
                }

                for (var i = 0; i < captured.EmitterCount; i++)
                {
                    var angle = i * (Math.PI * 2.0 / captured.EmitterCount);
                    var radialDir = (fwd * Math.Cos(angle)) + (right * Math.Sin(angle));
                    var pos = layerCenter + (radialDir * captured.RingRadiusMeters);
                    var orient = Se2DefinitionHelper.CreateOrientedTransform(pos, pos + radialDir, up).Orientation;

                    // Wind-immune dense grey dust/ash cloud (MeteorSmokeV3 has WindMultiplier = 0 so the column & cap stay vertical).
                    _smokeAndWeather.SpawnMeltdownParticle(
                        clientSession,
                        Se2DefinitionHelper.VanillaGuids.MeteorSmokeV3Particle,
                        pos,
                        orient,
                        scale: captured.SmokeScale,
                        lifetimeSeconds: 55.0,
                        debugTag: $"CD_Mushroom_{captured.Stage}",
                        colorTint: tint,
                        trackUntilAllClear: true);

                    if (captured.Stage == CombatDirectorMath.MeltdownMushroomStage.BaseSkirt && (i % 2 == 0))
                    {
                        _smokeAndWeather.SpawnMeltdownParticle(
                            clientSession,
                            Se2DefinitionHelper.VanillaGuids.VoxelExplosionParticle,
                            pos,
                            orient,
                            scale: Math.Clamp(captured.SmokeScale * 0.85f, 3.5f, 10.0f),
                            lifetimeSeconds: 7.0,
                            debugTag: "CD_MushroomSkirtDirt");
                    }
                    else if (captured.Stage == CombatDirectorMath.MeltdownMushroomStage.RisingStem && i == 0)
                    {
                        // Upward-jetting buoyant core fire/embers (MeteorFireV3 has GravityMultiplier = -1, shooting straight up the stem!).
                        _smokeAndWeather.SpawnMeltdownParticle(
                            clientSession,
                            Se2DefinitionHelper.VanillaGuids.MeteorFireV3Particle,
                            layerCenter,
                            uprightOrient,
                            scale: captured.FireScale,
                            lifetimeSeconds: 48.0,
                            debugTag: "CD_MushroomStemUpdraftFire",
                            useExtendedLightRadius: true,
                            velocityMultiplier: 1.85f,
                            trackUntilAllClear: true);
                    }
                    else if (captured.Stage is CombatDirectorMath.MeltdownMushroomStage.CapUnderCurl or CombatDirectorMath.MeltdownMushroomStage.CapApexCrown && (i % 3 == 0))
                    {
                        // Inner fiery glow illuminating the toroidal mushroom cap from within.
                        _smokeAndWeather.SpawnMeltdownParticle(
                            clientSession,
                            Se2DefinitionHelper.VanillaGuids.MassiveExplosionParticle,
                            pos,
                            orient,
                            scale: captured.FireScale,
                            lifetimeSeconds: 9.0,
                            debugTag: "CD_MushroomCapGlow",
                            useExtendedLightRadius: true);
                    }
                }

                if (captured.Stage == CombatDirectorMath.MeltdownMushroomStage.CapApexCrown)
                {
                    // Central apex dome capping the top of the mushroom cloud head + upward glowing ember core.
                    var apexPos = layerCenter + (up * 12.0);
                    _smokeAndWeather.SpawnMeltdownParticle(
                        clientSession,
                        Se2DefinitionHelper.VanillaGuids.MeteorSmokeV3Particle,
                        apexPos,
                        uprightOrient,
                        scale: Math.Clamp(captured.SmokeScale * 1.15f, 11.0f, 23.0f),
                        lifetimeSeconds: 58.0,
                        debugTag: "CD_MushroomApexDome",
                        colorTint: capCloudTint,
                        trackUntilAllClear: true);
                    _smokeAndWeather.SpawnMeltdownParticle(
                        clientSession,
                        Se2DefinitionHelper.VanillaGuids.MeteorFireV3Particle,
                        layerCenter,
                        uprightOrient,
                        scale: captured.FireScale,
                        lifetimeSeconds: 45.0,
                        debugTag: "CD_MushroomApexCrownFire",
                        useExtendedLightRadius: true,
                        velocityMultiplier: 1.4f,
                        trackUntilAllClear: true);
                }
            }

            if (captured.DelaySeconds <= 0.01)
            {
                SpawnMushroomLayer();
            }
            else
            {
                _ = _tryEnqueueDelayed(SpawnMushroomLayer, TimeSpan.FromSeconds(captured.DelaySeconds));
            }
        }
    }

    private void ApplyMeltdownExplosionHardnessOverrides()
    {
        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return;

        // SE2 VoxelHitReceiverComponent.CalculateFalloffRadius scales crater radius by 1 - (avgHardness / maxHardness)^2.
        // Temporarily raising MaximumVoxelHardnessAffected to 18 lets Hardcore meltdown blasts carve ~80% full craters even in Stone (8).
        Guid[] expGuids =
        [
            Se2DefinitionHelper.VanillaGuids.Warhead250Explosion,
            Se2DefinitionHelper.VanillaGuids.Reactor750Explosion
        ];
        foreach (var guid in expGuids)
        {
            var def = Se2DefinitionHelper.TryGetDef<ExplosionDefinition>(dm, guid);
            if (def is not null)
            {
                _snapshots.SnapshotAndSet(def, nameof(ExplosionDefinition.MaximumVoxelHardnessAffected), 18);
            }
        }
    }

    private void RestoreMeltdownExplosionHardnessOverrides()
    {
        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return;

        Guid[] expGuids =
        [
            Se2DefinitionHelper.VanillaGuids.Warhead250Explosion,
            Se2DefinitionHelper.VanillaGuids.Reactor750Explosion
        ];
        foreach (var guid in expGuids)
        {
            var def = Se2DefinitionHelper.TryGetDef<ExplosionDefinition>(dm, guid);
            if (def is not null)
            {
                var origHardness = _snapshots.GetOriginalOrCurrent<int>(def, nameof(ExplosionDefinition.MaximumVoxelHardnessAffected));
                _snapshots.SnapshotAndSet(def, nameof(ExplosionDefinition.MaximumVoxelHardnessAffected), origHardness);
            }
        }
    }

    private static void TriggerMeltdownExplosionOnServerThread(
        Session serverSession,
        Vector3D physicsBlastPos,
        Vector3D effectPos,
        Vector3D localUp,
        bool applyDamage,
        bool useWarhead250Def,
        bool playHeavyWarheadAudio,
        bool playLightAudio,
        float radiusScalar,
        float damageScalar,
        string label)
    {
        try
        {
            var dm = Singleton<DefinitionManager>.Instance;
            if (serverSession.IsUnloading || dm is null) return;

            var explosionsServer = Se2WorldContextScanner.TryFindComponent<ExplosionsServerSessionComponent>(serverSession);
            var effectsServer = Se2WorldContextScanner.TryFindComponent<ExplosionEffectsServerSessionComponent>(serverSession);
            if (explosionsServer is null && effectsServer is null) return;

            var rocketExp = Se2DefinitionHelper.TryGetDef<ExplosionDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RocketExplosion);
            var warheadExp = Se2DefinitionHelper.TryGetDef<ExplosionDefinition>(dm, Se2DefinitionHelper.VanillaGuids.Warhead250Explosion);
            var reactorExp = Se2DefinitionHelper.TryGetDef<ExplosionDefinition>(dm, Se2DefinitionHelper.VanillaGuids.Reactor750Explosion);
            var warheadComposite = Se2DefinitionHelper.TryGetDef<EntityCompositeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.Warhead250ServerComposition);

            var damageExpDef = useWarhead250Def
                ? (warheadExp ?? reactorExp ?? rocketExp)
                : (reactorExp ?? warheadExp ?? rocketExp);

            var upNorm = localUp;
            if (upNorm.Normalize() < 1e-4)
            {
                upNorm = new Vector3D(0, 1, 0);
            }

            var normal = new Vector3((float)upNorm.X, (float)upNorm.Y, (float)upNorm.Z);

            void ExecuteOnServerThread()
            {
                try
                {
                    if (serverSession.IsUnloading) return;

                    var effectRadius = (damageExpDef?.ExplosionRadius ?? 18.0f) * Math.Max(0.25f, radiusScalar);
                    if (applyDamage && explosionsServer is not null && damageExpDef is not null)
                    {
                        var hit = new ExplosionHit(
                            definition: damageExpDef,
                            center: physicsBlastPos,
                            fromProjectile: false,
                            damageScalar: Math.Max(0.1f, damageScalar),
                            radiusScalar: Math.Max(0.25f, radiusScalar),
                            destroyInRange: false,
                            normalDirection: normal);
                        effectRadius = hit.Radius;

                        // Warhead250 & Reactor750 have CollisionMaterial == null, so CreateExplosionAsync applies
                        // full grid/block/voxel/player damage & blast wave cleanly without duplicating FMOD explosion sounds.
                        _ = explosionsServer.CreateExplosionAsync(
                            hit,
                            materialHit: rocketExp?.CollisionMaterial!,
                            applyDamage: true,
                            useExtendedLightRadius: true);
                    }

                    // Gate heavy ExplosionWarhead250 FMOD audio + camera shake to spaced climax pulses (>= 5 s apart)
                    // so overlapping Warhead250 sound instances never saturate/duck SE2's FMOD SFX bus.
                    if (effectsServer is not null)
                    {
                        if (playHeavyWarheadAudio && warheadComposite is not null)
                        {
                            effectsServer.CreateExplosionEffect(
                                effectPos,
                                normal,
                                effectRadius,
                                warheadComposite,
                                audioParameter: null,
                                useExtendedLightRadius: true);
                        }
                        else if ((playHeavyWarheadAudio || playLightAudio) && rocketExp?.CollisionMaterial is not null)
                        {
                            effectsServer.CreateExplosionEffect(
                                effectPos,
                                normal,
                                rocketExp.CollisionMaterial,
                                rocketExp.CollisionMaterial,
                                rocketExp,
                                useExtendedLightRadius: true);
                        }
                    }

                    BridgeDiagnosticsLogger.Info(
                        "Explosions",
                        $"{label} detonated at ({physicsBlastPos.X:0.0},{physicsBlastPos.Y:0.0},{physicsBlastPos.Z:0.0}) [applyDamage={applyDamage}, heavyAudio={playHeavyWarheadAudio}, radius~{effectRadius:0.0}m].");
                }
                catch (Exception ex)
                {
                    BridgeDiagnosticsLogger.Warn("Evacuation", $"{label} execution failed on server thread.", ex);
                }
            }

            var serverTimer = Se2WorldContextScanner.TryFindComponent<TimerSessionComponent>(serverSession);
            if (serverTimer is not null)
            {
                serverTimer.InvokeOnce(
                    TimeSpan.Zero,
                    ExecuteOnServerThread,
                    Keen.VRage.Core.Game.GameSystems.GameTimes.TimeSource.GameTime);
            }
            else
            {
                ExecuteOnServerThread();
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Evacuation", $"Failed scheduling {label}.", ex);
        }
    }

    private void TriggerTemporaryBasePowerBlackout(
        Session serverSession,
        Vector3D corePos,
        string? localOwnerId,
        TimeSpan duration)
    {
        if (serverSession.IsUnloading || string.IsNullOrWhiteSpace(localOwnerId)) return;

        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
        if (ownership is null) return;

        void ExecuteBlackoutOnServerThread()
        {
            try
            {
                if (serverSession.IsUnloading) return;

                var disabled = new List<PowerableBlockComponent>();
                foreach (var entity in Se2WorldContextScanner.SafeEnumerateEntities(serverSession.Entities))
                {
                    if (entity.DEntity.IsEmpty || entity.Scene is null) continue;

                    var owningGrid = Se2WorldContextScanner.TryResolveOwningCubeGrid(entity);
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

                    if (!Se2WorldContextScanner.TryReadWorldTransform(entity, out var wt) ||
                        Se2DefinitionHelper.DistanceBetween(wt.Position, corePos) > 120.0)
                    {
                        continue;
                    }

                    var pbc = Se2DefinitionHelper.FindComponentOnEntity<PowerableBlockComponent>(entity);
                    if (pbc is not null && pbc.Enabled && !pbc.IsDestroyed)
                    {
                        try
                        {
                            pbc.Enabled = false;
                            disabled.Add(pbc);
                        }
                        catch
                        {
                        }
                    }
                }

                if (disabled.Count > 0)
                {
                    lock (_blackoutSync)
                    {
                        _blackoutDisabledBlocks.AddRange(disabled);
                        _blackoutRestoreAtUtc = DateTime.UtcNow.Add(duration);
                    }

                    BridgeDiagnosticsLogger.Info(
                        "Evacuation",
                        $"Meltdown EMP blackout disabled {disabled.Count} player base block(s) within 120 m for {duration.TotalSeconds:0}s.");
                    TacticalCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.TurretsOffline);
                }
            }
            catch (Exception ex)
            {
                BridgeDiagnosticsLogger.Warn("Evacuation", "Failed applying temporary meltdown EMP blackout.", ex);
            }
        }

        var serverTimer = Se2WorldContextScanner.TryFindComponent<TimerSessionComponent>(serverSession);
        if (serverTimer is not null)
        {
            serverTimer.InvokeOnce(
                TimeSpan.Zero,
                ExecuteBlackoutOnServerThread,
                Keen.VRage.Core.Game.GameSystems.GameTimes.TimeSource.GameTime);
        }
        else
        {
            ExecuteBlackoutOnServerThread();
        }
    }

    private void TickBlackoutRestore(Session serverSession, DateTime now)
    {
        DateTime? restoreAt;
        lock (_blackoutSync)
        {
            restoreAt = _blackoutRestoreAtUtc;
        }

        if (restoreAt.HasValue && now >= restoreAt.Value)
        {
            RestoreBlackoutBlocksNow(serverSession);
        RestoreMeltdownExplosionHardnessOverrides();
        }
    }

    private void RestoreBlackoutBlocksNow(Session? serverSession)
    {
        List<PowerableBlockComponent> toRestore;
        lock (_blackoutSync)
        {
            if (_blackoutDisabledBlocks.Count == 0)
            {
                _blackoutRestoreAtUtc = null;
                return;
            }

            toRestore = new List<PowerableBlockComponent>(_blackoutDisabledBlocks);
            _blackoutDisabledBlocks.Clear();
            _blackoutRestoreAtUtc = null;
        }

        if (serverSession is null || serverSession.IsUnloading) return;

        void ExecuteRestoreOnServerThread()
        {
            var restoredCount = 0;
            foreach (var pbc in toRestore)
            {
                try
                {
                    if (!serverSession.IsUnloading &&
                        Se2DefinitionHelper.IsEntityInServerScene(serverSession, pbc.Entity) &&
                        !pbc.IsDestroyed)
                    {
                        pbc.Enabled = true;
                        restoredCount++;
                    }
                }
                catch
                {
                }
            }

            if (restoredCount > 0)
            {
                BridgeDiagnosticsLogger.Info("Evacuation", $"Meltdown EMP blackout ended — restored power to {restoredCount} base block(s).");
            }
        }

        var serverTimer = Se2WorldContextScanner.TryFindComponent<TimerSessionComponent>(serverSession);
        if (serverTimer is not null)
        {
            serverTimer.InvokeOnce(
                TimeSpan.Zero,
                ExecuteRestoreOnServerThread,
                Keen.VRage.Core.Game.GameSystems.GameTimes.TimeSource.GameTime);
        }
        else
        {
            ExecuteRestoreOnServerThread();
        }
    }

    private void SpawnMeltdownOmegaWave(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Vector3D corePos,
        Random rng)
    {
        if (serverSession.IsUnloading || !player.PlayerPosition.HasValue) return;

        var dm = Singleton<DefinitionManager>.Instance;
        var playerPos = player.PlayerPosition.Value;
        var anchor = Se2DefinitionHelper.DistanceBetween(playerPos, corePos) <= 140.0 ? corePos : playerPos;
        var maxCap = Math.Clamp(profile.Safety.MaxActivePluginNpcs, BridgeProtocolConstants.MinActiveNpcCap, BridgeProtocolConstants.MaxActiveNpcCap);
        var waveCount = Math.Clamp(Math.Min(6, maxCap), 3, 6);

        var boatmanPrefab = dm is not null ? Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.BoatmanMalePrefab) : null;
        var jetpackBt = dm is not null ? Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.JetpackPatrolAndRestBt) : null;

        var reqs = new List<DirectedSpawnRequest>(waveCount);
        var baseAngle = rng.NextDouble() * Math.PI * 2.0;
        for (var i = 0; i < waveCount; i++)
        {
            var angle = baseAngle + (i * (Math.PI * 2.0 / waveCount)) + ((rng.NextDouble() - 0.5) * 0.25);
            var dist = 55.0 + (rng.NextDouble() * 30.0);
            var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
                serverSession,
                player,
                anchor,
                playerPos,
                Math.Cos(angle) * dist,
                Math.Sin(angle) * dist,
                heightAboveSurface: 0.4);

            PrefabDefinition? npcPrefab = null;
            BehaviorTreeDefinition? bt = null;
            if (i < 2 && dm is not null && jetpackBt is not null)
            {
                npcPrefab = _npcPatcher.PickNativeJetpackPrefab(dm, rng, preferBoatman: true);
                if (npcPrefab is not null) bt = jetpackBt;
            }
            else if (i % 2 == 0 && boatmanPrefab is not null)
            {
                npcPrefab = boatmanPrefab;
            }

            reqs.Add(new DirectedSpawnRequest(
                Transform: wt,
                Category: PluginSpawnCategory.Wave,
                DebugName: $"CD_MeltdownOmega_{i + 1}",
                NpcPrefab: npcPrefab,
                BehaviorTree: bt,
                InitialThreatPosition: playerPos));
            _smokeAndWeather.SpawnArrivalSmokeAndFlare(clientSession, wt.Position, wt.Orientation);
        }

        _npcPatcher.EnqueueDirectedSpawns(reqs, serverSession, evictAmbientIfFull: true);
        _npcPatcher.TriggerImmediateDrain(serverSession, player, rng);
        BridgeDiagnosticsLogger.Info("Evacuation", $"Dispatched Omega pursuit wave ({reqs.Count} elite hostiles) following meltdown breach.");
        TacticalCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.RedAlertBattleStations);
    }

    private sealed class ExpeditionDropState(Entity gridEntity, string label, Vector3D position, DateTime deadlineUtc, bool SalvageSquadSpawned, Se2GpsHelper.MarkerHandle? marker)
    {
        public Entity GridEntity { get; } = gridEntity;
        public string Label { get; } = label;
        public Vector3D Position { get; } = position;
        public DateTime DeadlineUtc { get; } = deadlineUtc;
        public bool SalvageSquadSpawned { get; set; } = SalvageSquadSpawned;
        public Se2GpsHelper.MarkerHandle? Marker { get; } = marker;
    }

    private sealed class ConvoyState(Entity gridEntity, Entity? commander, bool isFriendly, Vector3D startPos, Vector3D endPos, double speedMps, Se2GpsHelper.MarkerHandle? marker)
    {
        public Entity GridEntity { get; } = gridEntity;
        public Entity? Commander { get; } = commander;
        public bool IsFriendly { get; } = isFriendly;
        public Vector3D StartPos { get; } = startPos;
        public Vector3D EndPos { get; } = endPos;
        public double SpeedMps { get; } = speedMps;
        public Se2GpsHelper.MarkerHandle? Marker { get; } = marker;
    }

    private sealed class EnemyBunkerState(Entity gridEntity, string name, Vector3D position, DateTime nextScoutAtUtc, Se2GpsHelper.MarkerHandle? marker)
    {
        public Entity GridEntity { get; } = gridEntity;
        public string Name { get; } = name;
        public Vector3D Position { get; } = position;
        public DateTime NextScoutAtUtc { get; set; } = nextScoutAtUtc;
        public Se2GpsHelper.MarkerHandle? Marker { get; set; } = marker;
    }

    private sealed class VipRescueState(Entity shuttleEntity, Entity vipEntity, Vector3D crashPos, Se2GpsHelper.MarkerHandle? marker)
    {
        public Entity ShuttleEntity { get; } = shuttleEntity;
        public Entity VipEntity { get; } = vipEntity;
        public Vector3D CrashPos { get; } = crashPos;
        public Se2GpsHelper.MarkerHandle? Marker { get; } = marker;
        public bool VipBoarded { get; set; }
        public SeatComponent? BoardedSeat { get; set; }
    }

    private sealed class DropPodState(Entity gridEntity, Vector3D groundPos, Vector3D localUp, Vector3D threatAnchor, int squadSize, Se2GpsHelper.MarkerHandle? marker)
    {
        public Entity GridEntity { get; } = gridEntity;
        public Vector3D GroundPos { get; } = groundPos;
        public Vector3D LocalUp { get; } = localUp;
        public Vector3D ThreatAnchor { get; } = threatAnchor;
        public int SquadSize { get; } = squadSize;
        public Se2GpsHelper.MarkerHandle? Marker { get; } = marker;
    }

    private sealed class EvacuationState(
        Vector3D meltdownCorePos,
        Vector3D safeZonePos,
        double extractionDistanceMeters,
        DateTime deadlineUtc,
        DateTime nextTremorAtUtc,
        Se2GpsHelper.MarkerHandle? safeZoneMarker,
        Se2GpsHelper.MarkerHandle? meltdownCoreMarker,
        bool announced120,
        bool announced60,
        bool announced30,
        bool announced10)
    {
        public Vector3D MeltdownCorePos { get; } = meltdownCorePos;
        public Vector3D SafeZonePos { get; } = safeZonePos;
        public double ExtractionDistanceMeters { get; } = extractionDistanceMeters;
        public DateTime DeadlineUtc { get; } = deadlineUtc;
        public DateTime NextTremorAtUtc { get; set; } = nextTremorAtUtc;
        public Se2GpsHelper.MarkerHandle? SafeZoneMarker { get; } = safeZoneMarker;
        public Se2GpsHelper.MarkerHandle? MeltdownCoreMarker { get; } = meltdownCoreMarker;
        public bool Announced120 { get; set; } = announced120;
        public bool Announced60 { get; set; } = announced60;
        public bool Announced30 { get; set; } = announced30;
        public bool Announced10 { get; set; } = announced10;
    }
}
