namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.AI.Definitions;
using Keen.Game2.Simulation.GameSystems.AI.NPC;
using Keen.Game2.Simulation.GameSystems.AI.NPC.Dialog;
using Keen.Game2.Simulation.GameSystems.GPS;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Characters.Consumables;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.VRage.AI.BehaviorTree.Components;
using Keen.VRage.AI.BehaviorTree.Definitions;
using Keen.VRage.AI.Perception;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2CombatDirector.Contracts.Audio;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Implements Friendly SPERA Wingman/Wingwoman companions (Decision D7-8):
/// - Deploys immediately when enabled in-world and starts connected in tight <c>Follow &amp; Assist</c> formation
/// - Clones 360° 180 m perception + <c>BoatmanTargeting</c> scaled by <see cref="WingmanSettings.AccuracyMultiplier"/>
/// - Locks live hostile targets into <see cref="PerceptionState.PrimaryThreat"/> without <c>HasAudioThreat</c> erasure so companions fire immediately
/// - Uses a 33 ms Jetpack Thruster Boost arc + long-range regroup so companions keep up with player jetpack flight, cliffs, and rooftops
/// - Automatically boards open passenger <see cref="SeatComponent"/>s and performs Last-Stand Emergency Revive
/// </summary>
internal sealed class WingmanCompanionController
{
    private static readonly TimeSpan JetpackTickInterval = TimeSpan.FromMilliseconds(33);
    private static readonly Vector2 HumanSilhouette = new(0.6f, 1.8f);

    private static readonly FieldInfo? CosPrimaryFovField =
        typeof(PerceptionProfileDefinition).GetField("_cosPrimaryFOVHalf", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? CosSecondaryFovField =
        typeof(PerceptionProfileDefinition).GetField("_cosSecondaryFOVHalf", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly MethodInfo? TryUseConsumableByDefMethod =
        typeof(CharacterConsumablesComponent).GetMethod(
            "TryUseConsumableByDefinition",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            binder: null,
            types: [typeof(ConsumableDefinition)],
            modifiers: null);

    private readonly VirtualEffectiveHpController _virtualHp;
    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly SmokeAndWeatherDirector _smokeAndWeather;
    private readonly Func<Action, TimeSpan, bool> _tryEnqueueDelayed;
    private readonly List<ActiveWingman> _wingmen = new();
    private readonly List<WingmanJetpackArc> _activeJetpackArcs = new();

    private WingmanSettings _settings = new();
    private DateTime? _respawnAllowedAtUtc;
    private DateTime _nextReviveAllowedAtUtc = DateTime.MinValue;
    private DateTime _nextMedicPulseAtUtc = DateTime.MinValue;
    private DateTime _nextContactCalloutAtUtc = DateTime.MinValue;
    private DateTime _nextSixCheckAtUtc = DateTime.MinValue;
    private DateTime _nextTangoDownAtUtc = DateTime.MinValue;
    private int _previousEngagedHostileCount;
    private bool _jetpackLoopScheduled;
    private Session? _lastClientSession;
    private Session? _lastServerSession;
    private Session? _reconciledServerSession;

    public WingmanCompanionController(
        VirtualEffectiveHpController virtualHp,
        NpcDefinitionPatcher npcPatcher,
        SmokeAndWeatherDirector smokeAndWeather,
        Func<Action, TimeSpan, bool> tryEnqueueDelayed)
    {
        _virtualHp = virtualHp ?? throw new ArgumentNullException(nameof(virtualHp));
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
        _smokeAndWeather = smokeAndWeather ?? throw new ArgumentNullException(nameof(smokeAndWeather));
        _tryEnqueueDelayed = tryEnqueueDelayed ?? throw new ArgumentNullException(nameof(tryEnqueueDelayed));
    }

    public int ActiveWingmenCount
    {
        get
        {
            PruneDeadWingmen(null);
            return _wingmen.Count;
        }
    }

    public string? WingmanStatusText
    {
        get
        {
            PruneDeadWingmen(null);
            if (_wingmen.Count == 0)
            {
                if (!_settings.Enabled) return null;
                if (_respawnAllowedAtUtc.HasValue)
                {
                    var rem = Math.Max(0, (int)Math.Ceiling((_respawnAllowedAtUtc.Value - DateTime.UtcNow).TotalSeconds));
                    if (rem > 0) return $"Respawning ({rem}s)";
                }

                return "Deploying...";
            }

            var seatedCount = 0;
            for (var i = 0; i < _wingmen.Count; i++)
            {
                if (_wingmen[i].HasConfirmedSeat) seatedCount++;
            }

            if (seatedCount > 0)
            {
                return _wingmen.Count > seatedCount
                    ? $"{seatedCount} Seated · {_wingmen.Count - seatedCount} Escorting"
                    : $"{_wingmen[0].Callsign} · Seated";
            }

            if (_activeJetpackArcs.Count > 0)
            {
                return $"{_wingmen[0].Callsign} · Jetpack Boost";
            }

            if (_previousEngagedHostileCount > 0)
            {
                return $"{_wingmen[0].Callsign} · Engaging ({_previousEngagedHostileCount})";
            }

            return $"{_wingmen.Count} Active ({_settings.Order})";
        }
    }

    public event Action<string>? WingmanCueRaised;

    public event Action<string, TacticalVoicePersona, double>? WingmanTacticalCueRaised;

    public event Action<WorldTransform>? WingmanSpatialBarkRequested;

    public event Action<Session, Se2WorldContextScanner.PlayerContextInfo>? WingmanDeployedForLoadout;

    public bool IsFriendlyWingman(Entity? entity)
    {
        if (entity is null) return false;
        for (var i = 0; i < _wingmen.Count; i++)
        {
            if (ReferenceEquals(_wingmen[i].Entity, entity)) return true;
        }

        return false;
    }

    public void Apply(
        WingmanSettings settings,
        Session? serverSession = null,
        Session? clientSession = null,
        Se2WorldContextScanner.PlayerContextInfo? player = null,
        Random? rng = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var random = rng ?? Random.Shared;
        var wasEnabled = _settings.Enabled;
        _settings = settings;
        _lastServerSession = serverSession ?? _lastServerSession;
        _lastClientSession = clientSession ?? _lastClientSession;

        if (serverSession is { IsUnloading: false } && !ReferenceEquals(_reconciledServerSession, serverSession))
        {
            ReconcileOrphanedWingmen(serverSession);
        }

        PruneDeadWingmen(random);

        if (!settings.Enabled)
        {
            DespawnAllWingmen(serverSession ?? _lastServerSession);
            _respawnAllowedAtUtc = null;
            return;
        }

        if (!wasEnabled)
        {
            _respawnAllowedAtUtc = null;
        }

        var targetCount = settings.GenderMode == WingmanGenderMode.DuoMaleAndFemale ? 2 : 1;
        while (_wingmen.Count > targetCount)
        {
            var lastIdx = _wingmen.Count - 1;
            CloseSingleWingman(_wingmen[lastIdx], serverSession ?? _lastServerSession);
            _wingmen.RemoveAt(lastIdx);
        }

        for (var i = 0; i < _wingmen.Count; i++)
        {
            ConfigureWingmanStatsAndCombat(_wingmen[i], serverSession ?? _lastServerSession, random);
        }

        if (_wingmen.Count < targetCount &&
            serverSession is { IsUnloading: false } &&
            player is { PlayerPosition: not null } resolvedPlayer)
        {
            _respawnAllowedAtUtc = null;
            SpawnWingmanNow(serverSession, clientSession, resolvedPlayer, settings, random);
        }
    }

    public void PromoteRescuedVip(Entity vipEntity)
    {
        if (!Se2DefinitionHelper.IsEntityActive(vipEntity)) return;
        for (var i = 0; i < _wingmen.Count; i++)
        {
            if (ReferenceEquals(_wingmen[i].Entity, vipEntity)) return;
        }

        var vipWingman = new ActiveWingman(vipEntity, $"{_settings.Callsign}-VIP", isFemale: true, null, null);
        ConfigureWingmanStatsAndCombat(vipWingman, _lastServerSession, Random.Shared);
        _wingmen.Add(vipWingman);
        RaiseSwatCue(TacticalVocalCatalog.CueKeys.WingmanDeployed, isFemale: true, stereoPan: 0.0);
    }

    public void ProcessRuntimeTick(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return;
        }

        _lastServerSession = serverSession;
        _lastClientSession = clientSession;

        if (!ReferenceEquals(_reconciledServerSession, serverSession))
        {
            ReconcileOrphanedWingmen(serverSession);
        }

        PruneDeadWingmen(rng);

        var now = DateTime.UtcNow;
        var targetCount = _settings.GenderMode == WingmanGenderMode.DuoMaleAndFemale ? 2 : 1;
        if (_settings.Enabled && _wingmen.Count < targetCount)
        {
            if (!_respawnAllowedAtUtc.HasValue || now >= _respawnAllowedAtUtc.Value)
            {
                SpawnWingmanNow(serverSession, clientSession, player, _settings, rng);
            }
        }

        if (_wingmen.Count == 0) return;

        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        var hostiles = identities is not null ? Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities) : [];
        var playerEntity = Se2DefinitionHelper.IsEntityInServerScene(serverSession, player.CharacterEntity)
            ? player.CharacterEntity
            : Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition);
        var playerPos = player.PlayerPosition.Value;

        TickLastStandRevive(serverSession, clientSession, playerEntity, playerPos, now);
        TickWingmenBehavior(serverSession, clientSession, player, playerEntity, playerPos, hostiles, now);
    }

    public (bool Ok, string Message) SpawnWingmanNow(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        WingmanSettings settings,
        Random rng,
        bool suppressDeployCue = false)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot deploy Wingman: no active server session or player position.");
        }

        _lastServerSession = serverSession;
        _lastClientSession = clientSession;
        PruneDeadWingmen(rng);

        var targetCount = settings.GenderMode == WingmanGenderMode.DuoMaleAndFemale ? 2 : 1;
        if (_wingmen.Count >= targetCount)
        {
            return (true, $"{_wingmen.Count} SPERA Wingman unit(s) already active.");
        }

        var dm = Singleton<DefinitionManager>.Instance;
        var spawner = Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(serverSession);
        if (dm is null || spawner is null)
        {
            return (false, "NPCSpawner unavailable.");
        }

        var riflePrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleServerPrefab);
        // CRITICAL (SE2 4.1.1.32+): Never use StandardFightBt here — Keen repurposed StandardFight.def as
        // "First FTUE NPC only" with nerfed no-cover combat and a 16-second male FTUE Grinder voice bark
        // (FTUENPC_Bark.def / event:/Dialog/NPCBarks/FTUENPCBark) whenever the player is within 20 m.
        // PatrolAndRestBt with ClearPatrol() gives Valkyrie-1 full tactical cover, grenade-dodge, and female
        // combat barks while failing AcquirePatrolPathNode cleanly when idle so she never leaves formation.
        var bt = Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PatrolAndRestBt)
                 ?? Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.StaticGuardBt);
        if (riflePrefab is null || bt is null)
        {
            return (false, "Wingman behavior tree or weapon prefab unavailable.");
        }

        var playerPos = player.PlayerPosition.Value;
        var spawnedCount = 0;
        var toSpawn = targetCount - _wingmen.Count;
        for (var i = 0; i < toSpawn; i++)
        {
            var slotIndex = _wingmen.Count;
            var useFemale = settings.GenderMode switch
            {
                WingmanGenderMode.Female => true,
                WingmanGenderMode.Male => false,
                WingmanGenderMode.DuoMaleAndFemale => slotIndex % 2 == 0,
                _ => rng.Next(2) == 0
            };

            var prefabGuid = useFemale ? Se2DefinitionHelper.VanillaGuids.SperaFemaleNpcPrefab : Se2DefinitionHelper.VanillaGuids.SperaMaleNpcPrefab;
            var prefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, prefabGuid);
            if (prefab is null) continue;

            var callsign = targetCount > 1 ? $"{settings.Callsign}-{slotIndex + 1}" : settings.Callsign;
            var wt = ComputeWingmanFormationSlot(serverSession, player, playerPos, slotIndex);
            var spawned = spawner.SpawnNPC(prefab, in wt, hostile: false, bt, $"CD_Wingman_{callsign}", riflePrefab);
            if (!Se2DefinitionHelper.IsEntityActive(spawned.Character)) continue;

            var marker = Se2GpsHelper.TryCreateMarker(
                serverSession,
                $"★ {callsign}",
                $"Allied SPERA Wingman ({settings.Order})",
                wt.Position,
                new ColorSRGB(0.25f, 0.85f, 1f, 1f),
                spawned.Character,
                new Vector3(0, 2.2f, 0));

            var wingman = new ActiveWingman(spawned.Character, callsign, useFemale, marker, null)
            {
                LastSamplePos = wt.Position
            };
            ConfigureWingmanStatsAndCombat(wingman, serverSession, rng);

            // Clear any ambient patrol path regardless of initial order mode, then connect to follow player if applicable.
            var aiMove = Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(spawned.Character);
            aiMove?.ClearPatrol();
            if (settings.Order is WingmanOrderMode.FollowAndAssist or WingmanOrderMode.FieldMedic)
            {
                Se2DefinitionHelper.TryMoveNpcTo(aiMove, wt.Position, true, true, MoveSpeed.Walk, 0f, 1.8f);
            }

            _wingmen.Add(wingman);
            _smokeAndWeather.SpawnFlashBurst(clientSession, wt.Position, wt.Orientation);
            spawnedCount++;
        }

        if (spawnedCount > 0)
        {
            _respawnAllowedAtUtc = null;
            if (!suppressDeployCue)
            {
                var leadFemale = _wingmen.Count == 0 || _wingmen[0].IsFemale;
                RaiseSwatCue(TacticalVocalCatalog.CueKeys.WingmanDeployed, leadFemale, stereoPan: 0.0);
                _nextSixCheckAtUtc = DateTime.UtcNow.AddSeconds(30.0);
                WingmanDeployedForLoadout?.Invoke(serverSession, player);
            }
        }

        return (spawnedCount > 0, spawnedCount > 0
            ? $"Deployed {spawnedCount} friendly SPERA Wingman unit(s) [{settings.Callsign}] in {settings.Order} mode."
            : "Failed to spawn SPERA Wingman.");
    }

    public (bool Ok, string Message) DespawnWingmenNow(Session? serverSession)
    {
        var resolvedServer = serverSession ?? _lastServerSession;
        var count = _wingmen.Count;
        DespawnAllWingmen(resolvedServer);
        var sweptOrphans = ReconcileOrphanedWingmen(resolvedServer);
        _respawnAllowedAtUtc = null;
        var total = count + sweptOrphans;
        return (true, total > 0
            ? $"Dismissed {total} SPERA Wingman unit(s)."
            : "No active SPERA Wingman units to dismiss.");
    }

    public (bool Ok, string Message) IssueOrder(JsonElement? parameters)
    {
        var order = Se2DefinitionHelper.TryReadEnum<WingmanOrderMode>(parameters, "order");
        if (order.HasValue)
        {
            _settings = _settings with { Order = order.Value };
        }
        else
        {
            var next = (WingmanOrderMode)(((int)_settings.Order + 1) % Enum.GetValues<WingmanOrderMode>().Length);
            _settings = _settings with { Order = next };
        }

        foreach (var w in _wingmen)
        {
            if (_settings.Order == WingmanOrderMode.HoldPosition &&
                Se2WorldContextScanner.TryReadWorldTransform(w.Entity, out var wt))
            {
                w.AnchorPos = wt.Position;
                Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(w.Entity)?.Stop();
            }
            else
            {
                w.AnchorPos = null;
            }
        }

        var orderCue = _settings.Order switch
        {
            WingmanOrderMode.HoldPosition => TacticalVocalCatalog.CueKeys.WingmanOrderHold,
            WingmanOrderMode.GuardBase => TacticalVocalCatalog.CueKeys.WingmanOrderGuard,
            WingmanOrderMode.FieldMedic => TacticalVocalCatalog.CueKeys.WingmanOrderMedic,
            _ => TacticalVocalCatalog.CueKeys.WingmanOrderFollow
        };
        if (_wingmen.Count > 0)
        {
            RaiseSwatCue(orderCue, _wingmen[0].IsFemale, stereoPan: 0.0);
        }

        return (true, $"Wingman order set to {_settings.Order}.");
    }

    public void Reset(Session? serverSession)
    {
        var resolvedServer = serverSession ?? _lastServerSession;
        DespawnAllWingmen(resolvedServer);
        if (resolvedServer is { IsUnloading: false })
        {
            ReconcileOrphanedWingmen(resolvedServer);
        }

        _reconciledServerSession = null;
        _lastServerSession = null;
        _respawnAllowedAtUtc = null;
        _previousEngagedHostileCount = 0;
    }

    /// <summary>
    /// Cleans up leftover Combat Director Wingmen and their stale <c>CD_*</c> GPS markers that survived a world
    /// save/crash/reload and are no longer tracked by this controller. Never touches genuine vanilla SE2 SPERA NPCs.
    /// </summary>
    public int ReconcileOrphanedWingmen(Session? serverSession)
    {
        if (serverSession is null || serverSession.IsUnloading)
        {
            return 0;
        }

        var activeEntities = new HashSet<Entity>(ReferenceEqualityComparer.Instance);
        var activeMarkers = new HashSet<GPSMarker>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < _wingmen.Count; i++)
        {
            activeEntities.Add(_wingmen[i].Entity);
            if (_wingmen[i].Marker?.Marker is { } trackedMarker)
            {
                activeMarkers.Add(trackedMarker);
            }
        }

        var (markerEntities, removedMarkers) = Se2GpsHelper.CollectAndRemoveOrphanedWingmanMarkers(serverSession, activeMarkers);

        var orphanEntities = new HashSet<Entity>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < markerEntities.Count; i++)
        {
            var e = markerEntities[i];
            if (!activeEntities.Contains(e) && Se2DefinitionHelper.IsEntityActive(e))
            {
                orphanEntities.Add(e);
            }
        }

        foreach (var entity in Se2WorldContextScanner.SafeEnumerateEntities(serverSession.Entities))
        {
            if (activeEntities.Contains(entity) || !Se2DefinitionHelper.IsEntityActive(entity))
            {
                continue;
            }

            var debugName = entity.DebugName ?? string.Empty;
            if (debugName.StartsWith("CD_Wingman_", StringComparison.OrdinalIgnoreCase))
            {
                orphanEntities.Add(entity);
            }
        }

        var despawned = 0;
        var names = new List<string>(orphanEntities.Count);
        foreach (var orphan in orphanEntities)
        {
            _virtualHp.UnregisterNpc(orphan);
            var orphanName = string.IsNullOrWhiteSpace(orphan.DebugName)
                ? Se2WorldContextScanner.TryReadEntityPackedId(orphan, orphan)
                : orphan.DebugName;
            if (Se2DefinitionHelper.FindComponentOnEntity<SeatableComponent>(orphan) is { CurrentSeat: SeatComponent orphanSeat } &&
                Se2DefinitionHelper.IsServerSimulationSeat(serverSession, orphanSeat))
            {
                var capturedOrphan = orphan;
                if (Se2DefinitionHelper.TryUnboardSeatOnServerThread(
                        serverSession,
                        orphanSeat,
                        capturedOrphan,
                        () => Se2DefinitionHelper.SafeCloseServerEntity(serverSession, capturedOrphan)))
                {
                    despawned++;
                    names.Add(orphanName);
                    continue;
                }
            }

            if (Se2DefinitionHelper.SafeCloseServerEntity(serverSession, orphan))
            {
                despawned++;
                names.Add(orphanName);
            }
        }

        _reconciledServerSession = serverSession;

        if (despawned > 0 || removedMarkers > 0)
        {
            BridgeDiagnosticsLogger.Info(
                "Wingman",
                $"Reconciled leftover saved Wingman state: despawned {despawned} orphaned unit(s) [{string.Join(", ", names)}], removed {removedMarkers} stale GPS marker(s).");
        }

        return despawned;
    }

    private void DespawnAllWingmen(Session? serverSession)
    {
        _activeJetpackArcs.Clear();
        for (var i = _wingmen.Count - 1; i >= 0; i--)
        {
            CloseSingleWingman(_wingmen[i], serverSession);
        }

        _wingmen.Clear();
    }

    private void CloseSingleWingman(ActiveWingman w, Session? serverSession)
    {
        Se2GpsHelper.TryRemoveMarker(w.Marker);
        CancelJetpackArcFor(w.Entity);

        SeatComponent? seatToClear;
        lock (w.SeatSync)
        {
            seatToClear = w.BoardedSeat ?? w.PendingBoardSeat;
            w.BoardedSeat = null;
            w.PendingBoardSeat = null;
            w.BoardedGridEntity = null;
            w.IsUnboardingPending = false;
            w.PendingBoardCue = false;
        }

        if (serverSession is not null && Se2DefinitionHelper.IsEntityActive(w.Entity))
        {
            _virtualHp.UnregisterNpc(w.Entity);
            var wingmanEntity = w.Entity;
            if (seatToClear is not null && !serverSession.IsUnloading)
            {
                Se2DefinitionHelper.TryUnboardSeatOnServerThread(
                    serverSession,
                    seatToClear,
                    wingmanEntity,
                    () => Se2DefinitionHelper.SafeCloseServerEntity(serverSession, wingmanEntity));
                return;
            }

            Se2DefinitionHelper.SafeCloseServerEntity(serverSession, wingmanEntity);
        }
    }

    private void ConfigureWingmanStatsAndCombat(ActiveWingman w, Session? serverSession, Random rng)
    {
        if (!Se2DefinitionHelper.IsEntityActive(w.Entity)) return;

        Se2DefinitionHelper.SuppressFtueBarkOnNpc(w.Entity);

        // 1. Virtual HP (re-applied cleanly even after Coordinator RestorePreviousMutationsInternal).
        var hpMult = (float)Math.Clamp(_settings.HealthMultiplier.Resolve(rng), 0.5, 50.0);
        _virtualHp.RegisterOrUpdateNpc(w.Entity, hpMult);

        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return;

        // 2. Cloned 360-degree long-range PerceptionProfileDefinition so the Wingman spots & locks threats immediately.
        var perception = serverSession is not null
            ? Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession)
            : null;
        var percState = perception?.GetPerceptionState(w.Entity);
        var basePerc = percState?.Profile ?? Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PerceptionProfile);
        if (percState is not null && basePerc is not null)
        {
            try
            {
                var percClone = BridgeReflectionHelpers.CloneViaMemberwise(basePerc);
                BridgeReflectionHelpers.SetMemberValue(percClone, nameof(PerceptionProfileDefinition.VisionMaxDistance), 185f);
                BridgeReflectionHelpers.SetMemberValue(percClone, nameof(PerceptionProfileDefinition.PrimaryFOVDegrees), 360f);
                BridgeReflectionHelpers.SetMemberValue(percClone, nameof(PerceptionProfileDefinition.SecondaryFOVDegrees), 360f);
                BridgeReflectionHelpers.SetMemberValue(percClone, nameof(PerceptionProfileDefinition.HearingMaxDistance), 165f);
                BridgeReflectionHelpers.SetMemberValue(percClone, nameof(PerceptionProfileDefinition.RaycastInterval), 0.08f);
                try { CosPrimaryFovField?.SetValue(percClone, null); } catch { }
                try { CosSecondaryFovField?.SetValue(percClone, null); } catch { }
                percState.Profile = percClone;
            }
            catch (Exception ex)
            {
                BridgeDiagnosticsLogger.Warn("Wingman", "Could not clone Wingman perception profile.", ex);
            }
        }

        // 3. Cloned NPCDefinition + BoatmanTargeting scaled by WingmanSettings.AccuracyMultiplier (replaces GenericNPC MaxTargetRadius=4).
        var npcComp = Se2DefinitionHelper.FindComponentOnEntity<NPCComponent>(w.Entity);
        var baseTargeting = Se2DefinitionHelper.TryGetDef<AITargetingDefinition>(dm, Se2DefinitionHelper.VanillaGuids.BoatmanTargeting)
                            ?? npcComp?.Definition?.Targeting;
        if (npcComp?.Definition is { } origNpcDef && baseTargeting is not null)
        {
            try
            {
                var clonedNpc = BridgeReflectionHelpers.CloneViaMemberwise(origNpcDef);
                var clonedTargeting = BridgeReflectionHelpers.CloneViaMemberwise(baseTargeting);
                var accMult = Math.Clamp((float)_settings.AccuracyMultiplier.Resolve(rng), 0.25f, 3.0f);
                var newAcc = Math.Clamp(0.80f * accMult, 0.25f, 1.0f);
                var newMaxErr = Math.Clamp(0.055f / Math.Max(0.35f, accMult), 0.008f, 0.35f);
                var rifleDev = Math.Max(0.002f, _npcPatcher.CurrentRifleMinDev);
                var engageMeters = Math.Max(110f, Math.Min(180f, _npcPatcher.CurrentRifleMaxRange));
                var aimScale = AITargetingDefinition.GetAimErrorScale(newAcc);
                var prefHit = Math.Clamp(
                    AITargetingDefinition.EstimateHitChance(engageMeters, HumanSilhouette, rifleDev, aimScale, newMaxErr),
                    0.001f,
                    0.85f);
                var minOpen = Math.Clamp(prefHit * 0.20f, 0f, 0.35f);

                BridgeReflectionHelpers.SetMemberValue(clonedTargeting, nameof(AITargetingDefinition.ShootingAccuracy), newAcc);
                BridgeReflectionHelpers.SetMemberValue(clonedTargeting, nameof(AITargetingDefinition.MaxAimError), newMaxErr);
                BridgeReflectionHelpers.SetMemberValue(clonedTargeting, nameof(AITargetingDefinition.PreferredHitChance), prefHit);
                BridgeReflectionHelpers.SetMemberValue(clonedTargeting, nameof(AITargetingDefinition.MinOpenFireHitChance), minOpen);
                BridgeReflectionHelpers.SetMemberValue(clonedTargeting, "MaxTargetRadius", 50f);
                BridgeReflectionHelpers.SetMemberValue(clonedNpc, nameof(NPCDefinition.Targeting), clonedTargeting);
                BridgeReflectionHelpers.SetMemberValue(npcComp, nameof(NPCComponent.Definition), clonedNpc);
            }
            catch (Exception ex)
            {
                BridgeDiagnosticsLogger.Warn("Wingman", "Could not configure Wingman combat targeting.", ex);
            }
        }

        // 4. Companion movement responsiveness so the Wingman keeps pace with a sprinting player on foot.
        var aiMove = Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(w.Entity);
        if (aiMove is not null)
        {
            aiMove.ClearPatrol();
            if (w.OriginalSpeeds is null)
            {
                w.OriginalSpeeds = (aiMove.WalkSpeedMultiplier, aiMove.RunSpeedMultiplier, aiMove.Acceleration, aiMove.Deceleration);
            }

            var baseSpeed = w.OriginalSpeeds.Value;
            var sharedComp = Math.Max(0.25f, _npcPatcher.SharedPlayerMoveScale);
            aiMove.WalkSpeedMultiplier = Math.Clamp((baseSpeed.Walk * 1.25f) / sharedComp, 0.5f, 6.0f);
            aiMove.RunSpeedMultiplier = Math.Clamp((baseSpeed.Run * 1.48f) / sharedComp, 0.8f, 8.0f);
            aiMove.Acceleration = Math.Clamp((baseSpeed.Acc * 1.65f) / sharedComp, 2.0f, 40.0f);
            aiMove.Deceleration = Math.Clamp((baseSpeed.Dec * 1.55f) / sharedComp, 2.0f, 40.0f);
        }
    }

    /// <summary>
    /// Pushes generic ambient/contact chatter timers forward so scripted War Demo wave announcements
    /// speak clearly without generic buddy callouts queuing right behind them.
    /// </summary>
    public void SuppressGenericChatterForSeconds(double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(Math.Clamp(seconds, 1.0, 60.0));
        if (until > _nextContactCalloutAtUtc) _nextContactCalloutAtUtc = until;
        if (until > _nextSixCheckAtUtc) _nextSixCheckAtUtc = until;
        if (until > _nextTangoDownAtUtc) _nextTangoDownAtUtc = until;
    }

    private void TickLastStandRevive(
        Session serverSession,
        Session? clientSession,
        Entity? playerEntity,
        Vector3D playerPos,
        DateTime now)
    {
        if (!_settings.EnableLastStandPlayerRevive || playerEntity is null || now < _nextReviveAllowedAtUtc)
        {
            return;
        }

        var playerLife = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(playerEntity);
        if (playerLife is null || !playerLife.IsAlive)
        {
            return;
        }

        var triggerThreshold = Math.Max(35f, playerLife.MaxHealth * 0.28f);
        if (playerLife.Health > triggerThreshold)
        {
            return;
        }

        foreach (var w in _wingmen)
        {
            if (Se2WorldContextScanner.TryReadWorldTransform(w.Entity, out var wWt) &&
                Se2DefinitionHelper.DistanceBetween(wWt.Position, playerPos) <= 40.0)
            {
                _nextReviveAllowedAtUtc = now.AddSeconds(_settings.EnableTalkativeComms ? 45.0 : 90.0);
                var appliedNativeMedkit = TryApplyRealPlayerMedkit(playerEntity, playerLife, out var configuredMedkitHeal);
                if (appliedNativeMedkit)
                {
                    // Provide an immediate +75 HP trauma buffer while SE2's native Medkit effect heals over its duration.
                    var missing = Math.Max(0f, playerLife.MaxHealth - playerLife.Health);
                    if (missing > 1f)
                    {
                        playerLife.Heal(Math.Min(75f, missing));
                    }
                }
                else
                {
                    var missing = Math.Max(0f, playerLife.MaxHealth - playerLife.Health);
                    if (missing > 1f)
                    {
                        playerLife.Heal(Math.Min(configuredMedkitHeal, missing));
                    }
                }

                _smokeAndWeather.SpawnSmokeCloud(clientSession, playerPos, Quaternion.Identity, 8.0, 12.0, 2.0f, "CD_WingmanRevive");
                SuppressGenericChatterForSeconds(8.0);
                RaiseSwatCue(TacticalVocalCatalog.CueKeys.WingmanRevive, w.IsFemale, stereoPan: 0.0);
                BridgeDiagnosticsLogger.Info(
                    "Wingman",
                    $"{w.Callsign} applied emergency Medkit (nativeUsed={appliedNativeMedkit}, medkitHeal={configuredMedkitHeal:0} HP + tactical smoke)!");
                break;
            }
        }
    }

    private static bool TryApplyRealPlayerMedkit(Entity playerEntity, CharacterLifeComponent playerLife, out float configuredHealAmount)
    {
        configuredHealAmount = Math.Max(100f, playerLife.MaxHealth * 0.45f);
        try
        {
            var dm = Singleton<DefinitionManager>.Instance;
            if (dm is null) return false;

            var medkitDef = Se2DefinitionHelper.TryGetDef<ConsumableDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall);
            if (medkitDef is null) return false;

            if (medkitDef.Effects.Length > 0 && medkitDef.Effects[0].Amount > 1f)
            {
                configuredHealAmount = medkitDef.Effects[0].Amount;
            }

            // Ensure at least 1 Medkit exists in the player's ConsumableInventory (Valkyrie-1 supplies one if empty).
            Se2DefinitionHelper.EnsureMinimumInventoryItemCount(playerEntity, dm, Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall, 1);

            var consumablesComp = Se2DefinitionHelper.FindComponentOnEntity<CharacterConsumablesComponent>(playerEntity);
            if (consumablesComp is null || TryUseConsumableByDefMethod is null)
            {
                return false;
            }

            var inv = consumablesComp.ConsumablesInventory;
            var beforeCount = inv is not null ? (double)inv.CountItem(medkitDef) : 0.0;
            var beforeEffects = consumablesComp.CurrentEffects?.Count ?? 0;

            _ = TryUseConsumableByDefMethod.Invoke(consumablesComp, [medkitDef]);

            var afterCount = inv is not null ? (double)inv.CountItem(medkitDef) : 0.0;
            var afterEffects = consumablesComp.CurrentEffects?.Count ?? 0;
            return afterCount < beforeCount - 0.01 || afterEffects > beforeEffects;
        }
        catch
        {
            return false;
        }
    }

    private void TickWingmenBehavior(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Entity? playerEntity,
        Vector3D playerPos,
        IReadOnlyList<CharacterLifeComponent> hostiles,
        DateTime now)
    {
        var baseCenter = _npcPatcher.ResolvedBaseCenterPosition ?? playerPos;
        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
        var percElapsed = Se2DefinitionHelper.GetPerceptionElapsedTime(perception);
        var rawPilotedGridEntity = _settings.AutoBoardPlayerVehicle ? player.PilotedGrid?.Entity : null;
        var pilotedGridEntity = Se2DefinitionHelper.IsEntityInServerScene(serverSession, rawPilotedGridEntity)
            ? rawPilotedGridEntity
            : null;
        List<SeatComponent>? candidateVehicleSeats = null;
        HashSet<SeatComponent>? claimedVehicleSeats = null;

        if (pilotedGridEntity is not null)
        {
            claimedVehicleSeats = new HashSet<SeatComponent>(ReferenceEqualityComparer.Instance);
            for (var sIdx = 0; sIdx < _wingmen.Count; sIdx++)
            {
                var wm = _wingmen[sIdx];
                ReconcileWingmanSeatState(wm, serverSession, pilotedGridEntity, player, playerPos, now);
                lock (wm.SeatSync)
                {
                    if (wm.BoardedSeat is not null) claimedVehicleSeats.Add(wm.BoardedSeat);
                    if (wm.PendingBoardSeat is not null) claimedVehicleSeats.Add(wm.PendingBoardSeat);
                }
            }
        }
        else
        {
            for (var sIdx = 0; sIdx < _wingmen.Count; sIdx++)
            {
                ReconcileWingmanSeatState(_wingmen[sIdx], serverSession, pilotedGridEntity: null, player, playerPos, now);
            }
        }

        for (var i = 0; i < _wingmen.Count; i++)
        {
            var w = _wingmen[i];
            if (!Se2DefinitionHelper.IsEntityActive(w.Entity)) continue;

            // 1. Handle vehicle passenger-seat / 2nd-cockpit boarding & server-thread dismount
            if (w.IsSeatedOrTransitioning)
            {
                CancelJetpackArcFor(w.Entity);
                continue;
            }

            // Skip ground steering while mid-air on a 33 ms Jetpack Thruster Boost arc.
            if (IsWingmanMidJetpackArc(w.Entity))
            {
                continue;
            }

            if (pilotedGridEntity is not null &&
                claimedVehicleSeats is not null &&
                !Se2DefinitionHelper.IsNpcRagdolledOrMalfunctioning(w.Entity) &&
                Se2WorldContextScanner.TryReadWorldTransform(w.Entity, out var wWt) &&
                Se2DefinitionHelper.DistanceBetween(wWt.Position, playerPos) <= 40.0)
            {
                candidateVehicleSeats ??= OrderCandidateSeatsForWingmen(
                    ProceduralEncounterGridFactory.FindComponentsOnGrid<SeatComponent>(serverSession, pilotedGridEntity));

                SeatComponent? chosenSeat = null;
                foreach (var seat in candidateVehicleSeats)
                {
                    if (Se2DefinitionHelper.IsServerSimulationSeat(serverSession, seat) &&
                        !seat.HasPilot &&
                        seat.Pilot is null &&
                        seat.IsFunctional &&
                        !claimedVehicleSeats.Contains(seat) &&
                        seat.CanSeat(w.Entity))
                    {
                        chosenSeat = seat;
                        break;
                    }
                }

                if (chosenSeat is not null)
                {
                    claimedVehicleSeats.Add(chosenSeat);
                    CancelJetpackArcFor(w.Entity);
                    ClearHostileTargetLock(
                        perception?.GetPerceptionState(w.Entity),
                        Se2DefinitionHelper.FindComponentOnEntity<BehaviorTreeComponent>(w.Entity),
                        Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(w.Entity));

                    lock (w.SeatSync)
                    {
                        w.PendingBoardSeat = chosenSeat;
                        w.BoardedGridEntity = pilotedGridEntity;
                        w.BoardingRequestedUtc = now;
                    }

                    var capturedWingman = w;
                    var capturedSeat = chosenSeat;
                    if (!Se2DefinitionHelper.TryBoardSeatOnServerThread(
                            serverSession,
                            capturedSeat,
                            capturedWingman.Entity,
                            boarded =>
                            {
                                lock (capturedWingman.SeatSync)
                                {
                                    if (!ReferenceEquals(capturedWingman.PendingBoardSeat, capturedSeat))
                                    {
                                        return;
                                    }

                                    if (boarded)
                                    {
                                        capturedWingman.BoardedSeat = capturedSeat;
                                        capturedWingman.PendingBoardSeat = null;
                                        capturedWingman.PendingBoardCue = true;
                                    }
                                    else
                                    {
                                        capturedWingman.PendingBoardSeat = null;
                                        capturedWingman.BoardedGridEntity = null;
                                    }
                                }
                            }))
                    {
                        lock (w.SeatSync)
                        {
                            w.PendingBoardSeat = null;
                            w.BoardedGridEntity = null;
                        }

                        claimedVehicleSeats.Remove(chosenSeat);
                    }
                    else
                    {
                        continue;
                    }
                }
            }

            if (!Se2WorldContextScanner.TryReadWorldTransform(w.Entity, out var curWt)) continue;

            var pan = ComputeStereoPan(player, curWt.Position);

            // Track Wingman taking heavy fire (checks virtual HP shield pool first, then native CharacterLifeComponent HP).
            var talkative = _settings.EnableTalkativeComms;
            var dropFrac = talkative ? 0.12 : 0.15;
            if (_virtualHp.TryGetState(w.Entity, out var curVHp, out var maxVHp) && maxVHp > 1.0)
            {
                if (w.LastKnownHealth > 0f && (w.LastKnownHealth - curVHp) >= (maxVHp * dropFrac) && now >= w.NextTakingFireCueUtc)
                {
                    w.NextTakingFireCueUtc = now.AddSeconds(talkative ? 19.0 : 25.0);
                    RaiseSwatCue(TacticalVocalCatalog.CueKeys.WingmanTakingFire, w.IsFemale, pan);
                    if (talkative) WingmanSpatialBarkRequested?.Invoke(curWt);
                }

                w.LastKnownHealth = (float)curVHp;
            }
            else
            {
                var wLife = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(w.Entity);
                if (wLife is not null && wLife.IsAlive && wLife.MaxHealth > 1f)
                {
                    if (w.LastKnownHealth > 0f && (w.LastKnownHealth - wLife.Health) >= (wLife.MaxHealth * dropFrac) && now >= w.NextTakingFireCueUtc)
                    {
                        w.NextTakingFireCueUtc = now.AddSeconds(talkative ? 19.0 : 25.0);
                        RaiseSwatCue(TacticalVocalCatalog.CueKeys.WingmanTakingFire, w.IsFemale, pan);
                        if (talkative) WingmanSpatialBarkRequested?.Invoke(curWt);
                    }

                    w.LastKnownHealth = wLife.Health;
                }
            }

            // 2. Select highest-priority living hostile (favoring threats close to the player or Wingman)
            Entity? nearestHostile = null;
            var bestScore = double.MaxValue;
            var bestHostileDistToWingman = double.MaxValue;
            Vector3D nearestHostilePos = Vector3D.Zero;
            var nearbyHostilesCount = 0;

            foreach (var h in hostiles)
            {
                if (h.Entity is null || !h.IsAlive || !Se2WorldContextScanner.TryReadWorldTransform(h.Entity, out var hWt)) continue;
                var dWingman = Se2DefinitionHelper.DistanceBetween(curWt.Position, hWt.Position);
                var dPlayer = Se2DefinitionHelper.DistanceBetween(playerPos, hWt.Position);
                if (dWingman <= 95.0 || dPlayer <= 95.0)
                {
                    nearbyHostilesCount++;
                }

                if (dWingman <= 145.0 || dPlayer <= 125.0)
                {
                    var score = (dWingman * 0.65) + (dPlayer * 0.35);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestHostileDistToWingman = dWingman;
                        nearestHostile = h.Entity;
                        nearestHostilePos = hWt.Position;
                    }
                }
            }

            if (i == 0)
            {
                if (nearbyHostilesCount > 0 && (_previousEngagedHostileCount == 0 || talkative) && now >= _nextContactCalloutAtUtc)
                {
                    _nextContactCalloutAtUtc = now.AddSeconds(talkative ? 25.0 : 35.0);
                    if (talkative && _nextTangoDownAtUtc < now.AddSeconds(5.0))
                    {
                        _nextTangoDownAtUtc = now.AddSeconds(5.0);
                    }

                    RaiseSwatCue(TacticalVocalCatalog.CueKeys.WingmanContactIncoming, w.IsFemale, pan);
                    if (talkative) WingmanSpatialBarkRequested?.Invoke(curWt);
                }
                else if (nearbyHostilesCount < _previousEngagedHostileCount && _previousEngagedHostileCount > 0 && now >= _nextTangoDownAtUtc)
                {
                    _nextTangoDownAtUtc = now.AddSeconds(talkative ? 11.0 : 14.0);
                    RaiseSwatCue(TacticalVocalCatalog.CueKeys.WingmanTangoDown, w.IsFemale, pan);
                    if (talkative) WingmanSpatialBarkRequested?.Invoke(curWt);
                }
                else if (nearbyHostilesCount == 0 && _settings.Order == WingmanOrderMode.FollowAndAssist && now >= _nextSixCheckAtUtc)
                {
                    _nextSixCheckAtUtc = now.AddSeconds(30.0);
                    RaiseSwatCue(TacticalVocalCatalog.CueKeys.WingmanSixCheck, w.IsFemale, pan);
                }

                _previousEngagedHostileCount = nearbyHostilesCount;
            }

            var aiMove = Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(w.Entity);
            var percState = perception?.GetPerceptionState(w.Entity);
            var btComp = Se2DefinitionHelper.FindComponentOnEntity<BehaviorTreeComponent>(w.Entity);

            // 3. Direct PrimaryThreat combat lock (without HasAudioThreat so SyncToBlackboard never deletes ThreatEntity!)
            if (nearestHostile is not null)
            {
                LockPrimaryHostileTarget(percState, btComp, aiMove, nearestHostile, nearestHostilePos, bestHostileDistToWingman, percElapsed);
            }
            else
            {
                ClearHostileTargetLock(percState, btComp, aiMove);
            }

            // 4. Field Medic periodic top-up out of combat
            if (_settings.Order == WingmanOrderMode.FieldMedic &&
                nearestHostile is null &&
                playerEntity is not null &&
                now >= _nextMedicPulseAtUtc &&
                Se2DefinitionHelper.DistanceBetween(curWt.Position, playerPos) <= 10.0)
            {
                var playerLife = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(playerEntity);
                if (playerLife is not null && playerLife.IsAlive && playerLife.Health < playerLife.MaxHealth)
                {
                    playerLife.Heal(15f);
                    _nextMedicPulseAtUtc = now.AddSeconds(8.0);
                }
            }

            // 5. Tight player formation follow + Jetpack Thruster Boost catch-up
            var anchor = _settings.Order switch
            {
                WingmanOrderMode.GuardBase => baseCenter,
                WingmanOrderMode.HoldPosition => w.AnchorPos ?? curWt.Position,
                _ => playerPos
            };

            if (_settings.Order == WingmanOrderMode.HoldPosition)
            {
                var holdDist = Se2DefinitionHelper.DistanceBetween(curWt.Position, anchor);
                if (holdDist > 4.5)
                {
                    Se2DefinitionHelper.TryMoveNpcTo(aiMove, anchor, true, true, MoveSpeed.Sprint, 0f, 2.0f);
                }

                w.LastSamplePos = curWt.Position;
                w.StalledTicks = 0;
                continue;
            }

            var desiredSlot = _settings.Order == WingmanOrderMode.GuardBase
                ? Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, anchor, anchor, 4.0 * (i + 1), -2.5, 0.35)
                : ComputeWingmanFormationSlot(serverSession, player, anchor, i);

            var distToAnchor = Se2DefinitionHelper.DistanceBetween(curWt.Position, anchor);
            var distToSlot = Se2DefinitionHelper.DistanceBetween(curWt.Position, desiredSlot.Position);
            var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, anchor, player);
            var verticalDelta = Vector3D.Dot(anchor - curWt.Position, localUp);
            var escortingVehicle = player.PilotedGrid is not null;
            var isIndoorsOrCave = !escortingVehicle &&
                                  Se2DefinitionHelper.HasOverheadCover(serverSession, anchor, localUp, maxCeilingMeters: 16.0);

            // Detect navmesh / terrain / doorway stall when trying to reach player
            var stallDistanceThreshold = isIndoorsOrCave ? 5.0 : 10.0;
            if (distToSlot > stallDistanceThreshold)
            {
                var movedSinceLastTick = w.LastSamplePos.HasValue
                    ? Se2DefinitionHelper.DistanceBetween(curWt.Position, w.LastSamplePos.Value)
                    : 10.0;
                w.StalledTicks = movedSinceLastTick < 0.45 ? w.StalledTicks + 1 : 0;
            }
            else
            {
                w.StalledTicks = 0;
            }

            w.LastSamplePos = curWt.Position;

            // Check Jetpack Catch-Up / Indoor CQB Regroup for FollowAndAssist & FieldMedic
            // Outdoors: reserve aerial boost for genuinely long distances, tall climbs, or true stalls.
            // Indoors / caves: keep her close on your hip and NEVER launch high sky arcs into ceilings/roofs.
            if (_settings.Order is WingmanOrderMode.FollowAndAssist or WingmanOrderMode.FieldMedic)
            {
                if (isIndoorsOrCave)
                {
                    var needsIndoorRegroup =
                        now >= w.NextJetpackAllowedUtc &&
                        (distToAnchor > 14.0 ||
                         (distToSlot > 5.5 && w.StalledTicks >= 4));

                    if (needsIndoorRegroup)
                    {
                        var pathBlocked = Se2DefinitionHelper.TryRaycastPhysics(
                            serverSession,
                            curWt.Position + (localUp * 1.2),
                            desiredSlot.Position + (localUp * 1.2),
                            out _,
                            out _);

                        if (pathBlocked || distToAnchor > 24.0)
                        {
                            // Doorway/wall/cave corner blocked navmesh: crisp floor-snapped CQB reposition into player's room/tunnel.
                            RepositionWingmanIndoors(w, desiredSlot, localUp, clientSession, now);
                        }
                        else
                        {
                            // Clear indoor corridor: low-ceiling glide (0.35 m apex) so she stays well below cave/building roofs.
                            var duration = Math.Clamp(0.40 + (distToSlot * 0.025), 0.40, 0.75);
                            LaunchWingmanJetpackArc(w, i, curWt.Position, desiredSlot.Position, localUp, duration, arcApexMeters: 0.35, clientSession, now, postArcCooldownSeconds: 3.0);
                        }

                        continue;
                    }
                }
                else
                {
                    // Long-range anti-strand regroup before AISleepSessionComponent can freeze the companion
                    if (distToAnchor > 85.0)
                    {
                        var dropStart = desiredSlot.Position + (localUp * 16.0);
                        LaunchWingmanJetpackArc(w, i, dropStart, desiredSlot.Position, localUp, durationSeconds: 0.95, arcApexMeters: 2.0, clientSession, now);
                        continue;
                    }

                    var jetpackCatchUpThreshold = escortingVehicle ? 26.0 : 42.0;
                    var stallThresholdTicks = escortingVehicle ? 4 : 8;
                    var needsJetpackBoost =
                        now >= w.NextJetpackAllowedUtc &&
                        ((verticalDelta > 4.5 && distToAnchor > 10.0) ||
                         distToAnchor > jetpackCatchUpThreshold ||
                         (distToSlot > 12.0 && w.StalledTicks >= stallThresholdTicks));

                    if (needsJetpackBoost)
                    {
                        var duration = Math.Clamp(0.85 + (distToSlot * 0.022), 0.90, 1.70);
                        var apex = Math.Clamp(4.5 + Math.Max(0.0, verticalDelta * 0.35) + (distToSlot * 0.14), 4.5, 16.0);
                        var cooldownAfter = escortingVehicle ? 2.75 : 6.0;
                        LaunchWingmanJetpackArc(w, i, curWt.Position, desiredSlot.Position, localUp, duration, apex, clientSession, now, cooldownAfter);
                        continue;
                    }
                }
            }

            // Ground locomotion with hysteresis: tighter CQB follow indoors/caves, natural open spacing outdoors.
            var moveSlotThreshold = isIndoorsOrCave ? 2.6 : 5.0;
            var moveAnchorThreshold = isIndoorsOrCave ? 3.6 : 6.5;
            var stopSlotThreshold = isIndoorsOrCave ? 2.0 : 4.0;
            var combatTetherDistance = isIndoorsOrCave ? 12.0 : 28.0;

            if (nearestHostile is null)
            {
                if (distToSlot > moveSlotThreshold || distToAnchor > moveAnchorThreshold)
                {
                    var speed = distToSlot > (isIndoorsOrCave ? 6.0 : 12.0) ? MoveSpeed.Sprint : MoveSpeed.Walk;
                    Se2DefinitionHelper.TryMoveNpcTo(aiMove, desiredSlot.Position, true, true, speed, 0f, isIndoorsOrCave ? 1.5f : 2.5f);
                }
                else if (distToSlot <= stopSlotThreshold)
                {
                    aiMove?.ClearPatrol();
                    aiMove?.Stop();
                }
            }
            else if (distToAnchor > combatTetherDistance)
            {
                // Pull companion back toward player's flank if combat pulls them too far away
                Se2DefinitionHelper.TryMoveNpcTo(aiMove, desiredSlot.Position, true, true, MoveSpeed.Sprint, 0f, isIndoorsOrCave ? 2.2f : 4.0f);
            }
        }
    }

    private static void LockPrimaryHostileTarget(
        PerceptionState? percState,
        BehaviorTreeComponent? btComp,
        AIMovementComponent? aiMove,
        Entity hostileEntity,
        Vector3D hostilePos,
        double distMeters,
        double percElapsed)
    {
        try
        {
            if (percState is not null)
            {
                // Crucial: HasAudioThreat MUST stay false while locking ThreatEntity, otherwise
                // PerceptionSessionComponent.SyncToBlackboard erases ThreatEntity whenever LOS momentarily breaks!
                percState.HasAudioThreat = false;
                percState.RestoreAlertness(AlertnessState.Alert, 1.0f);
                percState.AlertnessDecayDelayMultiplier = Math.Max(percState.AlertnessDecayDelayMultiplier, 4.0f);

                var target = percState.GetOrCreateTarget(hostileEntity);
                target.Relationship = Relationship.Hostile;
                target.IsDead = false;
                target.PerceivedPosition = hostilePos;
                target.PositionUncertaintyRadius = 0f;
                target.PerceivedAmount = 1.0f;
                target.HasLineOfSight = true;
                target.IsInPrimaryFOV = true;
                target.IsInSecondaryFOV = true;
                target.LastPerceivedTime = percElapsed;
                if (target.FirstPerceivedTime <= 0.0)
                {
                    target.FirstPerceivedTime = percElapsed;
                }

                target.MemoryDuration = Math.Max(target.MemoryDuration, 25.0);
                percState.PrimaryThreat = target;
            }

            var bb = btComp?.EntityBlackboard;
            if (bb is not null)
            {
                bb.Set(PerceptionBlackboardKeys.AlertnessState, (int)AlertnessState.Alert);
                bb.Set(PerceptionBlackboardKeys.AlertnessLevel, 1.0f);
                bb.Set(PerceptionBlackboardKeys.HasThreat, true);
                bb.Set(PerceptionBlackboardKeys.ThreatEntity, hostileEntity);
                bb.Set(PerceptionBlackboardKeys.ThreatPosition, hostilePos);
            }

            if (distMeters <= 135.0)
            {
                aiMove?.SetFacingOverride(hostileEntity, hostilePos, 360f);
            }
        }
        catch
        {
        }
    }

    private static void ClearHostileTargetLock(
        PerceptionState? percState,
        BehaviorTreeComponent? btComp,
        AIMovementComponent? aiMove)
    {
        try
        {
            aiMove?.ClearFacingOverride();

            if (percState is not null)
            {
                percState.HasAudioThreat = false;
                if (percState.PrimaryThreat is { } pt &&
                    (pt.IsDead || !Se2DefinitionHelper.IsEntityActive(pt.Entity)))
                {
                    percState.PrimaryThreat = null;
                }

                if (percState.PrimaryThreat is null && percState.Alertness != AlertnessState.Idle)
                {
                    percState.RestoreAlertness(AlertnessState.Idle, 0f);
                }
            }

            var bb = btComp?.EntityBlackboard;
            if (bb is not null)
            {
                bb.Set(PerceptionBlackboardKeys.AlertnessState, (int)AlertnessState.Idle);
                bb.Set(PerceptionBlackboardKeys.AlertnessLevel, 0f);
                bb.Set(PerceptionBlackboardKeys.HasThreat, false);
                bb.Remove(PerceptionBlackboardKeys.ThreatEntity);
                bb.Remove(PerceptionBlackboardKeys.ThreatPosition);
            }
        }
        catch
        {
        }
    }

    private void ReconcileWingmanSeatState(
        ActiveWingman w,
        Session serverSession,
        Entity? pilotedGridEntity,
        Se2WorldContextScanner.PlayerContextInfo player,
        Vector3D playerPos,
        DateTime now)
    {
        SeatComponent? seatToUnboard = null;
        var emitBoardCue = false;
        var resumeBehaviorTree = false;

        lock (w.SeatSync)
        {
            if (w.PendingBoardCue)
            {
                w.PendingBoardCue = false;
                emitBoardCue = true;
            }

            if (w.PendingBoardSeat is { } pending)
            {
                if (Se2DefinitionHelper.IsServerSimulationSeat(serverSession, pending) &&
                    pending.HasPilot &&
                    ReferenceEquals(pending.Pilot, w.Entity))
                {
                    w.BoardedSeat = pending;
                    w.PendingBoardSeat = null;
                    emitBoardCue = true;
                }
                else if (!Se2DefinitionHelper.IsServerSimulationSeat(serverSession, pending) ||
                         (pending.HasPilot && !ReferenceEquals(pending.Pilot, w.Entity)) ||
                         (now - w.BoardingRequestedUtc).TotalSeconds > 2.5)
                {
                    w.PendingBoardSeat = null;
                    w.BoardedGridEntity = null;
                    resumeBehaviorTree = true;
                }
            }

            if (w.BoardedSeat is { } boarded)
            {
                if (!Se2DefinitionHelper.IsServerSimulationSeat(serverSession, boarded) ||
                    !boarded.HasPilot ||
                    !ReferenceEquals(boarded.Pilot, w.Entity))
                {
                    w.BoardedSeat = null;
                    w.BoardedGridEntity = null;
                    resumeBehaviorTree = true;
                }
                else if (pilotedGridEntity is null ||
                         (w.BoardedGridEntity is not null && !ReferenceEquals(w.BoardedGridEntity, pilotedGridEntity)))
                {
                    seatToUnboard = boarded;
                    w.BoardedSeat = null;
                    w.PendingBoardSeat = null;
                    w.BoardedGridEntity = null;
                    w.IsUnboardingPending = true;
                }
            }
            else if (pilotedGridEntity is null && w.PendingBoardSeat is { } stalePending)
            {
                seatToUnboard = stalePending;
                w.PendingBoardSeat = null;
                w.BoardedGridEntity = null;
                w.IsUnboardingPending = true;
            }
        }

        if (resumeBehaviorTree &&
            seatToUnboard is null &&
            Se2DefinitionHelper.IsEntityInServerScene(serverSession, w.Entity) &&
            Se2DefinitionHelper.FindComponentOnEntity<BehaviorTreeComponent>(w.Entity) is { IsPaused: true } btComp)
        {
            Se2DefinitionHelper.SetBehaviorTreePaused(btComp, false);
        }

        if (emitBoardCue)
        {
            var pan = Se2WorldContextScanner.TryReadWorldTransform(w.Entity, out var wWt)
                ? ComputeStereoPan(player, wWt.Position)
                : 0.0;
            RaiseSwatCue(TacticalVocalCatalog.CueKeys.WingmanVehicleBoard, w.IsFemale, pan);
        }

        if (seatToUnboard is not null)
        {
            var capturedWingman = w;
            Se2DefinitionHelper.TryUnboardSeatOnServerThread(
                serverSession,
                seatToUnboard,
                capturedWingman.Entity,
                () =>
                {
                    lock (capturedWingman.SeatSync)
                    {
                        capturedWingman.IsUnboardingPending = false;
                    }
                });
        }
    }

    private static List<SeatComponent> OrderCandidateSeatsForWingmen(List<SeatComponent> seats)
    {
        if (seats.Count <= 1) return seats;

        // Prefer dedicated passenger seats (Seat150, which has no BlockToolbarServerComponent) first,
        // then open secondary pilot cockpits/control seats (e.g., 2nd rover cockpit).
        var ordered = new List<SeatComponent>(seats.Count);
        for (var i = 0; i < seats.Count; i++)
        {
            var s = seats[i];
            if (s.Entity is not null && Se2DefinitionHelper.FindComponentOnEntity<BlockToolbarServerComponent>(s.Entity) is null)
            {
                ordered.Add(s);
            }
        }

        for (var i = 0; i < seats.Count; i++)
        {
            var s = seats[i];
            if (s.Entity is not null && Se2DefinitionHelper.FindComponentOnEntity<BlockToolbarServerComponent>(s.Entity) is not null)
            {
                ordered.Add(s);
            }
        }

        return ordered;
    }

    private static WorldTransform ComputeWingmanFormationSlot(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Vector3D anchorPos,
        int slotIndex)
    {
        var sideSign = (slotIndex % 2 == 0) ? 1.0 : -1.0;
        var escortingVehicle = player.PilotedGrid is not null;
        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, anchorPos, player);
        var isIndoorsOrCave = !escortingVehicle &&
                              Se2DefinitionHelper.HasOverheadCover(serverSession, anchorPos, localUp, maxCeilingMeters: 16.0);

        var lateralMeters = escortingVehicle
            ? sideSign * (6.5 + ((slotIndex / 2) * 2.2))
            : isIndoorsOrCave
                ? sideSign * (1.6 + ((slotIndex / 2) * 0.9))
                : sideSign * (3.2 + ((slotIndex / 2) * 1.8));
        var foreAftMeters = escortingVehicle
            ? -5.5 - ((slotIndex / 2) * 2.0)
            : isIndoorsOrCave
                ? -1.4 - ((slotIndex / 2) * 1.0)
                : -1.6 - ((slotIndex / 2) * 1.5);
        var (fwd, right) = Se2DefinitionHelper.BuildTangentFrame(localUp, player.CameraForward);
        var candidatePos = anchorPos + (fwd * foreAftMeters) + (right * lateralMeters);

        // Indoors / caves: keep the formation slot inside the room/tunnel instead of placing it behind a wall.
        if (isIndoorsOrCave)
        {
            var rayOrigin = anchorPos + (localUp * 1.2);
            if (Se2DefinitionHelper.TryRaycastPhysics(serverSession, rayOrigin, candidatePos + (localUp * 1.2), out var wallHit, out _))
            {
                var hitDist = Se2DefinitionHelper.DistanceBetween(rayOrigin, wallHit);
                var dir = wallHit - rayOrigin;
                if (hitDist >= 1.5 && dir.Normalize() > 1e-4)
                {
                    candidatePos = rayOrigin + (dir * Math.Max(0.9, hitDist - 0.7)) - (localUp * 1.2);
                }
                else
                {
                    // Side wall is right next to player: tuck directly behind or slightly ahead in the open corridor.
                    var altBack = anchorPos - (fwd * 1.7);
                    var altFront = anchorPos + (fwd * 1.8);
                    candidatePos = !Se2DefinitionHelper.TryRaycastPhysics(serverSession, rayOrigin, altBack + (localUp * 1.2), out _, out _)
                        ? altBack
                        : (!Se2DefinitionHelper.TryRaycastPhysics(serverSession, rayOrigin, altFront + (localUp * 1.2), out _, out _)
                            ? altFront
                            : anchorPos);
                }
            }
        }

        // Indoors / caves: snap to the actual local floor/grid deck via short downward physics ray.
        // Outdoors: preserve exact existing terrain snapping so open-world behavior stays unchanged.
        var finalPos = candidatePos;
        if (isIndoorsOrCave &&
            Se2DefinitionHelper.TryRaycastPhysics(
                serverSession,
                candidatePos + (localUp * 2.0),
                candidatePos - (localUp * 4.5),
                out var indoorFloor,
                out _))
        {
            finalPos = indoorFloor + (localUp * 0.25);
        }
        else if (!isIndoorsOrCave &&
            Se2DefinitionHelper.TrySnapToPlanetSurface(
                serverSession,
                candidatePos,
                anchorPos,
                localUp,
                maxVerticalDeltaMeters: escortingVehicle ? 8.0 : 4.5,
                out var groundSurface))
        {
            finalPos = groundSurface + (localUp * 0.35);
        }

        return Se2DefinitionHelper.CreateOrientedTransform(finalPos, finalPos + fwd * 5.0, localUp);
    }

    private void RepositionWingmanIndoors(
        ActiveWingman w,
        WorldTransform targetSlot,
        Vector3D localUp,
        Session? clientSession,
        DateTime now)
    {
        w.NextJetpackAllowedUtc = now.AddSeconds(3.5);
        w.StalledTicks = 0;

        var aiMove = Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(w.Entity);
        aiMove?.Stop();

        var wtComp = Se2DefinitionHelper.FindComponentOnEntity<WorldTransformComponent>(w.Entity);
        if (wtComp is not null)
        {
            wtComp.WorldTransform = targetSlot;
            w.LastSamplePos = targetSlot.Position;
        }

        _smokeAndWeather.SpawnFlashBurst(clientSession, targetSlot.Position + (localUp * 0.6), Quaternion.Identity);
        Se2DefinitionHelper.TryMoveNpcTo(aiMove, targetSlot.Position, true, true, MoveSpeed.Walk, 0f, 1.5f);
    }

    private void CancelJetpackArcFor(Entity wingmanEntity)
    {
        for (var i = _activeJetpackArcs.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_activeJetpackArcs[i].Wingman.Entity, wingmanEntity))
            {
                _activeJetpackArcs.RemoveAt(i);
            }
        }
    }

    private bool IsWingmanMidJetpackArc(Entity wingmanEntity)
    {
        for (var i = 0; i < _activeJetpackArcs.Count; i++)
        {
            if (ReferenceEquals(_activeJetpackArcs[i].Wingman.Entity, wingmanEntity))
            {
                return true;
            }
        }

        return false;
    }

    private void LaunchWingmanJetpackArc(
        ActiveWingman w,
        int slotIndex,
        Vector3D startPos,
        Vector3D initialTargetPos,
        Vector3D localUp,
        double durationSeconds,
        double arcApexMeters,
        Session? clientSession,
        DateTime now,
        double postArcCooldownSeconds = 6.0)
    {
        w.NextJetpackAllowedUtc = now.AddSeconds(durationSeconds + postArcCooldownSeconds);
        w.StalledTicks = 0;

        Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(w.Entity)?.Stop();
        _smokeAndWeather.SpawnFlashBurst(clientSession, startPos + (localUp * 0.6), Quaternion.Identity);

        _activeJetpackArcs.Add(new WingmanJetpackArc(
            w,
            slotIndex,
            startPos,
            initialTargetPos,
            localUp,
            now,
            durationSeconds,
            arcApexMeters));
        EnsureJetpackLoopScheduled();
    }

    private void EnsureJetpackLoopScheduled()
    {
        if (_jetpackLoopScheduled || _activeJetpackArcs.Count == 0) return;
        _jetpackLoopScheduled = true;
        if (!_tryEnqueueDelayed(TickJetpackArcsOnGameThread, JetpackTickInterval))
        {
            _jetpackLoopScheduled = false;
        }
    }

    private void TickJetpackArcsOnGameThread()
    {
        _jetpackLoopScheduled = false;
        if (_activeJetpackArcs.Count == 0) return;

        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var clientSession = _lastClientSession is { IsUnloading: false } ? _lastClientSession : Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
        var serverSession = _lastServerSession is { IsUnloading: false } ? _lastServerSession : Se2WorldContextScanner.TryGetActiveServerSession(coreScene);
        var livePlayer = serverSession is not null
            ? Se2WorldContextScanner.ResolvePlayerContext(coreScene, clientSession, serverSession)
            : default;

        var now = DateTime.UtcNow;
        for (var i = _activeJetpackArcs.Count - 1; i >= 0; i--)
        {
            var arc = _activeJetpackArcs[i];
            if (!Se2DefinitionHelper.IsEntityActive(arc.Wingman.Entity) ||
                arc.Wingman.IsSeatedOrTransitioning ||
                Se2DefinitionHelper.IsNpcRagdolledOrMalfunctioning(arc.Wingman.Entity))
            {
                _activeJetpackArcs.RemoveAt(i);
                continue;
            }

            // Track moving/jetpacking player dynamically during flight so the Wingman lands right beside them!
            if (serverSession is not null &&
                livePlayer?.PlayerPosition is { } livePlayerPos &&
                _settings.Order is WingmanOrderMode.FollowAndAssist or WingmanOrderMode.FieldMedic)
            {
                arc.TargetPos = ComputeWingmanFormationSlot(serverSession, livePlayer, livePlayerPos, arc.SlotIndex).Position;
            }

            var t = Math.Clamp((now - arc.StartUtc).TotalSeconds / arc.DurationSeconds, 0.0, 1.0);
            var smoothT = t * t * (3.0 - (2.0 * t));
            var pos = Vector3D.Lerp(arc.StartPos, arc.TargetPos, smoothT)
                      + (arc.LocalUp * (Math.Sin(t * Math.PI) * arc.ArcApexMeters));

            var wtComp = Se2DefinitionHelper.FindComponentOnEntity<WorldTransformComponent>(arc.Wingman.Entity);
            if (wtComp is not null)
            {
                var facePos = livePlayer?.PlayerPosition is { } pPos && livePlayer.CameraForward is { } camFwd
                    ? arc.TargetPos + (camFwd * 5.0)
                    : arc.TargetPos;
                wtComp.WorldTransform = Se2DefinitionHelper.CreateOrientedTransform(pos, facePos, arc.LocalUp);
            }

            if (t >= 1.0)
            {
                arc.Wingman.LastSamplePos = arc.TargetPos;
                var aiMove = Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(arc.Wingman.Entity);
                Se2DefinitionHelper.TryMoveNpcTo(aiMove, arc.TargetPos, true, true, MoveSpeed.Walk, 0f, 1.8f);
                _activeJetpackArcs.RemoveAt(i);
            }
        }

        if (_activeJetpackArcs.Count > 0)
        {
            EnsureJetpackLoopScheduled();
        }
    }

    private void PruneDeadWingmen(Random? rng)
    {
        var anyDied = false;
        for (var i = _wingmen.Count - 1; i >= 0; i--)
        {
            var w = _wingmen[i];
            if (!Se2DefinitionHelper.IsEntityActive(w.Entity))
            {
                Se2GpsHelper.TryRemoveMarker(w.Marker);
                _wingmen.RemoveAt(i);
                anyDied = true;
                continue;
            }

            var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(w.Entity);
            if (life is not null && !life.IsAlive)
            {
                Se2GpsHelper.TryRemoveMarker(w.Marker);
                _wingmen.RemoveAt(i);
                anyDied = true;
            }
        }

        // Only start respawn cooldown when an active Wingman actually dies (never on initial spawn!).
        if (anyDied && _settings.Enabled)
        {
            var cd = Math.Clamp(_settings.RespawnCooldownSeconds.Resolve(rng ?? Random.Shared), 5.0, 600.0);
            _respawnAllowedAtUtc = DateTime.UtcNow.AddSeconds(cd);
            BridgeDiagnosticsLogger.Info("Wingman", $"Wingman downed; auto-respawning in {cd:F0}s.");
        }
    }

    private void RaiseSwatCue(string cueKey, bool isFemale, double stereoPan)
    {
        var persona = isFemale ? TacticalVoicePersona.ValkyrieFemaleSwat : TacticalVoicePersona.ReaperMaleSwat;
        WingmanTacticalCueRaised?.Invoke(cueKey, persona, Math.Clamp(stereoPan, -0.55, 0.55));
        WingmanCueRaised?.Invoke(cueKey);
    }

    private static double ComputeStereoPan(Se2WorldContextScanner.PlayerContextInfo player, Vector3D allyPos)
    {
        if (!player.PlayerPosition.HasValue || !player.CameraForward.HasValue) return 0.0;
        var toAlly = allyPos - player.PlayerPosition.Value;
        var len = toAlly.Length();
        if (len < 1.0) return 0.0;
        var dir = toAlly / len;
        var up = Se2DefinitionHelper.ResolveLocalUp(player);
        var (_, right) = Se2DefinitionHelper.BuildTangentFrame(up, player.CameraForward);
        return Math.Clamp(Vector3D.Dot(dir, right) * 0.55, -0.55, 0.55);
    }

    private sealed class ActiveWingman(Entity entity, string callsign, bool isFemale, Se2GpsHelper.MarkerHandle? marker, SeatComponent? boardedSeat)
    {
        public object SeatSync { get; } = new();
        public Entity Entity { get; } = entity;
        public string Callsign { get; } = callsign;
        public bool IsFemale { get; } = isFemale;
        public Se2GpsHelper.MarkerHandle? Marker { get; } = marker;
        public SeatComponent? BoardedSeat { get; set; } = boardedSeat;
        public SeatComponent? PendingBoardSeat { get; set; }
        public Entity? BoardedGridEntity { get; set; }
        public DateTime BoardingRequestedUtc { get; set; }
        public bool IsUnboardingPending { get; set; }
        public bool PendingBoardCue { get; set; }
        public Vector3D? AnchorPos { get; set; }
        public Vector3D? LastSamplePos { get; set; }
        public int StalledTicks { get; set; }
        public DateTime NextJetpackAllowedUtc { get; set; } = DateTime.MinValue;
        public (float Walk, float Run, float Acc, float Dec)? OriginalSpeeds { get; set; }
        public float LastKnownHealth { get; set; } = -1f;
        public DateTime NextTakingFireCueUtc { get; set; } = DateTime.MinValue;

        public bool HasConfirmedSeat
        {
            get
            {
                lock (SeatSync)
                {
                    return BoardedSeat is { HasPilot: true } s && ReferenceEquals(s.Pilot, Entity);
                }
            }
        }

        public bool IsSeatedOrTransitioning
        {
            get
            {
                lock (SeatSync)
                {
                    return BoardedSeat is not null || PendingBoardSeat is not null || IsUnboardingPending;
                }
            }
        }
    }

    private sealed class WingmanJetpackArc(
        ActiveWingman wingman,
        int slotIndex,
        Vector3D startPos,
        Vector3D targetPos,
        Vector3D localUp,
        DateTime startUtc,
        double durationSeconds,
        double arcApexMeters)
    {
        public ActiveWingman Wingman { get; } = wingman;
        public int SlotIndex { get; } = slotIndex;
        public Vector3D StartPos { get; } = startPos;
        public Vector3D TargetPos { get; set; } = targetPos;
        public Vector3D LocalUp { get; } = localUp;
        public DateTime StartUtc { get; } = startUtc;
        public double DurationSeconds { get; } = durationSeconds;
        public double ArcApexMeters { get; } = arcApexMeters;
    }
}
