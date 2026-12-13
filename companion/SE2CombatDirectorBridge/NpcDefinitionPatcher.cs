namespace SE2CombatDirectorBridge;

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.AI.BehaviorTree.Nodes;
using Keen.Game2.Simulation.GameSystems.AI.Definitions;
using Keen.Game2.Simulation.GameSystems.AI.NPC;
using Keen.Game2.Simulation.GameSystems.AI.NPC.Dialog;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Characters.BackpackMalfunction;
using Keen.Game2.Simulation.WorldObjects.Characters.Stats;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.AI;
using Keen.VRage.AI.BehaviorTree.Components;
using Keen.VRage.AI.BehaviorTree.Definitions;
using Keen.VRage.AI.BehaviorTree.Definitions.NodeObjectBuilders;
using Keen.VRage.AI.Perception;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Collections;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Character;
using Keen.VRage.Physics.Components;
using Keen.VRage.Physics.Data;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Calculations;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Patches NPC spawn tables (Boatmen injection), shared and per-NPC perception profiles,
/// weapon-spread-aware engagement targeting (<c>P0-12</c>), combat behavior trees, AI wake/sleep triggers,
/// AI movement speed compensation, Ghost Sniper role assignment, and grid-scaled patrol/encounter spawns
/// bounded by <see cref="SafetyGuardSettings"/>.
/// </summary>
internal sealed class NpcDefinitionPatcher
{
    private const int MaxActiveGhostSnipers = 3;
    private static readonly TimeSpan GhostSniperShotCooldown = TimeSpan.FromSeconds(1.85);
    private static readonly Vector2 HumanSilhouette = new(0.6f, 1.8f);
    private static readonly FieldInfo? GunToolDefinitionField =
        typeof(GunToolComponent).GetField("_definition", BindingFlags.NonPublic | BindingFlags.Instance);

    private static readonly FieldInfo? CosPrimaryFovField =
        typeof(PerceptionProfileDefinition).GetField("_cosPrimaryFOVHalf", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? CosSecondaryFovField =
        typeof(PerceptionProfileDefinition).GetField("_cosSecondaryFOVHalf", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? ControlByIdentityField =
        typeof(AISleepSessionComponent).GetField("_controlByIdentity", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly MethodInfo? UpdatePlayerTriggerMethod =
        typeof(AISleepSessionComponent).GetMethod("UpdatePlayerTrigger", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly MethodInfo? SetupBehaviorTreeMethod =
        typeof(BehaviorTreeSessionComponent).GetMethod("SetupTree", BindingFlags.NonPublic | BindingFlags.Instance);

    private readonly VanillaDefinitionSnapshotStore _snapshots;
    private readonly VirtualEffectiveHpController _virtualHp;

    private readonly HashSet<Entity> _configuredNpcs = new();
    private readonly HashSet<Entity> _rifleSpreadConfiguredNpcs = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Entity> _customBossNpcs = new();
    private readonly HashSet<Entity> _activeGhostSnipers = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Entity, (float MinSpread, float MaxSpread, TimeSpan Cooldown)> _modifiedNpcWeaponData = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Entity, HashSet<string>> _weaponSuppressionReasons = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Entity, TimeSpan> _savedWeaponSuppressionCooldown = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Entity, float> _npcAccuracyMultipliers = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Entity> _malfunctionShieldedNpcs = new();
    private readonly HashSet<Entity> _announcedMalfunctionNpcs = new();
    private readonly Dictionary<Entity, ZeroGravityManeuverState> _zeroGravityManeuvers = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<NPCComponent, NPCDefinition> _originalNpcDefinitions = new();
    private readonly Dictionary<Entity, PerceptionProfileDefinition> _originalEntityPerception = new();
    private readonly Dictionary<Entity, (PerceptionProfileDefinition Profile, float BaseVisionMeters)> _baselineEntityPerception = new();
    private readonly Dictionary<Entity, Dictionary<string, (float? MaxVision, float? MaxHearing)>> _temporaryPerceptionOverrides = new();
    private readonly Dictionary<AIMovementComponent, (float Walk, float Run, float Acc, float Dec)> _originalAiMovement = new();
    private readonly Dictionary<Entity, DateTime> _deadNpcFirstSeenUtc = new();
    private readonly List<TrackedPluginSpawn> _pluginSpawnedNpcs = new();
    private readonly List<PendingSpawnItem> _spawnQueue = new();
    private readonly List<(Entity Npc, Vector3D ThreatPos, double DurationSeconds, DateTime ExpiresAtUtc)> _pendingInitialThreats = new();

    private CombatDirectorProfile _profile = new();
    private float _sharedPlayerMoveScale = 1f;
    private float _currentRifleMinDev = 0.03094f;
    private float _currentRifleMaxRange = 60f;
    private float _configuredSharedVision = 60f;
    private float _configuredJetpackSharedVision = 200f;
    private double _weatherSightScale = 1.0;
    private DateTime _lastEncounterReplenishUtc = DateTime.MinValue;
    private DateTime _lastTacticalDirectiveUtc = DateTime.MinValue;
    private DateTime _lastJetpackCueUtc = DateTime.MinValue;
    private DateTime _nextGridTelemetryScanUtc = DateTime.MinValue;
    private DateTime _nextDeadNpcSweepUtc = DateTime.MinValue;
    private Entity? _activeSaboteurNpc;
    private bool _hasReplenishedOnceForProfile;
    private int _prevJetpackHostileCount;

    public event Action? PluginNpcsCleared;

    public event Action<string>? TacticalCueRaised;

    public event Action<WorldTransform, int>? SpatialJetpackSfxRequested;

    public NpcDefinitionPatcher(
        VanillaDefinitionSnapshotStore snapshots,
        VirtualEffectiveHpController virtualHp,
        Func<Action, TimeSpan, bool>? tryEnqueueDelayed = null)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _virtualHp = virtualHp ?? throw new ArgumentNullException(nameof(virtualHp));
        _ = tryEnqueueDelayed;
    }

    public int TrackedPluginNpcCount
    {
        get
        {
            PruneDeadPluginSpawns();
            return _pluginSpawnedNpcs.Count;
        }
    }

    public int ActiveAndQueuedPluginNpcCount
    {
        get
        {
            PruneDeadPluginSpawns();
            return _pluginSpawnedNpcs.Count + _spawnQueue.Count;
        }
    }

    public float SharedPlayerMoveScale => _sharedPlayerMoveScale;

    public float CurrentRifleMinDev => _currentRifleMinDev;

    public float CurrentRifleMaxRange => _currentRifleMaxRange;

    public int BoatmenAliveCount { get; private set; }

    public int JetpackHostilesAliveCount { get; private set; }

    public int HostilesAliveCount { get; private set; }

    public int DetectedPlayerAntennasCount { get; private set; }

    public string? ResolvedBaseName { get; private set; }

    public int? NearestGridBlockCount { get; private set; }

    public double NearestGridMultiplier { get; private set; } = 1.0;

    public Se2WorldContextScanner.WorldGridInfo? ResolvedBaseGrid { get; private set; }

    public Vector3D? ResolvedBaseCenterPosition => ResolvedBaseGrid is { } g
        ? Se2DefinitionHelper.GetGridWorldCenter(g)
        : null;

    public void Apply(
        CombatDirectorProfile profile,
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        float sharedPlayerMoveScale,
        Random rng,
        List<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _profile = profile;
        _sharedPlayerMoveScale = Math.Max(0.25f, sharedPlayerMoveScale);
        _hasReplenishedOnceForProfile = false;
        _spawnQueue.Clear();

        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null)
        {
            warnings.Add("DefinitionManager unavailable while applying NPC patches.");
            return;
        }

        // Read updated rifle ballistics/spread applied earlier by PlayerDefinitionPatcher (P0-12 ordering invariant).
        var rifleGun = Se2DefinitionHelper.TryGetDef<GunToolDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleGunTool);
        var rifleProj = Se2DefinitionHelper.TryGetDef<ProjectileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ProjectileRifle);
        _currentRifleMinDev = rifleGun?.MinAngleDeviation ?? 0.03094f;
        _currentRifleMaxRange = rifleProj?.Range ?? 60f;

        ApplyBoatmanSpawnTables(dm, profile.Npc, profile.PresetId, warnings);
        ApplySharedPerceptionAndSleep(dm, profile.Npc, serverSession, rng, warnings);
        ApplySharedTargeting(dm, profile.Npc, rng, warnings);
        ApplyBehaviorTreesAndMovement(dm, profile.Npc, serverSession, rng, warnings);
        ApplyJetpackSystems(dm, profile.Npc, rng);

        _snapshots.RegisterPostRestoreAction("NpcDefinitionPatcher.RestoreRuntime", () => RestoreLiveEntitiesAndCaches(null));

        // Force live NPCs to re-evaluate random/role/virtual-HP overrides under the new profile.
        _configuredNpcs.Clear();
        _rifleSpreadConfiguredNpcs.Clear();
        _npcAccuracyMultipliers.Clear();
        _baselineEntityPerception.Clear();
        _nextGridTelemetryScanUtc = DateTime.MinValue;
        ProcessRuntimeTick(serverSession, player, rng);
    }

    public void SetBackpackMalfunctionShield(Entity entity, bool shielded)
    {
        if (!Se2DefinitionHelper.IsEntityActive(entity)) return;
        if (shielded)
        {
            _malfunctionShieldedNpcs.Add(entity);
        }
        else
        {
            _malfunctionShieldedNpcs.Remove(entity);
        }
    }

    public PrefabDefinition? PickNativeJetpackPrefab(DefinitionManager dm, Random rng, bool preferBoatman)
    {
        var tableGuid = preferBoatman
            ? Se2DefinitionHelper.VanillaGuids.BoatmanJetpackColourVariants
            : Se2DefinitionHelper.VanillaGuids.RenegadeJetpackColourVariants;
        if (Se2DefinitionHelper.TryGetDef<NPCSpawnTableDefinition>(dm, tableGuid) is { } tbl &&
            tbl.Pick(rng) is { } picked)
        {
            return picked;
        }

        var preferFemale = rng.NextDouble() < 0.50;
        var primaryGuid = preferBoatman
            ? (preferFemale ? Se2DefinitionHelper.VanillaGuids.BoatmanFemaleJetpackPrefab : Se2DefinitionHelper.VanillaGuids.BoatmanMaleJetpackPrefab)
            : (preferFemale ? Se2DefinitionHelper.VanillaGuids.RenegadeFemaleJetpackPrefab : Se2DefinitionHelper.VanillaGuids.RenegadeMaleJetpackPrefab);
        var fallbackGuid = preferBoatman
            ? Se2DefinitionHelper.VanillaGuids.BoatmanMaleJetpackPrefab
            : Se2DefinitionHelper.VanillaGuids.RenegadeMaleJetpackPrefab;

        return Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, primaryGuid)
            ?? Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, fallbackGuid);
    }

    public PrefabDefinition? PickNativeBoatmanGroundPrefab(DefinitionManager dm, Random rng)
    {
        if (Se2DefinitionHelper.TryGetDef<NPCSpawnTableDefinition>(dm, Se2DefinitionHelper.VanillaGuids.BoatmanColourVariants) is { } tbl &&
            tbl.Pick(rng) is { } picked)
        {
            return picked;
        }

        return Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.BoatmanMalePrefab);
    }

    public BehaviorTreeDefinition? ResolveDefaultTreeForPrefab(
        DefinitionManager dm,
        PrefabDefinition? npcPrefab,
        BehaviorTreeDefinition? explicitTree)
    {
        if (explicitTree is not null)
        {
            return explicitTree;
        }

        if (IsJetpackPrefab(dm, npcPrefab))
        {
            return Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.JetpackPatrolAndRestBt)
                ?? Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PatrolAndRestBt);
        }

        return Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PatrolAndRestBt);
    }

    private static bool IsJetpackPrefab(DefinitionManager dm, PrefabDefinition? npcPrefab)
    {
        if (npcPrefab is null) return false;
        var g = npcPrefab.Guid;
        if (g == Se2DefinitionHelper.VanillaGuids.RenegadeMaleJetpackPrefab ||
            g == Se2DefinitionHelper.VanillaGuids.RenegadeFemaleJetpackPrefab ||
            g == Se2DefinitionHelper.VanillaGuids.BoatmanMaleJetpackPrefab ||
            g == Se2DefinitionHelper.VanillaGuids.BoatmanFemaleJetpackPrefab)
        {
            return true;
        }

        var debug = npcPrefab.DebugName ?? string.Empty;
        if (debug.Contains("Jetpack", StringComparison.OrdinalIgnoreCase) &&
            !debug.Contains("NoJetpack", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var tableGuid in new[]
        {
            Se2DefinitionHelper.VanillaGuids.RenegadeJetpackColourVariants,
            Se2DefinitionHelper.VanillaGuids.BoatmanJetpackColourVariants,
            Se2DefinitionHelper.VanillaGuids.BoatmanRenegadeJetpackColourVariants
        })
        {
            if (Se2DefinitionHelper.TryGetDef<NPCSpawnTableDefinition>(dm, tableGuid) is not { } tbl) continue;
            foreach (var c in tbl.Candidates)
            {
                if (ReferenceEquals(c.Prefab, npcPrefab)) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Periodic game-thread maintenance tick: configures newly spawned NPCs, drains frame-budgeted spawns,
    /// refreshes live hostile/Boatman counts and grid multiplier telemetry, and enforces distance auto-despawn.
    /// </summary>
    public void ProcessRuntimeTick(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        UpdateGridScalingTelemetry(serverSession, player);

        if (serverSession is null || serverSession.IsUnloading)
        {
            return;
        }

        PruneDeadPluginSpawns();
        EnforceAutoDespawnDistance(serverSession, player);
        ScanAndConfigureHostileNpcs(serverSession, rng);
        ScheduleExtraEncountersIfNeeded(serverSession, player, rng);
        DrainSpawnQueue(serverSession, player, rng);
        RefreshPendingInitialThreats(serverSession);
        ProcessTacticalTargetPriorities(serverSession, player);
        MaintainGhostSnipersWeaponAndStandoff(serverSession, player);
        MaintainZeroGravityJetpackCombatMobility(serverSession, player, rng);
        MaintainBackpackMalfunctionShields();
    }

    private void MaintainBackpackMalfunctionShields()
    {
        if (_malfunctionShieldedNpcs.Count == 0 || !_profile.Modes.Boss.DisableBackpackInstantMalfunction)
        {
            return;
        }

        _malfunctionShieldedNpcs.RemoveWhere(e => !Se2DefinitionHelper.IsEntityActive(e));
        var dm = Singleton<DefinitionManager>.Instance;
        var renJetStat = Se2DefinitionHelper.TryGetDef<StatDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RenegadeJetpackHealthStat);
        var boatJetStat = Se2DefinitionHelper.TryGetDef<StatDefinition>(dm, Se2DefinitionHelper.VanillaGuids.BoatmanJetpackHealthStat);

        List<Entity>? invalidShieldTargets = null;
        foreach (var entity in _malfunctionShieldedNpcs)
        {
            if (!Se2DefinitionHelper.TryReadBackpackMalfunctionState(entity, out var malf, out var damage, out var phase) ||
                malf is null)
            {
                invalidShieldTargets ??= new List<Entity>();
                invalidShieldTargets.Add(entity);
                continue;
            }

            try
            {
                if (damage > 0.01f)
                {
                    BridgeReflectionHelpers.SetMemberValue(malf, nameof(BackpackMalfunctionComponent.Damage), 0f);
                    BridgeReflectionHelpers.SetMemberValue(malf, "_damage", 0f);
                }

                if (phase != BackpackMalfunctionPhase.None)
                {
                    BridgeReflectionHelpers.SetMemberValue(malf, nameof(BackpackMalfunctionComponent.Phase), BackpackMalfunctionPhase.None);
                }

                if (dm is not null && Se2DefinitionHelper.FindComponentOnEntity<StatCollectionComponent>(entity) is { } stats)
                {
                    if (renJetStat is not null && stats.TryGetStat(renJetStat) is { } rs && rs.Value < renJetStat.MaxValue)
                    {
                        stats.TrySetValue(renJetStat, renJetStat.MaxValue, ignoreCreative: true);
                    }

                    if (boatJetStat is not null && stats.TryGetStat(boatJetStat) is { } bs && bs.Value < boatJetStat.MaxValue)
                    {
                        stats.TrySetValue(boatJetStat, boatJetStat.MaxValue, ignoreCreative: true);
                    }
                }
            }
            catch
            {
                invalidShieldTargets ??= new List<Entity>();
                invalidShieldTargets.Add(entity);
            }
        }

        if (invalidShieldTargets is not null)
        {
            foreach (var invalid in invalidShieldTargets)
            {
                _malfunctionShieldedNpcs.Remove(invalid);
            }
        }
    }

    public void TriggerImmediateDrain(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading) return;
        PruneDeadPluginSpawns();
        DrainSpawnQueue(serverSession, player, rng);
        RefreshPendingInitialThreats(serverSession);
    }

    public int EnqueueDirectedSpawns(
        IReadOnlyList<DirectedSpawnRequest> requests,
        Session? serverSession,
        bool evictAmbientIfFull = true)
    {
        if (requests.Count == 0) return 0;

        PruneDeadPluginSpawns();
        var cap = Math.Clamp(_profile.Safety.MaxActivePluginNpcs, BridgeProtocolConstants.MinActiveNpcCap, BridgeProtocolConstants.MaxActiveNpcCap);
        var currentTotal = _pluginSpawnedNpcs.Count + _spawnQueue.Count;
        var needed = requests.Count;

        if (evictAmbientIfFull && currentTotal + needed > cap)
        {
            var deficitToClear = (currentTotal + needed) - cap;
            deficitToClear -= EvictQueuedByCategory(PluginSpawnCategory.ExtraEncounter, deficitToClear);
            if (deficitToClear > 0)
            {
                deficitToClear -= EvictLiveAmbientNpcs(serverSession, deficitToClear, allowEvictWaves: false);
            }

            if (deficitToClear > 0 && requests.Any(r => r.Category is PluginSpawnCategory.Boss or PluginSpawnCategory.BossEscort))
            {
                EvictLiveAmbientNpcs(serverSession, deficitToClear, allowEvictWaves: true);
            }
        }

        var available = Math.Max(0, cap - (_pluginSpawnedNpcs.Count + _spawnQueue.Count));
        var enqueued = 0;
        for (var i = 0; i < requests.Count && enqueued < available; i++)
        {
            var r = requests[i];
            _spawnQueue.Add(new PendingSpawnItem(
                Category: r.Category,
                ExplicitTransform: r.Transform,
                ForwardOffset: 0,
                RightOffset: 0,
                HeightOffset: 0,
                NpcPrefab: r.NpcPrefab,
                WeaponPrefab: r.WeaponPrefab,
                BehaviorTree: r.BehaviorTree,
                DebugName: r.DebugName,
                InitialThreatPosition: r.InitialThreatPosition,
                InitialThreatDurationSeconds: r.InitialThreatDurationSeconds,
                IsCustomBossManaged: r.IsCustomBossManaged,
                OverrideGhostSniperRole: r.OverrideGhostSniperRole,
                OnSpawned: r.OnSpawned));
            enqueued++;
        }

        return enqueued;
    }

    public void SetWeatherSightScale(double scale, Session? serverSession)
    {
        var clamped = Math.Clamp(scale, 0.2, 1.0);
        if (Math.Abs(clamped - _weatherSightScale) < 0.005) return;
        _weatherSightScale = clamped;

        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is not null &&
            Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PerceptionProfile) is { } percDef)
        {
            var targetVision = Math.Max(4f, (float)(_configuredSharedVision * _weatherSightScale));
            _snapshots.SnapshotAndSet(percDef, nameof(PerceptionProfileDefinition.VisionMaxDistance), targetVision);
            ClearPerceptionCosines(percDef);
        }

        if (dm is not null &&
            Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.JetpackPerceptionProfile) is { } jetpackPercDef)
        {
            var jetTargetVision = Math.Max(8f, (float)(_configuredJetpackSharedVision * _weatherSightScale));
            _snapshots.SnapshotAndSet(jetpackPercDef, nameof(PerceptionProfileDefinition.VisionMaxDistance), jetTargetVision);
            ClearPerceptionCosines(jetpackPercDef);
        }

        var perceptionSession = serverSession is not null
            ? Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession)
            : null;
        if (perceptionSession is null) return;

        foreach (var (entity, baseline) in _baselineEntityPerception)
        {
            if (!Se2DefinitionHelper.IsEntityActive(entity)) continue;
            BridgeReflectionHelpers.SetMemberValue(
                baseline.Profile,
                nameof(PerceptionProfileDefinition.VisionMaxDistance),
                Math.Max(4f, (float)(baseline.BaseVisionMeters * _weatherSightScale)));
            ClearPerceptionCosines(baseline.Profile);
            RefreshEffectiveEntityPerception(entity, perceptionSession);
        }
    }

    public void SetTemporaryPerceptionOverride(
        Entity entity,
        string reasonKey,
        float? maxVisionMeters,
        float? maxHearingMeters,
        Session? serverSession)
    {
        if (!Se2DefinitionHelper.IsEntityActive(entity) || string.IsNullOrWhiteSpace(reasonKey)) return;

        var perceptionSession = serverSession is not null
            ? Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession)
            : null;
        if (perceptionSession is null) return;

        if (!_temporaryPerceptionOverrides.TryGetValue(entity, out var map))
        {
            map = new Dictionary<string, (float? MaxVision, float? MaxHearing)>(StringComparer.Ordinal);
            _temporaryPerceptionOverrides[entity] = map;
        }

        if (map.TryGetValue(reasonKey, out var existing) &&
            NullableFloatEquals(existing.MaxVision, maxVisionMeters) &&
            NullableFloatEquals(existing.MaxHearing, maxHearingMeters))
        {
            return;
        }

        map[reasonKey] = (maxVisionMeters, maxHearingMeters);
        RefreshEffectiveEntityPerception(entity, perceptionSession);
    }

    public void ClearTemporaryPerceptionOverride(Entity entity, string reasonKey, Session? serverSession)
    {
        if (!_temporaryPerceptionOverrides.TryGetValue(entity, out var map) || !map.Remove(reasonKey))
        {
            return;
        }

        if (map.Count == 0)
        {
            _temporaryPerceptionOverrides.Remove(entity);
        }

        var perceptionSession = serverSession is not null
            ? Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession)
            : null;
        if (perceptionSession is not null)
        {
            RefreshEffectiveEntityPerception(entity, perceptionSession);
        }
    }

    public void ClearAllTemporaryPerceptionOverrides(string reasonKey, Session? serverSession)
    {
        if (_temporaryPerceptionOverrides.Count == 0) return;
        var keys = new List<Entity>(_temporaryPerceptionOverrides.Keys);
        foreach (var entity in keys)
        {
            ClearTemporaryPerceptionOverride(entity, reasonKey, serverSession);
        }
    }

    public void SetWeaponFireSuppressed(
        Entity entity,
        string reasonKey,
        bool suppressed,
        Session? serverSession)
    {
        if (string.IsNullOrWhiteSpace(reasonKey)) return;

        if (!Se2DefinitionHelper.IsEntityActive(entity))
        {
            _weaponSuppressionReasons.Remove(entity);
            _savedWeaponSuppressionCooldown.Remove(entity);
            return;
        }

        if (suppressed)
        {
            if (!_weaponSuppressionReasons.TryGetValue(entity, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                _weaponSuppressionReasons[entity] = set;
            }

            set.Add(reasonKey);
            ApplyWeaponSuppressionState(entity, reasonKey, serverSession);
            return;
        }

        if (!_weaponSuppressionReasons.TryGetValue(entity, out var existing) || !existing.Remove(reasonKey))
        {
            return;
        }

        if (existing.Count > 0)
        {
            return;
        }

        _weaponSuppressionReasons.Remove(entity);
        RestoreUnsuppressedWeaponState(entity);
    }

    public void ClearAllWeaponFireSuppressions(string? reasonKey, Session? serverSession)
    {
        if (_weaponSuppressionReasons.Count == 0) return;
        var entities = new List<Entity>(_weaponSuppressionReasons.Keys);
        foreach (var entity in entities)
        {
            if (string.IsNullOrWhiteSpace(reasonKey))
            {
                _weaponSuppressionReasons.Remove(entity);
                RestoreUnsuppressedWeaponState(entity);
            }
            else
            {
                SetWeaponFireSuppressed(entity, reasonKey, suppressed: false, serverSession);
            }
        }
    }

    private void ApplyWeaponSuppressionState(Entity npcEntity, string latestReason, Session? serverSession)
    {
        try
        {
            // Only wipe perception targets when smoke genuinely blinds the shooter; generic suppression should not strip target lock.
            if (serverSession is not null &&
                string.Equals(latestReason, "smoke", StringComparison.Ordinal) &&
                Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession) is { } perception &&
                perception.GetPerceptionState(npcEntity) is { } percState)
            {
                percState.ClearTargets();
                percState.RestoreAlertness(AlertnessState.Cautious, 0.35f);
            }

            var tools = Se2DefinitionHelper.FindComponentOnEntity<ToolsComponent>(npcEntity);
            var currentTool = tools?.CurrentTool;
            if (!Se2DefinitionHelper.IsEntityActive(currentTool)) return;

            var weapon = Se2DefinitionHelper.FindComponentOnEntity<ProjectileWeaponBaseComponent>(currentTool!);
            if (weapon is null || !weapon.Data.TryGet<ProjectileWeaponBaseComponent.ProjectileWeaponData>(out var wData))
            {
                return;
            }

            // IMPORTANT: Never set HasUnlimitedAmmo = false on NPC weapons — NPC GunToolComponent.OnAddedToScene skips creating _metaData
            // when HasUnlimitedAmmo is true, so flipping HasUnlimitedAmmo = false causes OnBeforeRemovedFromScene to throw when dequipping
            // (e.g. to throw a grenade) or despawning. Instead, lock out firing cleanly via ProjectileWeaponShootData.CooldownTime.
            if (!_savedWeaponSuppressionCooldown.ContainsKey(npcEntity))
            {
                _savedWeaponSuppressionCooldown[npcEntity] = wData.CooldownTime < TimeSpan.FromSeconds(8.0)
                    ? wData.CooldownTime
                    : TimeSpan.FromSeconds(0.12);
            }

            if (wData.CooldownTime < TimeSpan.FromSeconds(10.0))
            {
                wData.CooldownTime = TimeSpan.FromSeconds(15.0);
                weapon.Data.Set(wData);
            }

            currentTool!.Data.Set(new ProjectileWeaponBaseComponent.ProjectileWeaponShootData
            {
                CooldownTime = TimeSpan.FromSeconds(15.0)
            });
        }
        catch
        {
        }
    }

    private void RestoreUnsuppressedWeaponState(Entity npcEntity)
    {
        if (!_savedWeaponSuppressionCooldown.TryGetValue(npcEntity, out var savedCooldown))
        {
            return;
        }

        _savedWeaponSuppressionCooldown.Remove(npcEntity);
        if (!Se2DefinitionHelper.IsEntityActive(npcEntity)) return;

        try
        {
            var tools = Se2DefinitionHelper.FindComponentOnEntity<ToolsComponent>(npcEntity);
            var currentTool = tools?.CurrentTool;
            if (!Se2DefinitionHelper.IsEntityActive(currentTool)) return;

            var weapon = Se2DefinitionHelper.FindComponentOnEntity<ProjectileWeaponBaseComponent>(currentTool!);
            if (weapon is not null && weapon.Data.TryGet<ProjectileWeaponBaseComponent.ProjectileWeaponData>(out var wData))
            {
                var isSniper = _activeGhostSnipers.Contains(npcEntity);
                wData.CooldownTime = isSniper ? GhostSniperShotCooldown : savedCooldown;
                weapon.Data.Set(wData);
            }

            if (currentTool!.Data.TryGet<ProjectileWeaponBaseComponent.ProjectileWeaponShootData>(out var shootData) &&
                shootData.CooldownTime > TimeSpan.FromSeconds(2.5))
            {
                shootData.CooldownTime = TimeSpan.FromSeconds(0.15);
                currentTool.Data.Set(shootData);
            }
        }
        catch
        {
        }
    }

    public void RegisterCustomBossEntity(Entity bossEntity, PerceptionProfileDefinition? customBaselinePerception, float baseVisionMeters)
    {
        _customBossNpcs.Add(bossEntity);
        _configuredNpcs.Add(bossEntity);
        if (customBaselinePerception is not null)
        {
            _baselineEntityPerception[bossEntity] = (customBaselinePerception, baseVisionMeters);
        }
    }

    public void TrackEntityPerceptionOrigin(Entity entity, PerceptionProfileDefinition originalProfile)
    {
        if (!_originalEntityPerception.ContainsKey(entity))
        {
            _originalEntityPerception[entity] = originalProfile;
        }
    }

    public void TrackNpcDefinitionOrigin(NPCComponent npcComp, NPCDefinition originalDef)
    {
        if (!_originalNpcDefinitions.ContainsKey(npcComp))
        {
            _originalNpcDefinitions[npcComp] = originalDef;
        }
    }

    public void TrackAiMovementOrigin(AIMovementComponent moveComp)
    {
        if (!_originalAiMovement.ContainsKey(moveComp))
        {
            _originalAiMovement[moveComp] = (
                moveComp.WalkSpeedMultiplier,
                moveComp.RunSpeedMultiplier,
                moveComp.Acceleration,
                moveComp.Deceleration);
        }
    }

    public void ResetProfileToVanilla()
    {
        _profile = BuiltInCombatPresets.VanillaStandard;
        _sharedPlayerMoveScale = 1f;
        _hasReplenishedOnceForProfile = false;
        _lastEncounterReplenishUtc = DateTime.MinValue;
        HostilesAliveCount = 0;
        BoatmenAliveCount = 0;
        JetpackHostilesAliveCount = 0;
        DetectedPlayerAntennasCount = 0;
        _activeSaboteurNpc = null;
        _malfunctionShieldedNpcs.Clear();
        ReleaseAllZeroGravityAirHolds();
    }

    public int DespawnPluginNpcs(Session? serverSession)
    {
        _spawnQueue.Clear();
        _lastEncounterReplenishUtc = DateTime.UtcNow;
        _hasReplenishedOnceForProfile = true;

        var server = serverSession ?? Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());
        if (_pluginSpawnedNpcs.Count == 0)
        {
            RefreshLivingHostileCounts(server, excludedEntities: null);
            return 0;
        }

        var spawner = server is not null
            ? Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(server)
            : null;

        var despawnedEntities = new HashSet<Entity>();
        var despawned = 0;
        foreach (var entry in _pluginSpawnedNpcs)
        {
            try
            {
                if (entry.Spawned.Character is { } ch)
                {
                    _virtualHp.UnregisterNpc(ch);
                    _configuredNpcs.Remove(ch);
                    if (spawner is not null && Se2DefinitionHelper.IsEntityActive(ch) && server is not null && server.IsEntityInScene(ch))
                    {
                        var spawnedRef = entry.Spawned;
                        spawner.DespawnNPC(in spawnedRef);
                        despawnedEntities.Add(ch);
                        despawned++;
                    }
                }
            }
            catch
            {
            }
        }

        _pluginSpawnedNpcs.Clear();
        _customBossNpcs.Clear();
        _activeGhostSnipers.Clear();
        _modifiedNpcWeaponData.Clear();
        _rifleSpreadConfiguredNpcs.Clear();
        _npcAccuracyMultipliers.Clear();
        _weaponSuppressionReasons.Clear();
        _savedWeaponSuppressionCooldown.Clear();
        _malfunctionShieldedNpcs.Clear();
        ReleaseAllZeroGravityAirHolds();
        _activeSaboteurNpc = null;
        _pendingInitialThreats.Clear();
        _temporaryPerceptionOverrides.Clear();
        _baselineEntityPerception.Clear();
        RefreshLivingHostileCounts(server, despawnedEntities);
        PluginNpcsCleared?.Invoke();
        return despawned;
    }

    /// <summary>
    /// Sweeps untracked <c>CD_*</c> NPC / Character entities that survived a world save &amp; reload
    /// (excluding allied <c>CD_Wingman_*</c> companions, which are managed by <see cref="WingmanCompanionController"/>).
    /// Safely unboards seated NPCs on the server thread before closing entities and refreshes live hostile counts.
    /// </summary>
    public int SweepOrphanedSavedPluginNpcs(Session? serverSession)
    {
        if (serverSession is null || serverSession.IsUnloading)
        {
            return 0;
        }

        var tracked = new HashSet<Entity>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < _pluginSpawnedNpcs.Count; i++)
        {
            if (_pluginSpawnedNpcs[i].Spawned.Character is { } ch)
            {
                tracked.Add(ch);
            }
        }

        var orphans = new List<Entity>();
        foreach (var entity in Se2WorldContextScanner.SafeEnumerateEntities(serverSession.Entities))
        {
            if (tracked.Contains(entity) || !Se2DefinitionHelper.IsEntityActive(entity))
            {
                continue;
            }

            var debugName = entity.DebugName;
            if (string.IsNullOrWhiteSpace(debugName) ||
                !debugName.StartsWith("CD_", StringComparison.OrdinalIgnoreCase) ||
                debugName.StartsWith("CD_Wingman_", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (Se2DefinitionHelper.FindComponentOnEntity<NPCComponent>(entity) is null &&
                Se2DefinitionHelper.FindComponentOnEntity<CharacterComponent>(entity) is null)
            {
                continue;
            }

            orphans.Add(entity);
        }

        if (orphans.Count == 0)
        {
            return 0;
        }

        var sweptEntities = new HashSet<Entity>(ReferenceEqualityComparer.Instance);
        var swept = 0;
        for (var i = 0; i < orphans.Count; i++)
        {
            var orphan = orphans[i];
            _virtualHp.UnregisterNpc(orphan);
            _configuredNpcs.Remove(orphan);

            if (Se2DefinitionHelper.FindComponentOnEntity<SeatableComponent>(orphan) is { CurrentSeat: SeatComponent seat } &&
                Se2DefinitionHelper.IsServerSimulationSeat(serverSession, seat))
            {
                var captured = orphan;
                if (Se2DefinitionHelper.TryUnboardSeatOnServerThread(
                        serverSession,
                        seat,
                        captured,
                        () => Se2DefinitionHelper.SafeCloseServerEntity(serverSession, captured)))
                {
                    sweptEntities.Add(orphan);
                    swept++;
                    continue;
                }
            }

            if (Se2DefinitionHelper.SafeCloseServerEntity(serverSession, orphan))
            {
                sweptEntities.Add(orphan);
                swept++;
            }
        }

        RefreshLivingHostileCounts(serverSession, sweptEntities);
        return swept;
    }

    private void RefreshLivingHostileCounts(Session? serverSession, HashSet<Entity>? excludedEntities)
    {
        if (serverSession is null || serverSession.IsUnloading)
        {
            HostilesAliveCount = 0;
            BoatmenAliveCount = 0;
            JetpackHostilesAliveCount = 0;
            return;
        }

        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        if (identities is null)
        {
            HostilesAliveCount = 0;
            BoatmenAliveCount = 0;
            JetpackHostilesAliveCount = 0;
            return;
        }

        var dm = Singleton<DefinitionManager>.Instance;
        var hostiles = 0;
        var boatmen = 0;
        var jetpacks = 0;

        foreach (var life in Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities))
        {
            var entity = life.Entity;
            if (entity is null || (excludedEntities is not null && excludedEntities.Contains(entity)))
            {
                continue;
            }

            hostiles++;
            if (Se2DefinitionHelper.IsBoatmanNpc(dm, entity))
            {
                boatmen++;
            }

            if (Se2DefinitionHelper.IsJetpackNpc(dm, entity))
            {
                jetpacks++;
            }
        }

        HostilesAliveCount = hostiles;
        BoatmenAliveCount = boatmen;
        JetpackHostilesAliveCount = jetpacks;
    }

    public void RestoreLiveEntitiesAndCaches(Session? explicitServerSession)
    {
        var server = explicitServerSession ?? Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());
        var dm = Singleton<DefinitionManager>.Instance;

        if (dm is not null)
        {
            if (Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PerceptionProfile) is { } percDef)
            {
                ClearPerceptionCosines(percDef);
            }

            if (Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.JetpackPerceptionProfile) is { } jetPercDef)
            {
                ClearPerceptionCosines(jetPercDef);
            }

            foreach (var tableGuid in new[]
            {
                Se2DefinitionHelper.VanillaGuids.RenegadeColourVariants,
                Se2DefinitionHelper.VanillaGuids.RenegadeMaleColourVariants,
                Se2DefinitionHelper.VanillaGuids.RenegadeFemaleColourVariants,
                Se2DefinitionHelper.VanillaGuids.BoatmanRenegadeColourVariants,
                Se2DefinitionHelper.VanillaGuids.RenegadeJetpackColourVariants,
                Se2DefinitionHelper.VanillaGuids.BoatmanRenegadeJetpackColourVariants
            })
            {
                if (Se2DefinitionHelper.TryGetDef<NPCSpawnTableDefinition>(dm, tableGuid) is { } tbl)
                {
                    RebuildSpawnTableSampler(tbl);
                }
            }
        }

        foreach (var (npcComp, origDef) in _originalNpcDefinitions)
        {
            try
            {
                if (Se2DefinitionHelper.IsEntityActive(npcComp.Entity))
                {
                    BridgeReflectionHelpers.SetMemberValue(npcComp, nameof(NPCComponent.Definition), origDef);
                }
            }
            catch
            {
            }
        }

        _originalNpcDefinitions.Clear();

        var perception = server is not null
            ? Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(server)
            : null;
        if (perception is not null)
        {
            foreach (var (entity, origPerc) in _originalEntityPerception)
            {
                try
                {
                    if (Se2DefinitionHelper.IsEntityActive(entity) && perception.GetPerceptionState(entity) is { } state)
                    {
                        state.Profile = origPerc;
                    }
                }
                catch
                {
                }
            }
        }

        _originalEntityPerception.Clear();

        foreach (var (moveComp, orig) in _originalAiMovement)
        {
            try
            {
                if (Se2DefinitionHelper.IsEntityActive(moveComp.Entity))
                {
                    moveComp.WalkSpeedMultiplier = orig.Walk;
                    moveComp.RunSpeedMultiplier = orig.Run;
                    moveComp.Acceleration = orig.Acc;
                    moveComp.Deceleration = orig.Dec;
                }
            }
            catch
            {
            }
        }

        _originalAiMovement.Clear();

        foreach (var (toolEntity, origData) in _modifiedNpcWeaponData)
        {
            try
            {
                if (!Se2DefinitionHelper.IsEntityActive(toolEntity)) continue;
                if (toolEntity.Data.TryGet<ProjectileWeaponBaseComponent.ProjectileWeaponData>(out var wData))
                {
                    wData.MinSpreadAngle = origData.MinSpread;
                    wData.MaxSpreadAngle = origData.MaxSpread;
                    wData.CooldownTime = origData.Cooldown;
                    toolEntity.Data.Set(wData);
                }
            }
            catch
            {
            }
        }

        _modifiedNpcWeaponData.Clear();
        ClearAllWeaponFireSuppressions(reasonKey: null, server);
        _weaponSuppressionReasons.Clear();
        _savedWeaponSuppressionCooldown.Clear();
        _rifleSpreadConfiguredNpcs.Clear();
        _npcAccuracyMultipliers.Clear();

        RefreshSleepTriggers(server);
        ReloadLiveBehaviorTrees(server);
        _configuredNpcs.Clear();
        _customBossNpcs.Clear();
        _activeGhostSnipers.Clear();
        _announcedMalfunctionNpcs.Clear();
        ReleaseAllZeroGravityAirHolds();
        _activeSaboteurNpc = null;
        _baselineEntityPerception.Clear();
        _temporaryPerceptionOverrides.Clear();
        _pendingInitialThreats.Clear();
        _spawnQueue.Clear();
        _weatherSightScale = 1.0;
        _configuredSharedVision = 60f;
        _configuredJetpackSharedVision = 200f;
        _prevJetpackHostileCount = 0;
        _hasReplenishedOnceForProfile = false;
    }

    private void ApplyBoatmanSpawnTables(
        DefinitionManager dm,
        NpcCombatSettings npc,
        string presetId,
        List<string> warnings)
    {
        var ratioPercent = Math.Clamp(npc.BoatmanRatioPercent.RepresentativeValue, 0.0, 100.0);
        if (ratioPercent <= 0.01 && string.Equals(presetId, "vanilla-standard", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        ApplyRatioToTablePair(
            dm,
            Se2DefinitionHelper.VanillaGuids.RenegadeColourVariants,
            Se2DefinitionHelper.VanillaGuids.BoatmanColourVariants,
            ratioPercent,
            warnings);

        ApplyRatioToTablePair(
            dm,
            Se2DefinitionHelper.VanillaGuids.RenegadeMaleColourVariants,
            Se2DefinitionHelper.VanillaGuids.BoatmanMaleColourVariants,
            ratioPercent,
            warnings);

        ApplyRatioToTablePair(
            dm,
            Se2DefinitionHelper.VanillaGuids.RenegadeFemaleColourVariants,
            Se2DefinitionHelper.VanillaGuids.BoatmanFemaleColourVariants,
            ratioPercent,
            warnings);

        if (Se2DefinitionHelper.TryGetDef<NPCSpawnTableDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RenegadeJetpackColourVariants) is not null &&
            Se2DefinitionHelper.TryGetDef<NPCSpawnTableDefinition>(dm, Se2DefinitionHelper.VanillaGuids.BoatmanJetpackColourVariants) is not null)
        {
            ApplyRatioToTablePair(
                dm,
                Se2DefinitionHelper.VanillaGuids.RenegadeJetpackColourVariants,
                Se2DefinitionHelper.VanillaGuids.BoatmanJetpackColourVariants,
                ratioPercent,
                warnings);
        }

        ApplyRatioToMixedTable(
            dm,
            Se2DefinitionHelper.VanillaGuids.BoatmanRenegadeColourVariants,
            Se2DefinitionHelper.VanillaGuids.BoatmanColourVariants,
            ratioPercent);
        ApplyRatioToMixedTable(
            dm,
            Se2DefinitionHelper.VanillaGuids.BoatmanRenegadeJetpackColourVariants,
            Se2DefinitionHelper.VanillaGuids.BoatmanJetpackColourVariants,
            ratioPercent);
    }

    private void ApplyRatioToTablePair(
        DefinitionManager dm,
        Guid renegadeTableGuid,
        Guid boatmanTableGuid,
        double boatmanRatioPercent,
        List<string> warnings)
    {
        var renegadeTable = Se2DefinitionHelper.TryGetDef<NPCSpawnTableDefinition>(dm, renegadeTableGuid);
        var boatmanTable = Se2DefinitionHelper.TryGetDef<NPCSpawnTableDefinition>(dm, boatmanTableGuid);
        if (renegadeTable is null || boatmanTable is null)
        {
            warnings.Add($"Missing spawn table for Boatman ratio injection ({renegadeTableGuid}).");
            return;
        }

        if (boatmanRatioPercent <= 0.01)
        {
            return;
        }

        var origRenegades = _snapshots.GetOriginalOrCurrent<ImmutableArray<NPCSpawnTableDefinition.Candidate>>(
            renegadeTable,
            nameof(NPCSpawnTableDefinition.Candidates));
        var boatmanPool = _snapshots.GetOriginalOrCurrent<ImmutableArray<NPCSpawnTableDefinition.Candidate>>(
            boatmanTable,
            nameof(NPCSpawnTableDefinition.Candidates));

        var totalR = 0.0;
        foreach (var c in origRenegades)
        {
            totalR += Math.Max(0f, c.Probability);
        }

        var totalB = 0.0;
        foreach (var c in boatmanPool)
        {
            totalB += Math.Max(0f, c.Probability);
        }

        var scaleFactor = CombatDirectorMath.ComputeBoatmanWeightScaleFactor(boatmanRatioPercent, totalR, totalB);
        var builder = ImmutableArray.CreateBuilder<NPCSpawnTableDefinition.Candidate>();

        if (!double.IsPositiveInfinity(scaleFactor))
        {
            foreach (var rCand in origRenegades)
            {
                if (rCand.Prefab is not null && rCand.Probability > 0f)
                {
                    builder.Add(rCand);
                }
            }
        }

        if (scaleFactor > 0.0)
        {
            var effectiveScale = double.IsPositiveInfinity(scaleFactor) ? 1.0 : scaleFactor;
            foreach (var bCand in boatmanPool)
            {
                if (bCand.Prefab is null || bCand.Probability <= 0f) continue;
                var scaled = (float)(bCand.Probability * effectiveScale);
                if (scaled > 1e-6f)
                {
                    builder.Add(new NPCSpawnTableDefinition.Candidate
                    {
                        Prefab = bCand.Prefab,
                        Probability = scaled
                    });
                }
            }
        }

        if (builder.Count == 0) return;

        _snapshots.SnapshotAndSet(renegadeTable, nameof(NPCSpawnTableDefinition.Candidates), builder.ToImmutable());
        _snapshots.SnapshotMember(renegadeTable, nameof(NPCSpawnTableDefinition.Sampler));
        RebuildSpawnTableSampler(renegadeTable);
    }

    private void ApplyRatioToMixedTable(DefinitionManager dm, Guid mixedTableGuid, Guid boatmanAllGuid, double boatmanRatioPercent)
    {
        var mixedTable = Se2DefinitionHelper.TryGetDef<NPCSpawnTableDefinition>(dm, mixedTableGuid);
        var boatmanAll = Se2DefinitionHelper.TryGetDef<NPCSpawnTableDefinition>(dm, boatmanAllGuid);
        if (mixedTable is null || boatmanAll is null) return;

        if (Math.Abs(boatmanRatioPercent - 50.0) <= 0.1 || boatmanRatioPercent <= 0.01)
        {
            return;
        }

        var origMixed = _snapshots.GetOriginalOrCurrent<ImmutableArray<NPCSpawnTableDefinition.Candidate>>(
            mixedTable,
            nameof(NPCSpawnTableDefinition.Candidates));
        var boatmanPrefabs = new HashSet<PrefabDefinition>();
        foreach (var c in _snapshots.GetOriginalOrCurrent<ImmutableArray<NPCSpawnTableDefinition.Candidate>>(
                     boatmanAll,
                     nameof(NPCSpawnTableDefinition.Candidates)))
        {
            if (c.Prefab is not null) boatmanPrefabs.Add(c.Prefab);
        }

        var renegades = new List<NPCSpawnTableDefinition.Candidate>();
        var boatmen = new List<NPCSpawnTableDefinition.Candidate>();
        var totalR = 0.0;
        var totalB = 0.0;

        foreach (var c in origMixed)
        {
            if (c.Prefab is null || c.Probability <= 0f) continue;
            if (boatmanPrefabs.Contains(c.Prefab))
            {
                boatmen.Add(c);
                totalB += c.Probability;
            }
            else
            {
                renegades.Add(c);
                totalR += c.Probability;
            }
        }

        var scaleFactor = CombatDirectorMath.ComputeBoatmanWeightScaleFactor(boatmanRatioPercent, totalR, totalB);
        var builder = ImmutableArray.CreateBuilder<NPCSpawnTableDefinition.Candidate>();

        if (!double.IsPositiveInfinity(scaleFactor))
        {
            builder.AddRange(renegades);
        }

        if (scaleFactor > 0.0)
        {
            var effectiveScale = double.IsPositiveInfinity(scaleFactor) ? 1.0 : scaleFactor;
            foreach (var b in boatmen)
            {
                var scaled = (float)(b.Probability * effectiveScale);
                if (scaled > 1e-6f)
                {
                    builder.Add(new NPCSpawnTableDefinition.Candidate { Prefab = b.Prefab, Probability = scaled });
                }
            }
        }

        if (builder.Count == 0) return;

        _snapshots.SnapshotAndSet(mixedTable, nameof(NPCSpawnTableDefinition.Candidates), builder.ToImmutable());
        _snapshots.SnapshotMember(mixedTable, nameof(NPCSpawnTableDefinition.Sampler));
        RebuildSpawnTableSampler(mixedTable);
    }

    private void ApplySharedPerceptionAndSleep(
        DefinitionManager dm,
        NpcCombatSettings npc,
        Session? serverSession,
        Random rng,
        List<string> warnings)
    {
        var percDef = Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PerceptionProfile);
        if (percDef is null)
        {
            warnings.Add("PerceptionProfileDefinition not found.");
            return;
        }

        var sight = Math.Clamp((float)npc.SightRangeMeters.Resolve(rng), 15f, 600f);
        _configuredSharedVision = sight;
        var effectiveSight = Math.Max(4f, (float)(sight * _weatherSightScale));
        var fovPrimary = Math.Clamp((float)npc.FieldOfViewDegrees.Resolve(rng), 30f, 360f);
        var fovSecondary = Math.Max(fovPrimary, Math.Clamp(fovPrimary * 1.5f, 90f, 360f));
        var hearing = Math.Clamp((float)npc.HearingRangeMeters.Resolve(rng), 10f, 600f);
        var reaction = Math.Clamp((float)npc.ReactionTimeSeconds.Resolve(rng), 0.05f, 2.0f);

        if (Math.Abs(effectiveSight - percDef.VisionMaxDistance) > 0.1f)
            _snapshots.SnapshotAndSet(percDef, nameof(PerceptionProfileDefinition.VisionMaxDistance), effectiveSight);
        if (Math.Abs(fovPrimary - percDef.PrimaryFOVDegrees) > 0.1f)
            _snapshots.SnapshotAndSet(percDef, nameof(PerceptionProfileDefinition.PrimaryFOVDegrees), fovPrimary);
        if (Math.Abs(fovSecondary - percDef.SecondaryFOVDegrees) > 0.1f)
            _snapshots.SnapshotAndSet(percDef, nameof(PerceptionProfileDefinition.SecondaryFOVDegrees), fovSecondary);
        if (Math.Abs(hearing - percDef.HearingMaxDistance) > 0.1f)
            _snapshots.SnapshotAndSet(percDef, nameof(PerceptionProfileDefinition.HearingMaxDistance), hearing);
        if (Math.Abs(reaction - percDef.RaycastInterval) > 0.01f)
            _snapshots.SnapshotAndSet(percDef, nameof(PerceptionProfileDefinition.RaycastInterval), reaction);

        ClearPerceptionCosines(percDef);

        var jetPercDef = Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.JetpackPerceptionProfile);
        if (jetPercDef is not null)
        {
            var origJetSight = _snapshots.GetOriginalOrCurrent<float>(jetPercDef, nameof(PerceptionProfileDefinition.VisionMaxDistance));
            var origJetHear = _snapshots.GetOriginalOrCurrent<float>(jetPercDef, nameof(PerceptionProfileDefinition.HearingMaxDistance));
            var sightRatio = sight / 60f;
            var hearRatio = hearing / 100f;
            var desiredJetSight = Math.Clamp(origJetSight * sightRatio, 15f, 650f);
            _configuredJetpackSharedVision = desiredJetSight;
            var effectiveJetSight = Math.Max(8f, (float)(desiredJetSight * _weatherSightScale));
            var desiredJetHear = Math.Clamp(origJetHear * hearRatio, 10f, 650f);

            if (Math.Abs(effectiveJetSight - jetPercDef.VisionMaxDistance) > 0.1f)
                _snapshots.SnapshotAndSet(jetPercDef, nameof(PerceptionProfileDefinition.VisionMaxDistance), effectiveJetSight);
            if (Math.Abs(fovPrimary - jetPercDef.PrimaryFOVDegrees) > 0.1f)
                _snapshots.SnapshotAndSet(jetPercDef, nameof(PerceptionProfileDefinition.PrimaryFOVDegrees), fovPrimary);
            if (Math.Abs(fovSecondary - jetPercDef.SecondaryFOVDegrees) > 0.1f)
                _snapshots.SnapshotAndSet(jetPercDef, nameof(PerceptionProfileDefinition.SecondaryFOVDegrees), fovSecondary);
            if (Math.Abs(desiredJetHear - jetPercDef.HearingMaxDistance) > 0.1f)
                _snapshots.SnapshotAndSet(jetPercDef, nameof(PerceptionProfileDefinition.HearingMaxDistance), desiredJetHear);
            if (Math.Abs(reaction - jetPercDef.RaycastInterval) > 0.01f)
                _snapshots.SnapshotAndSet(jetPercDef, nameof(PerceptionProfileDefinition.RaycastInterval), reaction);

            ClearPerceptionCosines(jetPercDef);
        }

        var aiConfig = Se2DefinitionHelper.TryGetDef<AIControllerConfiguration>(dm, Se2DefinitionHelper.VanillaGuids.AiControllerConfig);
        if (aiConfig is not null)
        {
            var origWake = _snapshots.GetOriginalOrCurrent<float>(aiConfig, nameof(AIControllerConfiguration.WakeDistance));
            var origSleep = _snapshots.GetOriginalOrCurrent<float>(aiConfig, nameof(AIControllerConfiguration.SleepDistance));

            var maxDesiredSight = Math.Max(
                sight,
                Math.Max(
                    (float)npc.EngagementRangeMeters.RepresentativeValue,
                    npc.GhostSnipers.Enabled ? (float)npc.GhostSnipers.SightRangeMeters.RepresentativeValue : 0f));

            var desiredWake = Math.Max(origWake, maxDesiredSight + 80f);
            var desiredSleep = Math.Max(origSleep, desiredWake + 100f);

            if (desiredWake > origWake + 1f)
            {
                _snapshots.SnapshotAndSet(aiConfig, nameof(AIControllerConfiguration.WakeDistance), desiredWake);
                _snapshots.SnapshotAndSet(aiConfig, nameof(AIControllerConfiguration.SleepDistance), desiredSleep);
                RefreshSleepTriggers(serverSession);
            }
        }
    }

    private void ApplySharedTargeting(
        DefinitionManager dm,
        NpcCombatSettings npc,
        Random rng,
        List<string> warnings)
    {
        var accMult = Math.Clamp((float)npc.AccuracyMultiplier.Resolve(rng), 0.1f, 3.0f);
        var engageMeters = Math.Clamp((float)npc.EngagementRangeMeters.Resolve(rng), 15f, Math.Max(60f, _currentRifleMaxRange));
        if (npc.CapEngagementToVisibleRange)
        {
            engageMeters = Math.Min(engageMeters, (float)Math.Clamp(npc.MaxVisibleEngagementMeters, 40.0, 1000.0));
        }

        var isStrictlyVanillaProfile = string.Equals(_profile.PresetId, BuiltInCombatPresets.VanillaStandardId, StringComparison.OrdinalIgnoreCase) &&
                                       Math.Abs(accMult - 1f) < 0.005f &&
                                       Math.Abs(engageMeters - 60f) < 1.0f;
        if (isStrictlyVanillaProfile)
        {
            return;
        }

        var effectiveTrooperMinSpread = ComputeHostileTrooperMinSpread(accMult);

        Guid[] targetingGuids =
        [
            Se2DefinitionHelper.VanillaGuids.RenegadeTargeting,
            Se2DefinitionHelper.VanillaGuids.BoatmanTargeting,
            Se2DefinitionHelper.VanillaGuids.RenegadeJetpackTargeting,
            Se2DefinitionHelper.VanillaGuids.BoatmanJetpackTargeting,
            Se2DefinitionHelper.VanillaGuids.FtueTargeting,
            Se2DefinitionHelper.VanillaGuids.GenericTargeting
        ];

        foreach (var guid in targetingGuids)
        {
            var targeting = Se2DefinitionHelper.TryGetDef<AITargetingDefinition>(dm, guid);
            if (targeting is null)
            {
                if (guid == Se2DefinitionHelper.VanillaGuids.RenegadeTargeting)
                {
                    warnings.Add("RenegadeNPC_AITargetingDefinition not found.");
                }

                continue;
            }

            var origAcc = _snapshots.GetOriginalOrCurrent<float>(targeting, nameof(AITargetingDefinition.ShootingAccuracy));
            var origMaxErr = _snapshots.GetOriginalOrCurrent<float>(targeting, nameof(AITargetingDefinition.MaxAimError));
            var origMinOpen = _snapshots.GetOriginalOrCurrent<float>(targeting, nameof(AITargetingDefinition.MinOpenFireHitChance));
            var origPrefHit = _snapshots.GetOriginalOrCurrent<float>(targeting, nameof(AITargetingDefinition.PreferredHitChance));

            // Keep NPC aim dodgeable (cap <= 0.72 so GetAimErrorScale never collapses to 0.0 aimbot, with >= 0.095 rad MaxAimError).
            var newAcc = Math.Clamp(origAcc * 0.68f * accMult, 0.05f, 0.72f);
            var newMaxErr = Math.Clamp((origMaxErr * 1.45f) / Math.Max(0.25f, accMult), 0.095f, 0.75f);

            var aimScale = AITargetingDefinition.GetAimErrorScale(newAcc);
            var solvedHitChance = AITargetingDefinition.EstimateHitChance(
                engageMeters,
                HumanSilhouette,
                effectiveTrooperMinSpread,
                aimScale,
                newMaxErr);

            // Solve engagement distance cleanly from Keen's spread+accuracy estimator so NPCs still open fire at range while missing a fair share of rounds.
            var newPreferred = engageMeters > 62f
                ? Math.Clamp(solvedHitChance, 0.0004f, 0.85f)
                : Math.Clamp(Math.Min(origPrefHit, Math.Max(0.002f, solvedHitChance * 0.85f)), 0.0004f, 0.85f);

            var newMinOpen = engageMeters > 62f
                ? Math.Clamp(newPreferred * 0.25f, 0f, 0.45f)
                : Math.Clamp(Math.Min(origMinOpen, newPreferred * 0.45f), 0f, 0.45f);

            _snapshots.SnapshotAndSet(targeting, nameof(AITargetingDefinition.ShootingAccuracy), newAcc);
            _snapshots.SnapshotAndSet(targeting, nameof(AITargetingDefinition.MaxAimError), newMaxErr);
            _snapshots.SnapshotAndSet(targeting, nameof(AITargetingDefinition.PreferredHitChance), newPreferred);
            _snapshots.SnapshotAndSet(targeting, nameof(AITargetingDefinition.MinOpenFireHitChance), newMinOpen);
        }
    }

    private void ApplyBehaviorTreesAndMovement(
        DefinitionManager dm,
        NpcCombatSettings npc,
        Session? serverSession,
        Random rng,
        List<string> warnings)
    {
        var squadAlertRadius = Math.Clamp((float)npc.SquadAlertRadiusMeters.Resolve(rng), 5f, 150f);
        var coverWaitMult = Math.Clamp((float)npc.CoverWaitMultiplier.Resolve(rng), 0.1f, 3.0f);
        var npcMoveMult = Math.Clamp((float)npc.MoveSpeedMultiplier.Resolve(rng), 0.25f, 3.0f);
        var netNpcMoveFactor = Math.Clamp(npcMoveMult / _sharedPlayerMoveScale, 0.1f, 6.0f);

        var btModified = false;

        // 1. Smarter tactics: upgrade StandardFight root to PatrolAndRest tactical cover + alert flow.
        var patrolBt = Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PatrolAndRestBt);
        var stdFightBt = Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.StandardFightBt);
        if (npc.SmarterTactics && patrolBt is not null && stdFightBt is not null && patrolBt.Root is not null)
        {
            _snapshots.SnapshotAndSet(stdFightBt, nameof(BehaviorTreeDefinition.Root), patrolBt.Root);
            btModified = true;
        }

        // 2. Patch combat subtree nodes (squad alert sharing, cover wait pacing, custom movement speeds).
        Guid[] combatTrees =
        [
            Se2DefinitionHelper.VanillaGuids.PatrolAndRestBt,
            Se2DefinitionHelper.VanillaGuids.BoatmanPatrolAndRestBt,
            Se2DefinitionHelper.VanillaGuids.StaticGuardBt,
            Se2DefinitionHelper.VanillaGuids.AlertStateSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.BoatmanAlertStateSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.TakingFireSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.PeekAndShootSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.ReloadAndShootSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.FindFiringLineSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.CautiousStateSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.SelfPreservationBt,
            Se2DefinitionHelper.VanillaGuids.DashToCoverSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.FireWhileMovingToCoverSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.CloseRangeFightSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.GrenadeReactionSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.GrenadeThrowSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.GrenadeThrowWardenSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.GrenadeWatcherSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.FlashedReactionSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.JetpackPatrolAndRestBt,
            Se2DefinitionHelper.VanillaGuids.JetpackAlertStateSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.JetpackFireOnTheMoveSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.JetpackFlightGateWardenSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.JetpackFlyToCoverSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.JetpackGoToPatrolPointSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.JetpackHoldVantageSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.JetpackLandIfHoveringSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.JetpackNoShotWardenSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.JetpackReloadAndShootSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.JetpackReturnHomeSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.JetpackSelfPreservationSubtreeBt,
            Se2DefinitionHelper.VanillaGuids.JetpackTakingFireSubtreeBt
        ];

        var visitedNodes = new HashSet<BehaviorTreeNodeObjectBuilder>(ReferenceEqualityComparer.Instance);
        foreach (var btGuid in combatTrees)
        {
            var btDef = Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, btGuid);
            if (btDef?.Root is null) continue;

            var isCoverWaitTree =
                btGuid == Se2DefinitionHelper.VanillaGuids.PeekAndShootSubtreeBt ||
                btGuid == Se2DefinitionHelper.VanillaGuids.ReloadAndShootSubtreeBt ||
                btGuid == Se2DefinitionHelper.VanillaGuids.AlertStateSubtreeBt ||
                btGuid == Se2DefinitionHelper.VanillaGuids.BoatmanAlertStateSubtreeBt ||
                btGuid == Se2DefinitionHelper.VanillaGuids.JetpackAlertStateSubtreeBt ||
                btGuid == Se2DefinitionHelper.VanillaGuids.JetpackReloadAndShootSubtreeBt ||
                btGuid == Se2DefinitionHelper.VanillaGuids.JetpackHoldVantageSubtreeBt;
            var isFiringLineTree = btGuid == Se2DefinitionHelper.VanillaGuids.FindFiringLineSubtreeBt;
            var isTimingSensitiveSubtree =
                btGuid == Se2DefinitionHelper.VanillaGuids.GrenadeThrowWardenSubtreeBt ||
                btGuid == Se2DefinitionHelper.VanillaGuids.GrenadeThrowSubtreeBt ||
                btGuid == Se2DefinitionHelper.VanillaGuids.GrenadeReactionSubtreeBt ||
                btGuid == Se2DefinitionHelper.VanillaGuids.GrenadeWatcherSubtreeBt ||
                btGuid == Se2DefinitionHelper.VanillaGuids.JetpackFlightGateWardenSubtreeBt ||
                btGuid == Se2DefinitionHelper.VanillaGuids.JetpackNoShotWardenSubtreeBt;

            foreach (var node in EnumerateBtNodes(btDef.Root, visitedNodes))
            {
                if (node is ShareThreatWithAgentsNodeObjectBuilder share)
                {
                    var origRadius = _snapshots.GetOriginalOrCurrent<float>(share, nameof(ShareThreatWithAgentsNodeObjectBuilder.Radius));
                    var desiredRadius = npc.SmarterTactics ? Math.Max(origRadius, Math.Max(squadAlertRadius, 25f)) : squadAlertRadius;
                    if (Math.Abs(desiredRadius - origRadius) > 0.2f || Math.Abs(desiredRadius - share.Radius) > 0.2f)
                    {
                        _snapshots.SnapshotAndSet(share, nameof(ShareThreatWithAgentsNodeObjectBuilder.Radius), desiredRadius);
                        btModified = true;
                    }

                    if (npc.SmarterTactics)
                    {
                        var origCd = _snapshots.GetOriginalOrCurrent<float>(share, nameof(ShareThreatWithAgentsNodeObjectBuilder.CooldownSeconds));
                        if (origCd > 1.0f)
                        {
                            _snapshots.SnapshotAndSet(share, nameof(ShareThreatWithAgentsNodeObjectBuilder.CooldownSeconds), 1.0f);
                            btModified = true;
                        }
                    }
                }
                else if (node is WaitNodeObjectBuilder waitNode && !isTimingSensitiveSubtree && (isCoverWaitTree || npc.SmarterTactics))
                {
                    var origWait = _snapshots.GetOriginalOrCurrent<float>(waitNode, nameof(WaitNodeObjectBuilder.Duration));
                    var tacticsScale = npc.SmarterTactics ? 0.75f : 1.0f;
                    var desiredWait = Math.Clamp(origWait * coverWaitMult * tacticsScale, 0.1f, 15.0f);
                    if (Math.Abs(desiredWait - origWait) > 0.02f)
                    {
                        _snapshots.SnapshotAndSet(waitNode, nameof(WaitNodeObjectBuilder.Duration), desiredWait);
                        btModified = true;
                    }
                }
                else if (node is CooldownNodeObjectBuilder cdNode && isFiringLineTree)
                {
                    var origCd = _snapshots.GetOriginalOrCurrent<float>(cdNode, nameof(CooldownNodeObjectBuilder.CooldownDuration));
                    var baseCd = npc.SmarterTactics ? Math.Min(origCd, 6.0f) : origCd;
                    var desiredCd = Math.Clamp(baseCd * coverWaitMult, 1.0f, 45.0f);
                    if (Math.Abs(desiredCd - origCd) > 0.1f)
                    {
                        _snapshots.SnapshotAndSet(cdNode, nameof(CooldownNodeObjectBuilder.CooldownDuration), desiredCd);
                        btModified = true;
                    }
                }

                if (node is MoveToTacticalCoverNodeObjectBuilder moveCover)
                {
                    var doctrine = _profile.Operations.NightStealth.CoverDoctrine;
                    if (doctrine != CoverMovementDoctrine.Vanilla)
                    {
                        _snapshots.SnapshotAndSet(moveCover, nameof(MoveToTacticalCoverNodeObjectBuilder.AutoCrouch), true);
                        _snapshots.SnapshotAndSet(moveCover, nameof(MoveToTacticalCoverNodeObjectBuilder.QueryRadius), Math.Max(moveCover.QueryRadius, 28f));
                        _snapshots.SnapshotAndSet(moveCover, nameof(MoveToTacticalCoverNodeObjectBuilder.MinHidingScore), Math.Max(moveCover.MinHidingScore, 0.65f));
                        _snapshots.SnapshotAndSet(moveCover, nameof(MoveToTacticalCoverNodeObjectBuilder.Speed), MoveSpeed.Sprint);
                        if (doctrine == CoverMovementDoctrine.AggressiveLeapfrog)
                        {
                            _snapshots.SnapshotAndSet(moveCover, nameof(MoveToTacticalCoverNodeObjectBuilder.MinDistanceFromThreat), Math.Min(moveCover.MinDistanceFromThreat, 8f));
                        }

                        btModified = true;
                    }
                }
                else if (node is FindTacticalCoverNodeObjectBuilder findCover)
                {
                    var doctrine = _profile.Operations.NightStealth.CoverDoctrine;
                    if (doctrine != CoverMovementDoctrine.Vanilla)
                    {
                        _snapshots.SnapshotAndSet(findCover, nameof(FindTacticalCoverNodeObjectBuilder.QueryRadius), Math.Max(findCover.QueryRadius, 28f));
                        _snapshots.SnapshotAndSet(findCover, nameof(FindTacticalCoverNodeObjectBuilder.MinHidingScore), Math.Max(findCover.MinHidingScore, 0.65f));
                        if (doctrine == CoverMovementDoctrine.AggressiveLeapfrog)
                        {
                            _snapshots.SnapshotAndSet(findCover, nameof(FindTacticalCoverNodeObjectBuilder.MinDistanceFromThreat), Math.Min(findCover.MinDistanceFromThreat, 8f));
                        }

                        btModified = true;
                    }
                }
                else if (node is SetCrouchNodeObjectBuilder crouchNode && _profile.Operations.NightStealth.CoverDoctrine == CoverMovementDoctrine.AggressiveLeapfrog)
                {
                    _snapshots.SnapshotAndSet(crouchNode, nameof(SetCrouchNodeObjectBuilder.StandUpWhenMoving), false);
                    btModified = true;
                }

                if (Math.Abs(netNpcMoveFactor - 1f) > 0.01f && TryScaleBtNodeCustomSpeed(node, netNpcMoveFactor))
                {
                    btModified = true;
                }
            }
        }

        // 3. Shared AIMovementDefinition acceleration + deceleration scaling (compensating player shared scale).
        if (Math.Abs(netNpcMoveFactor - 1f) > 0.01f)
        {
            var aiMoveDef = Se2DefinitionHelper.TryGetDef<AIMovementDefinition>(dm, Se2DefinitionHelper.VanillaGuids.AiMovement);
            if (aiMoveDef is not null)
            {
                var origAcc = _snapshots.GetOriginalOrCurrent<float>(aiMoveDef, nameof(AIMovementDefinition.Acceleration));
                var origDec = _snapshots.GetOriginalOrCurrent<float>(aiMoveDef, nameof(AIMovementDefinition.Deceleration));
                _snapshots.SnapshotAndSet(aiMoveDef, nameof(AIMovementDefinition.Acceleration), origAcc * netNpcMoveFactor);
                _snapshots.SnapshotAndSet(aiMoveDef, nameof(AIMovementDefinition.Deceleration), origDec * netNpcMoveFactor);
            }
            else
            {
                warnings.Add("AIMovementDefinition not found for NPC speed compensation.");
            }
        }

        if (btModified)
        {
            ReloadLiveBehaviorTrees(serverSession);
        }
    }

    private void ApplyJetpackSystems(DefinitionManager dm, NpcCombatSettings npc, Random rng)
    {
        var jetMoveDef = Se2DefinitionHelper.TryGetDef<JetpackMovementComponentDefinition>(
            dm,
            Se2DefinitionHelper.VanillaGuids.NpcJetpackMovementDef);
        if (jetMoveDef is not null)
        {
            var origThrust = _snapshots.GetOriginalOrCurrent<float>(
                jetMoveDef,
                nameof(JetpackMovementComponentDefinition.MaxThrust));
            var thrustMult = Math.Clamp((float)npc.JetpackThrustMultiplier.Resolve(rng), 0.25f, 4.0f);
            if (Math.Abs(thrustMult - 1.0f) > 0.01f)
            {
                _snapshots.SnapshotAndSet(
                    jetMoveDef,
                    nameof(JetpackMovementComponentDefinition.MaxThrust),
                    Math.Clamp(origThrust * thrustMult, 200f, 15000f));
            }
        }

        var malfunctionDef = Se2DefinitionHelper.TryGetDef<BackpackMalfunctionComponentDefinition>(
            dm,
            Se2DefinitionHelper.VanillaGuids.NpcBackpackMalfunctionDef);
        if (malfunctionDef is not null)
        {
            var origDamage = _snapshots.GetOriginalOrCurrent<float>(
                malfunctionDef,
                nameof(BackpackMalfunctionComponentDefinition.DamageToMalfunction));
            var weakMult = Math.Clamp((float)npc.BackpackWeakSpotHealthMultiplier.Resolve(rng), 0.25f, 10.0f);
            var hpScale = npc.ScaleBackpackWeakSpotWithNpcHealth
                ? Math.Clamp((float)npc.HealthMultiplier.RepresentativeValue, 0.25f, 20.0f)
                : 1.0f;
            var combined = Math.Clamp(weakMult * hpScale, 0.25f, 50.0f);
            if (Math.Abs(combined - 1.0f) > 0.01f)
            {
                _snapshots.SnapshotAndSet(
                    malfunctionDef,
                    nameof(BackpackMalfunctionComponentDefinition.DamageToMalfunction),
                    Math.Clamp(origDamage * combined, 10f, 10000f));
            }
        }
    }

    private bool TryScaleBtNodeCustomSpeed(BehaviorTreeNodeObjectBuilder node, float factor)
    {
        switch (node)
        {
            case ApproachTargetNodeObjectBuilder n when n.CustomSpeed > 0.01f:
                return ScaleCustomSpeed(n, nameof(ApproachTargetNodeObjectBuilder.CustomSpeed), factor);
            case MoveToPositionNodeObjectBuilder n when n.CustomSpeed > 0.01f:
                return ScaleCustomSpeed(n, nameof(MoveToPositionNodeObjectBuilder.CustomSpeed), factor);
            case MoveToTacticalCoverNodeObjectBuilder n when n.CustomSpeed > 0.01f:
                return ScaleCustomSpeed(n, nameof(MoveToTacticalCoverNodeObjectBuilder.CustomSpeed), factor);
            case FollowEntityNodeObjectBuilder n when n.CustomSpeed > 0.01f:
                return ScaleCustomSpeed(n, nameof(FollowEntityNodeObjectBuilder.CustomSpeed), factor);
            case RunAwayNodeObjectBuilder n when n.CustomSpeed > 0.01f:
                return ScaleCustomSpeed(n, nameof(RunAwayNodeObjectBuilder.CustomSpeed), factor);
            case PeekOutNodeObjectBuilder n when n.CustomSpeed > 0.01f:
                return ScaleCustomSpeed(n, nameof(PeekOutNodeObjectBuilder.CustomSpeed), factor);
            case PeekBackNodeObjectBuilder n when n.CustomSpeed > 0.01f:
                return ScaleCustomSpeed(n, nameof(PeekBackNodeObjectBuilder.CustomSpeed), factor);
            default:
                return false;
        }
    }

    private bool ScaleCustomSpeed(object node, string memberName, float factor)
    {
        var orig = _snapshots.GetOriginalOrCurrent<float>(node, memberName);
        if (orig <= 0.01f) return false;
        _snapshots.SnapshotAndSet(node, memberName, Math.Clamp(orig * factor, 0.2f, 25f));
        return true;
    }

    private void ScanAndConfigureHostileNpcs(Session serverSession, Random rng)
    {
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        if (identities is null)
        {
            HostilesAliveCount = 0;
            BoatmenAliveCount = 0;
            JetpackHostilesAliveCount = 0;
            return;
        }

        var dm = Singleton<DefinitionManager>.Instance;
        var hostiles = Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities);

        var boatmen = 0;
        var jetpacks = 0;
        var perceptionSession = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);

        foreach (var life in hostiles)
        {
            var entity = life.Entity;
            if (entity is null) continue;

            var npcComp = Se2DefinitionHelper.FindComponentOnEntity<NPCComponent>(entity);
            if (Se2DefinitionHelper.IsBoatmanNpc(dm, entity)) boatmen++;
            if (Se2DefinitionHelper.IsJetpackNpc(dm, entity))
            {
                jetpacks++;
                if (!_malfunctionShieldedNpcs.Contains(entity) &&
                    Se2DefinitionHelper.TryReadBackpackMalfunctionState(entity, out _, out _, out var malfPhase) &&
                    malfPhase != BackpackMalfunctionPhase.None &&
                    _announcedMalfunctionNpcs.Add(entity))
                {
                    TacticalCueRaised?.Invoke(SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.BackpackMalfunction);
                    if (Se2WorldContextScanner.TryReadWorldTransform(entity, out var wt))
                    {
                        SpatialJetpackSfxRequested?.Invoke(wt, 1);
                    }
                }
            }

            if (!_configuredNpcs.Contains(entity))
            {
                if (ConfigureSingleNpc(entity, npcComp, perceptionSession, serverSession, rng))
                {
                    _configuredNpcs.Add(entity);
                }
            }
            else if (!_rifleSpreadConfiguredNpcs.Contains(entity) &&
                     !_activeGhostSnipers.Contains(entity) &&
                     !_customBossNpcs.Contains(entity) &&
                     dm is not null)
            {
                // Apply trooper rifle dispersion once the NPC finishes equipping their Rifle tool entity.
                var acc = _npcAccuracyMultipliers.GetValueOrDefault(entity, 1.0f);
                ApplyHostileTrooperRifleDispersion(entity, dm, acc);
            }
        }

        _announcedMalfunctionNpcs.RemoveWhere(e => !Se2DefinitionHelper.IsEntityActive(e));
        HostilesAliveCount = hostiles.Count;
        BoatmenAliveCount = boatmen;
        JetpackHostilesAliveCount = jetpacks;
        if (jetpacks > _prevJetpackHostileCount && (DateTime.UtcNow - _lastJetpackCueUtc).TotalSeconds >= 25.0)
        {
            _lastJetpackCueUtc = DateTime.UtcNow;
            TacticalCueRaised?.Invoke(SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.JetpackHostileInbound);
        }

        _prevJetpackHostileCount = jetpacks;
    }

    private bool ConfigureSingleNpc(
        Entity entity,
        NPCComponent? npcComp,
        PerceptionSessionComponent? perceptionSession,
        Session serverSession,
        Random rng,
        bool? overrideGhostSniperRole = null)
    {
        if (_customBossNpcs.Contains(entity))
        {
            return true;
        }

        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return false;

        var isJetpack = Se2DefinitionHelper.IsJetpackNpc(dm, entity);
        ConfigureNpcGrenadeLoadout(entity, isJetpack, dm, _profile.Grenades, rng);

        PruneDeadGhostSnipers();
        var npc = _profile.Npc;
        var ghost = npc.GhostSnipers;
        var canAddMoreSnipers = _activeGhostSnipers.Contains(entity) || _activeGhostSnipers.Count < MaxActiveGhostSnipers;
        var isSniper = !isJetpack && canAddMoreSnipers && (overrideGhostSniperRole.HasValue
            ? overrideGhostSniperRole.Value
            : (ghost.Enabled && (rng.NextDouble() * 100.0) < Math.Clamp(ghost.SniperSharePercent.Resolve(rng), 0.0, 100.0)));
        if (isSniper)
        {
            _activeGhostSnipers.Add(entity);
            ApplySemiAutoSniperWeaponCadence(entity, dm);
        }

        // 1. Virtual Effective HP scaling (handles Fixed != 1x and Random range).
        var hpMult = Math.Clamp((float)npc.HealthMultiplier.Resolve(rng), 0.05f, 1000f);
        _virtualHp.RegisterOrUpdateNpc(entity, hpMult);

        // 2. Per-NPC Perception cloning (for Ghost Snipers or any Random perception field).
        var hasRandomPerc = npc.SightRangeMeters.Mode == StatSettingMode.Random ||
                            npc.FieldOfViewDegrees.Mode == StatSettingMode.Random ||
                            npc.HearingRangeMeters.Mode == StatSettingMode.Random ||
                            npc.ReactionTimeSeconds.Mode == StatSettingMode.Random;

        var percConfigured = true;
        if (isSniper || hasRandomPerc)
        {
            var percState = perceptionSession?.GetPerceptionState(entity);
            var sharedPerc = Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PerceptionProfile);
            var jetPerc = Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.JetpackPerceptionProfile);
            var defaultPerc = isJetpack ? (jetPerc ?? sharedPerc) : sharedPerc;
            var resolvedSourcePerc = percState?.Profile ?? npcComp?.Definition?.Perception ?? defaultPerc;

            if (percState is null && perceptionSession is not null)
            {
                percConfigured = false;
            }
            else if (percState is not null && resolvedSourcePerc is { } basePerc)
            {
                TrackEntityPerceptionOrigin(entity, percState.Profile ?? npcComp?.Definition?.Perception ?? defaultPerc ?? basePerc);

                var percClone = BridgeReflectionHelpers.CloneViaMemberwise(_originalEntityPerception.GetValueOrDefault(entity, basePerc));
                var resolvedSight = isSniper
                    ? Math.Clamp((float)ghost.SightRangeMeters.Resolve(rng), 30f, 600f)
                    : Math.Clamp((float)npc.SightRangeMeters.Resolve(rng), 15f, 600f);
                var sight = isJetpack && !isSniper
                    ? Math.Clamp((basePerc.VisionMaxDistance > 1f ? basePerc.VisionMaxDistance : 200f) * (resolvedSight / 60f), 15f, 650f)
                    : resolvedSight;
                var fovPrim = Math.Clamp((float)npc.FieldOfViewDegrees.Resolve(rng), 30f, 360f);
                var fovSec = Math.Max(fovPrim, Math.Clamp(fovPrim * 1.5f, 90f, 360f));
                var hear = Math.Clamp((float)npc.HearingRangeMeters.Resolve(rng), 10f, 600f);
                if (isJetpack) hear = Math.Clamp(hear * 1.5f, 10f, 650f);
                var react = Math.Clamp((float)npc.ReactionTimeSeconds.Resolve(rng), 0.05f, 2.0f);

                var effectiveSight = Math.Max(4f, (float)(sight * _weatherSightScale));
                BridgeReflectionHelpers.SetMemberValue(percClone, nameof(PerceptionProfileDefinition.VisionMaxDistance), effectiveSight);
                BridgeReflectionHelpers.SetMemberValue(percClone, nameof(PerceptionProfileDefinition.PrimaryFOVDegrees), fovPrim);
                BridgeReflectionHelpers.SetMemberValue(percClone, nameof(PerceptionProfileDefinition.SecondaryFOVDegrees), fovSec);
                BridgeReflectionHelpers.SetMemberValue(percClone, nameof(PerceptionProfileDefinition.HearingMaxDistance), hear);
                BridgeReflectionHelpers.SetMemberValue(percClone, nameof(PerceptionProfileDefinition.RaycastInterval), react);
                ClearPerceptionCosines(percClone);

                _baselineEntityPerception[entity] = (percClone, sight);
                RefreshEffectiveEntityPerception(entity, perceptionSession!);
            }
        }

        var resolvedAccMult = isSniper
            ? Math.Clamp((float)ghost.AccuracyMultiplier.Resolve(rng), 0.1f, 3.0f)
            : Math.Clamp((float)npc.AccuracyMultiplier.Resolve(rng), 0.1f, 3.0f);
        _npcAccuracyMultipliers[entity] = resolvedAccMult;
        if (!isSniper && !string.Equals(_profile.PresetId, BuiltInCombatPresets.VanillaStandardId, StringComparison.OrdinalIgnoreCase))
        {
            ApplyHostileTrooperRifleDispersion(entity, dm, resolvedAccMult);
        }

        // 3. Per-NPC Targeting / Ghost Sniper cloning (clones NPCDefinition + AITargetingDefinition via MemberwiseClone).
        var hasRandomTargeting = npc.AccuracyMultiplier.Mode == StatSettingMode.Random ||
                                 npc.EngagementRangeMeters.Mode == StatSettingMode.Random;
        if ((isSniper || hasRandomTargeting) && npcComp is not null && npcComp.Definition is not null)
        {
            if (!_originalNpcDefinitions.TryGetValue(npcComp, out var origNpcDef))
            {
                origNpcDef = npcComp.Definition;
                _originalNpcDefinitions[npcComp] = origNpcDef;
            }

            if (origNpcDef.Targeting is { } origTargeting)
            {
                var origAcc = _snapshots.GetOriginalOrCurrent<float>(origTargeting, nameof(AITargetingDefinition.ShootingAccuracy));
                var origMaxErr = _snapshots.GetOriginalOrCurrent<float>(origTargeting, nameof(AITargetingDefinition.MaxAimError));

                var clonedNpc = BridgeReflectionHelpers.CloneViaMemberwise(origNpcDef);
                var clonedTargeting = BridgeReflectionHelpers.CloneViaMemberwise(origTargeting);

                var accMult = resolvedAccMult;
                var engageMeters = isSniper
                    ? Math.Clamp((float)ghost.EngagementRangeMeters.Resolve(rng), 30f, Math.Max(80f, _currentRifleMaxRange))
                    : Math.Clamp((float)npc.EngagementRangeMeters.Resolve(rng), 15f, Math.Max(60f, _currentRifleMaxRange));
                if (npc.CapEngagementToVisibleRange)
                {
                    engageMeters = Math.Min(engageMeters, (float)Math.Clamp(npc.MaxVisibleEngagementMeters, 40.0, 1000.0));
                }

                var newAcc = isSniper
                    ? Math.Clamp(origAcc * 0.80f * accMult, 0.08f, 0.84f)
                    : Math.Clamp(origAcc * 0.68f * accMult, 0.05f, 0.72f);
                var newMaxErr = isSniper
                    ? Math.Clamp((origMaxErr * 1.18f) / Math.Max(0.25f, accMult), 0.042f, 0.50f)
                    : Math.Clamp((origMaxErr * 1.45f) / Math.Max(0.25f, accMult), 0.095f, 0.75f);
                var spreadForEstimator = isSniper ? 0.0055f : ComputeHostileTrooperMinSpread(accMult);
                var aimScale = AITargetingDefinition.GetAimErrorScale(newAcc);
                var prefHit = Math.Clamp(
                    AITargetingDefinition.EstimateHitChance(engageMeters, HumanSilhouette, spreadForEstimator, aimScale, newMaxErr),
                    0.0004f,
                    0.85f);
                var minOpen = Math.Clamp(prefHit * 0.25f, 0f, 0.45f);

                if (isSniper)
                {
                    BridgeReflectionHelpers.SetMemberValue(clonedTargeting, nameof(AITargetingDefinition.MinEngagementRange), 45f);
                }

                BridgeReflectionHelpers.SetMemberValue(clonedTargeting, nameof(AITargetingDefinition.ShootingAccuracy), newAcc);
                BridgeReflectionHelpers.SetMemberValue(clonedTargeting, nameof(AITargetingDefinition.MaxAimError), newMaxErr);
                BridgeReflectionHelpers.SetMemberValue(clonedTargeting, nameof(AITargetingDefinition.PreferredHitChance), prefHit);
                BridgeReflectionHelpers.SetMemberValue(clonedTargeting, nameof(AITargetingDefinition.MinOpenFireHitChance), minOpen);
                BridgeReflectionHelpers.SetMemberValue(clonedNpc, nameof(NPCDefinition.Targeting), clonedTargeting);
                BridgeReflectionHelpers.SetMemberValue(npcComp, nameof(NPCComponent.Definition), clonedNpc);
            }
        }

        // 4. Prioritize cover for Ghost Snipers if they started with StandardFight.
        if (isSniper && ghost.PrioritizeCover)
        {
            var patrolBt = Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PatrolAndRestBt);
            var stdBt = Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.StandardFightBt);
            var btComp = Se2DefinitionHelper.FindComponentOnEntity<BehaviorTreeComponent>(entity);
            var btSession = Se2WorldContextScanner.TryFindComponent<BehaviorTreeSessionComponent>(serverSession);
            if (btComp is not null && btSession is not null && patrolBt is not null &&
                stdBt is not null && ReferenceEquals(btComp.TreeDefinition, stdBt))
            {
                try
                {
                    SetupBehaviorTreeMethod?.Invoke(btSession, [btComp, patrolBt]);
                }
                catch
                {
                }
            }
        }

        // 5. Per-NPC Movement speed scaling + compensation for shared player speed.
        var npcMoveComp = Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(entity);
        if (npcMoveComp is not null)
        {
            if (!_originalAiMovement.TryGetValue(npcMoveComp, out var origMove))
            {
                origMove = (npcMoveComp.WalkSpeedMultiplier, npcMoveComp.RunSpeedMultiplier, npcMoveComp.Acceleration, npcMoveComp.Deceleration);
                _originalAiMovement[npcMoveComp] = origMove;
            }

            var moveMult = Math.Clamp((float)npc.MoveSpeedMultiplier.Resolve(rng), 0.25f, 3.0f);
            var netFactor = Math.Clamp(moveMult / _sharedPlayerMoveScale, 0.1f, 6.0f);
            npcMoveComp.WalkSpeedMultiplier = origMove.Walk * netFactor;
            npcMoveComp.RunSpeedMultiplier = origMove.Run * netFactor;
            npcMoveComp.Acceleration = origMove.Acc * netFactor;
            npcMoveComp.Deceleration = origMove.Dec * netFactor;
        }

        return percConfigured;
    }

    private void UpdateGridScalingTelemetry(Session? serverSession, Se2WorldContextScanner.PlayerContextInfo player)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            ResolvedBaseGrid = null;
            ResolvedBaseName = null;
            NearestGridBlockCount = null;
            NearestGridMultiplier = 1.0;
            DetectedPlayerAntennasCount = 0;
            return;
        }

        var now = DateTime.UtcNow;
        if (now < _nextGridTelemetryScanUtc)
        {
            return;
        }

        _nextGridTelemetryScanUtc = now.AddSeconds(2.0);
        var (d9Base, baseName, nearest) = Se2DefinitionHelper.ResolveBaseGridD9(
            serverSession,
            player,
            _profile.Safety.BaseDetectionRadiusMeters);

        ResolvedBaseGrid = d9Base;
        ResolvedBaseName = baseName;

        if (nearest is null)
        {
            NearestGridBlockCount = null;
            NearestGridMultiplier = 1.0;
            DetectedPlayerAntennasCount = 0;
            return;
        }

        NearestGridBlockCount = nearest.BlockCount;
        NearestGridMultiplier = _profile.Npc.UseGridSizeScaling
            ? CombatDirectorMath.GetGridSizeSpawnMultiplier(nearest.BlockCount)
            : 1.0;

        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
        var antennas = Se2WorldContextScanner.CollectPlayerAntennas(serverSession, player.PlayerPosition, ownership, player.LocalOwnerId);
        DetectedPlayerAntennasCount = antennas.Count;
    }

    /// <summary>
    /// Cleans up ONLY dead NPC character entities (hostile or friendly NPCs with <c>!CharacterLifeComponent.IsAlive</c>)
    /// after a minimum 3 s grace window so SE2's <c>CharacterDeathServerComponent.OnCharacterDeathSignal</c> has already
    /// spawned the separate dropped loot <c>Backpack</c> container and all Boss/Nemesis/Wingman death handlers have run.
    /// Living NPCs, player characters, and dropped loot backpacks are never touched.
    /// </summary>
    public int ProcessDeadNpcCleanup(Session? serverSession, Se2WorldContextScanner.PlayerContextInfo player)
    {
        var mode = _profile.Safety.DeadNpcCleanup;
        if (mode == DeadNpcCleanupMode.Off || serverSession is null || serverSession.IsUnloading)
        {
            _deadNpcFirstSeenUtc.Clear();
            _nextDeadNpcSweepUtc = DateTime.MinValue;
            return 0;
        }

        const double PostDeathRagdollAndLootGraceSeconds = 3.0;
        var now = DateTime.UtcNow;

        // 1. Prune already-closed entities from tracking.
        if (_deadNpcFirstSeenUtc.Count > 0)
        {
            List<Entity>? inactive = null;
            foreach (var kvp in _deadNpcFirstSeenUtc)
            {
                if (!Se2DefinitionHelper.IsEntityActive(kvp.Key))
                {
                    inactive ??= new List<Entity>();
                    inactive.Add(kvp.Key);
                }
            }

            if (inactive is not null)
            {
                foreach (var dead in inactive)
                {
                    _deadNpcFirstSeenUtc.Remove(dead);
                }
            }
        }

        // 2. Discover newly dead NPC character entities (never living NPCs, never players, never loot backpacks).
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        foreach (var life in Se2WorldContextScanner.FindAllComponents<CharacterLifeComponent>(serverSession))
        {
            if (life.IsAlive) continue;
            var entity = life.Entity;
            if (!Se2DefinitionHelper.IsEntityActive(entity)) continue;
            if (player.CharacterEntity is not null && ReferenceEquals(entity, player.CharacterEntity)) continue;

            var isNpc = Se2DefinitionHelper.IsHostileNpc(entity!, identities) ||
                        Se2DefinitionHelper.FindComponentOnEntity<NPCComponent>(entity!) is not null;
            if (!isNpc) continue;

            if (Se2DefinitionHelper.FindComponentOnEntity<Keen.Game2.Client.GameSystems.PlayerControl.PlayerControllerComponent>(entity!) is not null)
            {
                continue;
            }

            _deadNpcFirstSeenUtc.TryAdd(entity!, now);
        }

        if (_deadNpcFirstSeenUtc.Count == 0)
        {
            return 0;
        }

        if (mode == DeadNpcCleanupMode.Every30Seconds)
        {
            if (_nextDeadNpcSweepUtc == DateTime.MinValue)
            {
                _nextDeadNpcSweepUtc = now.AddSeconds(30.0);
            }

            if (now < _nextDeadNpcSweepUtc)
            {
                return 0;
            }

            _nextDeadNpcSweepUtc = now.AddSeconds(30.0);
        }

        List<Entity>? readyToClose = null;
        foreach (var (entity, firstSeenUtc) in _deadNpcFirstSeenUtc)
        {
            if ((now - firstSeenUtc).TotalSeconds >= PostDeathRagdollAndLootGraceSeconds)
            {
                readyToClose ??= new List<Entity>();
                readyToClose.Add(entity);
            }
        }

        if (readyToClose is null || readyToClose.Count == 0)
        {
            return 0;
        }

        var spawner = Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(serverSession);
        var closed = 0;
        foreach (var entity in readyToClose)
        {
            _deadNpcFirstSeenUtc.Remove(entity);
            if (!Se2DefinitionHelper.IsEntityActive(entity) || !serverSession.IsEntityInScene(entity)) continue;

            // Double-verify still dead (and not mid-jetpack-malfunction detonation) right before closing.
            var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(entity);
            if (life is null || life.IsAlive) continue;
            if (Se2DefinitionHelper.TryReadBackpackMalfunctionState(entity, out _, out _, out var corpseMalfPhase) &&
                corpseMalfPhase != BackpackMalfunctionPhase.None)
            {
                continue;
            }

            ReleaseZeroGravityAirHold(entity);
            _virtualHp.UnregisterNpc(entity);
            _configuredNpcs.Remove(entity);
            _customBossNpcs.Remove(entity);
            _activeGhostSnipers.Remove(entity);
            _baselineEntityPerception.Remove(entity);
            _temporaryPerceptionOverrides.Remove(entity);

            if (Se2DefinitionHelper.SafeCloseServerEntity(serverSession, entity, spawner))
            {
                closed++;
            }
        }

        if (closed > 0)
        {
            BridgeDiagnosticsLogger.Info("CorpseCleanup", $"Cleared {closed} dead NPC corpse(s) (mode={mode}; living NPCs & loot backpacks preserved).");
        }

        return closed;
    }

    private void ProcessTacticalTargetPriorities(Session serverSession, Se2WorldContextScanner.PlayerContextInfo player)
    {
        var priorities = _profile.Npc.TargetPriorities;
        var hasTargetPriority = priorities.TargetPlayerAntennas ||
                                priorities.AttackPlayerBuildings ||
                                priorities.AttackPlayerVehicles;

        var dm = Singleton<DefinitionManager>.Instance;
        if (!hasTargetPriority || !player.PlayerPosition.HasValue || dm is null)
        {
            RestoreSaboteurToRifleIfNeeded(dm);
            return;
        }

        var targetPos = TryFindPriorityInfrastructureTarget(serverSession, player, priorities);
        if (!targetPos.HasValue)
        {
            RestoreSaboteurToRifleIfNeeded(dm);
            return;
        }

        var now = DateTime.UtcNow;
        if ((now - _lastTacticalDirectiveUtc).TotalSeconds >= 4.0)
        {
            _lastTacticalDirectiveUtc = now;
            var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
            foreach (var entry in _pluginSpawnedNpcs)
            {
                var npc = entry.Character;
                if (!Se2DefinitionHelper.IsEntityActive(npc) || _customBossNpcs.Contains(npc)) continue;
                var pState = perception?.GetPerceptionState(npc);
                if (pState?.PrimaryThreat is not null) continue;

                Se2DefinitionHelper.TryWriteInitialThreat(npc, serverSession, targetPos.Value, durationSeconds: 8.0);
            }
        }

        MaintainAntiGridSaboteur(serverSession, dm, targetPos.Value, priorities.AllowAntiGridSaboteurRockets);
    }

    private Vector3D? TryFindPriorityInfrastructureTarget(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        NpcTargetPrioritySettings priorities)
    {
        var playerPos = player.PlayerPosition!.Value;
        var maxRange = Math.Max(50.0, _profile.Safety.BaseDetectionRadiusMeters) * 1.5;
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);

        if (priorities.TargetPlayerAntennas)
        {
            var antennas = Se2WorldContextScanner.CollectPlayerAntennas(serverSession, playerPos, ownership, player.LocalOwnerId);
            if (antennas.Count > 0 && antennas[0].DistanceMeters <= maxRange)
            {
                return antennas[0].WorldPosition;
            }
        }

        if (priorities.AttackPlayerBuildings || priorities.AttackPlayerVehicles)
        {
            var grids = Se2WorldContextScanner.CollectWorldGridCandidates(coreScene, serverSession, playerPos, ownership, player.LocalOwnerId);
            foreach (var g in grids)
            {
                if (!g.IsOwnedByLocalPlayer || (g.DistanceMeters ?? double.PositiveInfinity) > maxRange)
                {
                    continue;
                }

                if ((priorities.AttackPlayerBuildings && g.IsStatic) ||
                    (priorities.AttackPlayerVehicles && !g.IsStatic))
                {
                    return Se2DefinitionHelper.GetGridWorldCenter(g);
                }
            }
        }

        return null;
    }

    private void MaintainAntiGridSaboteur(Session serverSession, DefinitionManager dm, Vector3D targetPos, bool allowSaboteurRockets)
    {
        if (!allowSaboteurRockets)
        {
            RestoreSaboteurToRifleIfNeeded(dm);
            return;
        }

        if (_activeSaboteurNpc is not null)
        {
            var sabLife = Se2DefinitionHelper.IsEntityActive(_activeSaboteurNpc)
                ? Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(_activeSaboteurNpc)
                : null;
            if (sabLife is null || !sabLife.IsAlive || _customBossNpcs.Contains(_activeSaboteurNpc))
            {
                _activeSaboteurNpc = null;
            }
        }

        if (_activeSaboteurNpc is null)
        {
            var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
            if (identities is null) return;

            Entity? candidate = null;
            var bestDist = double.PositiveInfinity;
            foreach (var life in Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities))
            {
                var entity = life.Entity;
                if (entity is null || _customBossNpcs.Contains(entity)) continue;
                if (!Se2DefinitionHelper.IsBoatmanNpc(dm, entity)) continue;
                if (!Se2WorldContextScanner.TryReadWorldTransform(entity, out var wt)) continue;

                var dist = Se2DefinitionHelper.DistanceBetween(wt.Position, targetPos);
                if (dist <= 90.0 && dist < bestDist)
                {
                    bestDist = dist;
                    candidate = entity;
                }
            }

            _activeSaboteurNpc = candidate;
        }

        if (_activeSaboteurNpc is null)
        {
            return;
        }

        if (Se2WorldContextScanner.TryReadWorldTransform(_activeSaboteurNpc, out var sabWt) &&
            Se2DefinitionHelper.DistanceBetween(sabWt.Position, targetPos) > 110.0)
        {
            RestoreSaboteurToRifleIfNeeded(dm);
            return;
        }

        var tools = Se2DefinitionHelper.FindComponentOnEntity<ToolsComponent>(_activeSaboteurNpc);
        var rocketPrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RocketLauncherServerPrefab);
        if (tools is null || rocketPrefab is null) return;

        if (!tools.IsToolEquipped(rocketPrefab) && tools.CanEquipTool && !tools.IsEquipInProgress)
        {
            try
            {
                tools.EquipToolDirect(rocketPrefab);
                BridgeDiagnosticsLogger.Info(
                    "Explosions",
                    $"SaboteurRocket equipped on npc={_activeSaboteurNpc.DebugName ?? Se2WorldContextScanner.TryReadEntityPackedId(_activeSaboteurNpc, _activeSaboteurNpc)}.");
                TacticalCueRaised?.Invoke("RocketsInbound");
            }
            catch
            {
            }
        }

        var currentTool = tools.CurrentTool;
        if (!Se2DefinitionHelper.IsEntityActive(currentTool) || !tools.IsToolEquipped(rocketPrefab))
        {
            return;
        }

        var weapon = Se2DefinitionHelper.FindComponentOnEntity<ProjectileWeaponBaseComponent>(currentTool!);
        if (weapon is not null && weapon.Data.TryGet<ProjectileWeaponBaseComponent.ProjectileWeaponData>(out var wData))
        {
            // Enforce >= 4.5 s rocket cooldown via ProjectileWeaponData without flipping HasUnlimitedAmmo = false.
            wData.CooldownTime = TimeSpan.FromSeconds(4.5);
            wData.MinSpreadAngle = 0.012f;
            wData.MaxSpreadAngle = 0.035f;
            weapon.Data.Set(wData);
        }

        if (Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RocketLauncherAmmoItem) is { } rocketAmmo)
        {
            try
            {
                var total = FixedPoint.Zero;
                foreach (var inv in Se2DefinitionHelper.FindAllComponentsOnEntity<InventoryComponent>(_activeSaboteurNpc))
                {
                    total += inv.CountItem(rocketAmmo);
                }

                if (total < FixedPoint.MultiplySafe(FixedPoint.One, 2))
                {
                    Se2DefinitionHelper.TryAddItemToCompatibleInventory(_activeSaboteurNpc, new ItemStack(rocketAmmo, FixedPoint.One));
                }
            }
            catch
            {
            }
        }
    }

    private void RestoreSaboteurToRifleIfNeeded(DefinitionManager? dm)
    {
        if (_activeSaboteurNpc is null) return;
        try
        {
            if (dm is not null && Se2DefinitionHelper.IsEntityActive(_activeSaboteurNpc))
            {
                var tools = Se2DefinitionHelper.FindComponentOnEntity<ToolsComponent>(_activeSaboteurNpc);
                var riflePrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleServerPrefab);
                if (tools is not null && riflePrefab is not null && !tools.IsToolEquipped(riflePrefab) && tools.CanEquipTool && !tools.IsEquipInProgress)
                {
                    tools.EquipToolDirect(riflePrefab);
                }
            }
        }
        catch
        {
        }
        finally
        {
            _activeSaboteurNpc = null;
        }
    }

    private void ScheduleExtraEncountersIfNeeded(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (!_profile.Npc.EnableExtraSpawns || !player.PlayerPosition.HasValue) return;
        if (_spawnQueue.Count > 0) return;

        var now = DateTime.UtcNow;
        if (_hasReplenishedOnceForProfile && (now - _lastEncounterReplenishUtc).TotalSeconds < 20.0)
        {
            return;
        }

        var cap = Math.Clamp(_profile.Safety.MaxActivePluginNpcs, BridgeProtocolConstants.MinActiveNpcCap, BridgeProtocolConstants.MaxActiveNpcCap);
        var modes = _profile.Modes;
        var bossReserve = modes.Boss.Enabled
            ? Math.Min(5, 1 + (int)Math.Ceiling(modes.Boss.EscortGuardCount.Max))
            : 0;
        var directorActive = modes.Waves.Enabled || modes.Ambush.Enabled || modes.Paratroopers.Enabled;
        var ambientCap = directorActive
            ? Math.Max(1, (cap - bossReserve) / 2)
            : Math.Max(1, cap - bossReserve);

        var alivePluginNpcs = _pluginSpawnedNpcs.Count;
        var baseSquad = Math.Max(1.0, _profile.Npc.SquadSize.Resolve(rng));
        var scaledTarget = _profile.Npc.UseGridSizeScaling && NearestGridBlockCount.HasValue
            ? baseSquad * CombatDirectorMath.GetGridSizeSpawnMultiplier(NearestGridBlockCount.Value)
            : baseSquad;

        var desiredActive = Math.Clamp((int)Math.Round(scaledTarget, MidpointRounding.AwayFromZero), 1, ambientCap);
        var deficit = desiredActive - alivePluginNpcs;
        if (deficit <= 0)
        {
            _hasReplenishedOnceForProfile = true;
            return;
        }

        _hasReplenishedOnceForProfile = true;
        _lastEncounterReplenishUtc = now;

        var playerPos = player.PlayerPosition.Value;
        var squadBearing = rng.NextDouble() * (Math.PI * 2.0);
        for (var i = 0; i < deficit; i++)
        {
            var angle = squadBearing + ((rng.NextDouble() - 0.5) * 1.4);
            var dist = 55.0 + (rng.NextDouble() * 55.0);
            var transform = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
                serverSession,
                player,
                playerPos,
                playerPos,
                Math.Cos(angle) * dist,
                Math.Sin(angle) * dist,
                heightAboveSurface: 1.0);
            _spawnQueue.Add(new PendingSpawnItem(
                Category: PluginSpawnCategory.ExtraEncounter,
                ExplicitTransform: transform,
                ForwardOffset: 0,
                RightOffset: 0,
                HeightOffset: 1.0,
                NpcPrefab: null,
                WeaponPrefab: null,
                BehaviorTree: null,
                DebugName: "CD_EncounterNpc",
                InitialThreatPosition: null,
                InitialThreatDurationSeconds: 90.0,
                IsCustomBossManaged: false,
                OverrideGhostSniperRole: null,
                OnSpawned: null));
        }
    }

    private void DrainSpawnQueue(Session serverSession, Se2WorldContextScanner.PlayerContextInfo player, Random rng)
    {
        if (_spawnQueue.Count == 0 || !player.PlayerPosition.HasValue) return;

        var spawner = Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(serverSession);
        var dm = Singleton<DefinitionManager>.Instance;
        if (spawner is null || dm is null)
        {
            _spawnQueue.Clear();
            return;
        }

        var cap = Math.Clamp(_profile.Safety.MaxActivePluginNpcs, BridgeProtocolConstants.MinActiveNpcCap, BridgeProtocolConstants.MaxActiveNpcCap);
        var maxPerFrame = Math.Clamp(_profile.Safety.MaxSpawnsPerFrame, 1, BridgeProtocolConstants.MaxSpawnsPerFrame);

        var renegadeTable = Se2DefinitionHelper.TryGetDef<NPCSpawnTableDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RenegadeColourVariants);
        var renegadeFemaleTable = Se2DefinitionHelper.TryGetDef<NPCSpawnTableDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RenegadeFemaleColourVariants);
        var fallbackMalePrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RenegadeMalePrefab);
        var fallbackFemalePrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RenegadeFemalePrefab);
        var riflePrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleServerPrefab);
        var btDef = Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PatrolAndRestBt);

        if ((renegadeTable is null && renegadeFemaleTable is null && fallbackMalePrefab is null && fallbackFemalePrefab is null) ||
            riflePrefab is null || btDef is null)
        {
            _spawnQueue.Clear();
            return;
        }

        var perceptionSession = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
        var spawnedThisTick = 0;

        while (spawnedThisTick < maxPerFrame && _spawnQueue.Count > 0 && _pluginSpawnedNpcs.Count < cap)
        {
            var item = _spawnQueue[0];
            _spawnQueue.RemoveAt(0);

            var transform = item.ExplicitTransform
                ?? Se2DefinitionHelper.ComputeRelativeTransform(player, item.ForwardOffset, item.RightOffset, item.HeightOffset);
            var spawnInZeroG = Se2DefinitionHelper.IsZeroOrMicroGravity(serverSession, transform.Position);

            PrefabDefinition? resolvedPrefab = item.NpcPrefab;
            if (resolvedPrefab is null)
            {
                var jetpackShare = Math.Clamp(_profile.Npc.JetpackRatioPercent.Resolve(rng), 0.0, 100.0);
                if (spawnInZeroG || (jetpackShare > 0.0 && (rng.NextDouble() * 100.0) < jetpackShare))
                {
                    var boatmanShare = Math.Clamp(_profile.Npc.BoatmanRatioPercent.Resolve(rng), 0.0, 100.0);
                    var preferBoatman = boatmanShare > 0.0 && (rng.NextDouble() * 100.0) < boatmanShare;
                    resolvedPrefab = PickNativeJetpackPrefab(dm, rng, preferBoatman);
                }
            }

            var preferFemale = rng.NextDouble() < 0.50;
            var npcPrefab = resolvedPrefab
                ?? (preferFemale
                    ? (renegadeFemaleTable?.Pick(rng) ?? fallbackFemalePrefab ?? renegadeTable?.Pick(rng) ?? fallbackMalePrefab!)
                    : (renegadeTable?.Pick(rng) ?? fallbackMalePrefab ?? renegadeFemaleTable?.Pick(rng) ?? fallbackFemalePrefab!));
            var weaponPrefab = item.WeaponPrefab ?? riflePrefab;
            var tree = ResolveDefaultTreeForPrefab(dm, npcPrefab, item.BehaviorTree) ?? btDef;

            var spawned = spawner.SpawnNPC(npcPrefab, in transform, hostile: true, tree, item.DebugName, weaponPrefab);
            if (spawned.Character is { } ch)
            {
                Se2DefinitionHelper.SuppressFtueBarkOnNpc(ch);
                _pluginSpawnedNpcs.Add(new TrackedPluginSpawn(spawned, ch, item.Category));
                if (item.IsCustomBossManaged)
                {
                    _customBossNpcs.Add(ch);
                    _configuredNpcs.Add(ch);
                }
                else if (ConfigureSingleNpc(
                             ch,
                             Se2DefinitionHelper.FindComponentOnEntity<NPCComponent>(ch),
                             perceptionSession,
                             serverSession,
                             rng,
                             item.OverrideGhostSniperRole))
                {
                    _configuredNpcs.Add(ch);
                }

                if (item.InitialThreatPosition.HasValue)
                {
                    var threatPos = item.InitialThreatPosition.Value;
                    var threatDur = item.InitialThreatDurationSeconds;
                    Se2DefinitionHelper.TryWriteInitialThreat(ch, serverSession, threatPos, threatDur);
                    _pendingInitialThreats.Add((ch, threatPos, threatDur, DateTime.UtcNow.AddSeconds(2.0)));
                }

                try
                {
                    item.OnSpawned?.Invoke(ch);
                }
                catch (Exception ex)
                {
                    BridgeDiagnosticsLogger.Warn("NpcDefinitionPatcher", $"OnSpawned callback failed for '{item.DebugName}'.", ex);
                }

                spawnedThisTick++;
            }
        }
    }

    private void RefreshPendingInitialThreats(Session serverSession)
    {
        if (_pendingInitialThreats.Count == 0) return;

        var now = DateTime.UtcNow;
        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
        for (var i = _pendingInitialThreats.Count - 1; i >= 0; i--)
        {
            var (npc, threatPos, threatDur, expiresAt) = _pendingInitialThreats[i];
            if (now >= expiresAt || !Se2DefinitionHelper.IsEntityActive(npc))
            {
                _pendingInitialThreats.RemoveAt(i);
                continue;
            }

            var pState = perception?.GetPerceptionState(npc);
            if (pState?.PrimaryThreat is not null)
            {
                _pendingInitialThreats.RemoveAt(i);
                continue;
            }

            Se2DefinitionHelper.TryWriteInitialThreat(npc, serverSession, threatPos, threatDur);
        }
    }

    private int EvictQueuedByCategory(PluginSpawnCategory category, int maxToRemove)
    {
        var removed = 0;
        for (var i = _spawnQueue.Count - 1; i >= 0 && removed < maxToRemove; i--)
        {
            if (_spawnQueue[i].Category == category)
            {
                _spawnQueue.RemoveAt(i);
                removed++;
            }
        }

        return removed;
    }

    private int EvictLiveAmbientNpcs(Session? serverSession, int maxToRemove, bool allowEvictWaves)
    {
        if (maxToRemove <= 0 || _pluginSpawnedNpcs.Count == 0) return 0;

        var server = serverSession ?? Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());
        var spawner = server is not null
            ? Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(server)
            : null;
        if (spawner is null) return 0;

        var removed = 0;
        for (var i = 0; i < _pluginSpawnedNpcs.Count && removed < maxToRemove;)
        {
            var entry = _pluginSpawnedNpcs[i];
            var canEvict = entry.Category == PluginSpawnCategory.ExtraEncounter ||
                           (allowEvictWaves && entry.Category != PluginSpawnCategory.Boss && entry.Category != PluginSpawnCategory.BossEscort);
            if (!canEvict)
            {
                i++;
                continue;
            }

            DespawnTrackedEntry(spawner, entry);
            _pluginSpawnedNpcs.RemoveAt(i);
            removed++;
        }

        return removed;
    }

        private void DespawnTrackedEntry(NPCSpawnerSessionComponent? spawner, TrackedPluginSpawn entry)
    {
        try
        {
            ReleaseZeroGravityAirHold(entry.Character);
            _virtualHp.UnregisterNpc(entry.Character);
            _configuredNpcs.Remove(entry.Character);
            _customBossNpcs.Remove(entry.Character);
            _baselineEntityPerception.Remove(entry.Character);
            _temporaryPerceptionOverrides.Remove(entry.Character);

            if (ReferenceEquals(_activeSaboteurNpc, entry.Character))
            {
                _activeSaboteurNpc = null;
            }

            if (spawner is not null && Se2DefinitionHelper.IsEntityActive(entry.Character))
            {
                var spawnedRef = entry.Spawned;
                spawner.DespawnNPC(in spawnedRef);
            }
        }
        catch
        {
        }
    }

    private void RefreshEffectiveEntityPerception(Entity entity, PerceptionSessionComponent perceptionSession)
    {
        if (!Se2DefinitionHelper.IsEntityActive(entity)) return;
        var percState = perceptionSession.GetPerceptionState(entity);
        if (percState is null) return;

        var dm = Singleton<DefinitionManager>.Instance;
        var npcComp = Se2DefinitionHelper.FindComponentOnEntity<NPCComponent>(entity);
        var sharedPerc = Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PerceptionProfile);
        var jetPerc = Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.JetpackPerceptionProfile);
        var isJetpack = Se2DefinitionHelper.IsJetpackNpc(dm, entity);
        var defaultPerc = isJetpack ? (jetPerc ?? sharedPerc) : sharedPerc;

        var hasBaseline = _baselineEntityPerception.TryGetValue(entity, out var baseline);
        var baseProfile = hasBaseline ? baseline.Profile : (npcComp?.Definition?.Perception ?? defaultPerc ?? percState.Profile);
        if (baseProfile is null) return;

        if (!_temporaryPerceptionOverrides.TryGetValue(entity, out var overrides) || overrides.Count == 0)
        {
            percState.Profile = baseProfile;
            return;
        }

        TrackEntityPerceptionOrigin(entity, percState.Profile ?? npcComp?.Definition?.Perception ?? defaultPerc ?? baseProfile);
        var cloned = BridgeReflectionHelpers.CloneViaMemberwise(baseProfile);
        var minVision = cloned.VisionMaxDistance;
        var minHearing = cloned.HearingMaxDistance;

        foreach (var (_, (v, h)) in overrides)
        {
            if (v.HasValue) minVision = Math.Min(minVision, v.Value);
            if (h.HasValue) minHearing = Math.Min(minHearing, h.Value);
        }

        BridgeReflectionHelpers.SetMemberValue(cloned, nameof(PerceptionProfileDefinition.VisionMaxDistance), Math.Max(0.1f, minVision));
        BridgeReflectionHelpers.SetMemberValue(cloned, nameof(PerceptionProfileDefinition.HearingMaxDistance), Math.Max(0.1f, minHearing));
        ClearPerceptionCosines(cloned);
        percState.Profile = cloned;
    }

    private static bool NullableFloatEquals(float? a, float? b) =>
        (!a.HasValue && !b.HasValue) || (a.HasValue && b.HasValue && Math.Abs(a.Value - b.Value) < 0.01f);

    private void EnforceAutoDespawnDistance(Session serverSession, Se2WorldContextScanner.PlayerContextInfo player)
    {
        if (!player.PlayerPosition.HasValue || _pluginSpawnedNpcs.Count == 0) return;

        var maxDist = Math.Clamp(
            _profile.Safety.AutoDespawnDistanceMeters,
            BridgeProtocolConstants.MinAutoDespawnDistanceMeters,
            BridgeProtocolConstants.MaxAutoDespawnDistanceMeters);
        var playerPos = player.PlayerPosition.Value;
        var spawner = Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(serverSession);

        for (var i = _pluginSpawnedNpcs.Count - 1; i >= 0; i--)
        {
            var entry = _pluginSpawnedNpcs[i];
            if (!Se2DefinitionHelper.IsEntityActive(entry.Character) ||
                !Se2WorldContextScanner.TryReadWorldTransform(entry.Character, out var wt))
            {
                continue;
            }

            var dist = Se2DefinitionHelper.DistanceBetween(playerPos, wt.Position);
            if (dist > maxDist)
            {
                DespawnTrackedEntry(spawner, entry);
                _pluginSpawnedNpcs.RemoveAt(i);
            }
        }
    }

    private void PruneDeadPluginSpawns()
    {
        for (var i = _pluginSpawnedNpcs.Count - 1; i >= 0; i--)
        {
            var entry = _pluginSpawnedNpcs[i];
            if (!Se2DefinitionHelper.IsEntityActive(entry.Character))
            {
                _zeroGravityManeuvers.Remove(entry.Character);
                _customBossNpcs.Remove(entry.Character);
                _baselineEntityPerception.Remove(entry.Character);
                _temporaryPerceptionOverrides.Remove(entry.Character);
                _pluginSpawnedNpcs.RemoveAt(i);
                continue;
            }

            var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(entry.Character);
            if (life is not null && !life.IsAlive)
            {
                ReleaseZeroGravityAirHold(entry.Character);
                _virtualHp.UnregisterNpc(entry.Character);
                _configuredNpcs.Remove(entry.Character);
                _customBossNpcs.Remove(entry.Character);
                _baselineEntityPerception.Remove(entry.Character);
                _temporaryPerceptionOverrides.Remove(entry.Character);
                _pluginSpawnedNpcs.RemoveAt(i);
            }
        }
    }

    private static IEnumerable<BehaviorTreeNodeObjectBuilder> EnumerateBtNodes(
        BehaviorTreeNodeObjectBuilder root,
        HashSet<BehaviorTreeNodeObjectBuilder> visited)
    {
        var stack = new Stack<BehaviorTreeNodeObjectBuilder>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!visited.Add(current)) continue;
            yield return current;

            if (current is BehaviorTreeBranchNodeObjectBuilder branch && branch.Children is not null)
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

    private static void RebuildSpawnTableSampler(NPCSpawnTableDefinition table)
    {
        var items = new List<(float Probability, PrefabDefinition Prefab)>();
        foreach (var cand in table.Candidates)
        {
            if (cand.Prefab is not null && cand.Probability > 0f)
            {
                items.Add((cand.Probability, cand.Prefab));
            }
        }

        if (items.Count > 0)
        {
            var sampler = new DiscreteSampler<PrefabDefinition>(items);
            BridgeReflectionHelpers.SetMemberValue(table, nameof(NPCSpawnTableDefinition.Sampler), sampler);
        }
    }

    private static void ClearPerceptionCosines(PerceptionProfileDefinition percDef)
    {
        CosPrimaryFovField?.SetValue(percDef, null);
        CosSecondaryFovField?.SetValue(percDef, null);
    }

    private static void RefreshSleepTriggers(Session? serverSession)
    {
        var server = serverSession ?? Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());
        var sleepComp = server is not null
            ? Se2WorldContextScanner.TryFindComponent<AISleepSessionComponent>(server)
            : null;
        if (sleepComp is null || ControlByIdentityField is null || UpdatePlayerTriggerMethod is null) return;

        if (ControlByIdentityField.GetValue(sleepComp) is not IDictionary controls) return;
        foreach (var val in controls.Values)
        {
            if (val is not null)
            {
                try
                {
                    UpdatePlayerTriggerMethod.Invoke(sleepComp, [val]);
                }
                catch
                {
                }
            }
        }
    }

    private static void ReloadLiveBehaviorTrees(Session? serverSession)
    {
        // Retail Steam SE2 builds omit DefinitionHotReloadManagerComponent; calling ReloadTrees() without it
        // returns -1 after logging a Warning that triggers Keen's DiagnosticReporter on game exit.
        if (Keen.VRage.Core.EngineComponents.EngineComponent.TryGet<Keen.VRage.Core.EngineComponents.DefinitionHotReloadManagerComponent>() is null)
        {
            return;
        }

        var server = serverSession ?? Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());
        var btSession = server is not null
            ? Se2WorldContextScanner.TryFindComponent<BehaviorTreeSessionComponent>(server)
            : null;
        try
        {
            btSession?.ReloadTrees();
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("NpcDefinitionPatcher", "BehaviorTreeSessionComponent.ReloadTrees failed.", ex);
        }
    }

    private static void ConfigureNpcGrenadeLoadout(
        Entity npcEntity,
        bool isJetpack,
        DefinitionManager dm,
        GrenadeSettings grenades,
        Random rng)
    {
        if (isJetpack)
        {
            return;
        }

        if (grenades.EnableNpcGrenades)
        {
            var maxCount = Math.Clamp(grenades.MaxGrenadesPerNpc, 1, 20);
            var desired = Math.Min(maxCount, Math.Max(1, rng.Next(1, Math.Min(maxCount, 4) + 1)));
            var useFlash = grenades.EnableNpcNativeFlashbangs &&
                           (rng.NextDouble() * 100.0) < Math.Clamp(grenades.NpcNativeFlashbangSharePercent, 0.0, 100.0);
            if (useFlash)
            {
                Se2DefinitionHelper.TrySetInventoryItemCount(npcEntity, dm, Se2DefinitionHelper.VanillaGuids.FlashGrenadeItemDef, desired);
            }
            else
            {
                Se2DefinitionHelper.TrySetInventoryItemCount(npcEntity, dm, Se2DefinitionHelper.VanillaGuids.FragGrenadeItemDef, desired);
            }
        }
        else if (grenades.StripVanillaNpcGrenadesWhenDisabled)
        {
            Se2DefinitionHelper.TrySetInventoryItemCount(npcEntity, dm, Se2DefinitionHelper.VanillaGuids.FragGrenadeItemDef, 0);
            Se2DefinitionHelper.TrySetInventoryItemCount(npcEntity, dm, Se2DefinitionHelper.VanillaGuids.FlashGrenadeItemDef, 0);
        }
    }

    private void PruneDeadGhostSnipers()
    {
        if (_activeGhostSnipers.Count == 0) return;
        _activeGhostSnipers.RemoveWhere(static e =>
        {
            if (!Se2DefinitionHelper.IsEntityActive(e)) return true;
            var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(e);
            return life is not null && !life.IsAlive;
        });
    }

    /// <summary>
    /// Enforces semi-automatic 3-shot sniper rifle pacing (<c>shoot -&gt; 1.65s pause -&gt; shoot -&gt; 1.65s pause -&gt; shoot -&gt; 1.65s pause -&gt; reload</c>)
    /// on the 1–2 active Ghost Snipers and actively repositions them to hold the player inside their <c>72–120 m</c> sniper range.
    /// </summary>
    private void MaintainGhostSnipersWeaponAndStandoff(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player)
    {
        PruneDeadGhostSnipers();
        if (_activeGhostSnipers.Count == 0) return;

        var dm = Singleton<DefinitionManager>.Instance;
        var hasPlayerPos = player.PlayerPosition.HasValue;
        var playerPos = hasPlayerPos ? player.PlayerPosition!.Value : Vector3D.Zero;
        var desiredMaxRange = Math.Clamp(_profile.Npc.GhostSnipers.EngagementRangeMeters.RepresentativeValue - 8.0, 95.0, 130.0);
        const double minStandoffRange = 72.0;

        foreach (var sniper in _activeGhostSnipers)
        {
            if (dm is not null)
            {
                ApplySemiAutoSniperWeaponCadence(sniper, dm);
            }

            if (!hasPlayerPos || !Se2WorldContextScanner.TryReadWorldTransform(sniper, out var sniperWt))
            {
                continue;
            }

            // In zero-gravity space, MaintainZeroGravityJetpackCombatMobility drives 3D jetpack standoff maneuvering.
            if (Se2DefinitionHelper.IsZeroOrMicroGravity(serverSession, sniperWt.Position, sniper))
            {
                continue;
            }

            var aiMove = Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(sniper);
            if (aiMove is null) continue;

            var delta = sniperWt.Position - playerPos;
            var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, sniperWt.Position, player);
            var horizontal = delta - (localUp * Vector3D.Dot(delta, localUp));
            var dist = horizontal.Length();
            if (dist < 1.0)
            {
                (horizontal, _) = Se2DefinitionHelper.BuildTangentFrame(localUp, player.CameraForward);
                dist = 1.0;
            }
            else
            {
                horizontal /= dist;
            }

            if (dist < minStandoffRange)
            {
                // Player closed inside sniper minimum range -> sprint back to ~88 m overwatch standoff.
                var retreatPos = playerPos + (horizontal * 88.0);
                if (Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, retreatPos, sniperWt.Position, localUp, 65.0, out var snapped))
                {
                    retreatPos = snapped;
                }

                Se2DefinitionHelper.TryMoveNpcTo(aiMove, retreatPos, true, true, MoveSpeed.Sprint, 0f, 3.5f);
            }
            else if (dist > desiredMaxRange)
            {
                // Player moved beyond sniper engagement envelope -> advance back into ~98 m sniper range.
                var advancePos = playerPos + (horizontal * 98.0);
                if (Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, advancePos, sniperWt.Position, localUp, 65.0, out var snapped))
                {
                    advancePos = snapped;
                }

                Se2DefinitionHelper.TryMoveNpcTo(aiMove, advancePos, true, true, MoveSpeed.Sprint, 0f, 4.0f);
            }
        }
    }

    /// <summary>
    /// Keeps paratroopers and jetpack combatants actively strafing, flanking, and orbiting in 3D when fighting in
    /// zero/micro gravity (<c>|g| &lt; 0.5 m/s^2</c>). Keen's <c>JetpackAlertStateSubtree</c> relies on
    /// <c>GenerateSearchPoint</c> and <c>FindVantagePoint</c>, which fail when no walkable ground exists in open space
    /// and fall through to stationary ground combat (shooting while motionless). Driving <see cref="AIMovementComponent.HoldInAir"/>
    /// engages 3D jetpack propulsion and <c>360 deg/s</c> target facing without requiring a voxel navmesh.
    /// </summary>
    private void MaintainZeroGravityJetpackCombatMobility(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (_zeroGravityManeuvers.Count > 0)
        {
            List<Entity>? stale = null;
            foreach (var tracked in _zeroGravityManeuvers.Keys)
            {
                if (!Se2DefinitionHelper.IsEntityActive(tracked))
                {
                    stale ??= new List<Entity>();
                    stale.Add(tracked);
                }
            }

            if (stale is not null)
            {
                foreach (var dead in stale)
                {
                    _zeroGravityManeuvers.Remove(dead);
                }
            }
        }

        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        if (identities is null) return;

        var hostiles = Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities);
        if (hostiles.Count == 0) return;

        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
        var serverPlayerChar = player.PlayerPosition.HasValue
            ? Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition)
            : null;
        var referenceUp = Se2DefinitionHelper.ResolveLocalUp(player);
        var (frameFwd, frameRight) = Se2DefinitionHelper.BuildTangentFrame(referenceUp, player.CameraForward);
        var now = DateTime.UtcNow;

        foreach (var life in hostiles)
        {
            var entity = life.Entity;
            if (entity is null ||
                !Se2DefinitionHelper.IsEntityActive(entity) ||
                Se2DefinitionHelper.IsNpcRagdolledOrMalfunctioning(entity))
            {
                continue;
            }

            if (Se2DefinitionHelper.FindComponentOnEntity<SeatableComponent>(entity)?.CurrentSeat is not null)
            {
                ReleaseZeroGravityAirHold(entity);
                continue;
            }

            if (_weaponSuppressionReasons.TryGetValue(entity, out var supReasons) &&
                supReasons.Contains("paratrooper-descent"))
            {
                continue;
            }

            var aiMove = Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(entity);
            if (aiMove is null || (aiMove.Capabilities & AIMovementType.Flight) == 0)
            {
                continue;
            }

            if (!Se2WorldContextScanner.TryReadWorldTransform(entity, out var npcWt))
            {
                continue;
            }

            var inZeroG = Se2DefinitionHelper.IsZeroOrMicroGravity(serverSession, npcWt.Position, entity);
            if (!inZeroG)
            {
                ReleaseZeroGravityAirHold(entity);
                continue;
            }

            Entity? targetEntity = null;
            Vector3D targetPos;
            var pState = perception?.GetPerceptionState(entity);
            if (pState?.PrimaryThreat is { Entity: { } primaryThreatEntity } &&
                Se2DefinitionHelper.IsEntityActive(primaryThreatEntity) &&
                Se2WorldContextScanner.TryReadWorldTransform(primaryThreatEntity, out var threatWt))
            {
                targetEntity = primaryThreatEntity;
                targetPos = threatWt.Position;
            }
            else if (player.PlayerPosition.HasValue &&
                     Se2DefinitionHelper.DistanceBetween(npcWt.Position, player.PlayerPosition.Value) <= 190.0)
            {
                targetEntity = serverPlayerChar;
                targetPos = player.PlayerPosition.Value;
            }
            else
            {
                continue;
            }

            var isSniper = _activeGhostSnipers.Contains(entity);
            var minStandoff = isSniper ? 72.0 : 15.0;
            var maxStandoff = isSniper ? 98.0 : 32.0;

            var hasState = _zeroGravityManeuvers.TryGetValue(entity, out var state);
            var stalledAgainstObstacle = false;
            if (hasState &&
                (now - state.WaypointIssuedAtUtc).TotalSeconds >= 1.4 &&
                Se2DefinitionHelper.DistanceBetween(npcWt.Position, state.Waypoint) > 4.0)
            {
                var charPhys = Se2DefinitionHelper.FindComponentOnEntity<CharacterPhysicsComponent>(entity);
                RigidBodyComponent? rbComp = charPhys ?? Se2DefinitionHelper.FindComponentOnEntity<RigidBodyComponent>(entity);
                if (rbComp is not null &&
                    rbComp.Data.TryGet<RigidBodyData>(out var rbData) &&
                    rbData.LinearVelocity.LengthSquared() < 0.35f)
                {
                    stalledAgainstObstacle = true;
                }
            }

            var waypointDistToTarget = hasState
                ? Se2DefinitionHelper.DistanceBetween(state.Waypoint, targetPos)
                : 0.0;
            var needNewWaypoint = !hasState ||
                                  stalledAgainstObstacle ||
                                  now >= state.NextRepositionAtUtc ||
                                  Se2DefinitionHelper.DistanceBetween(npcWt.Position, state.Waypoint) <= 3.4 ||
                                  waypointDistToTarget < (minStandoff - 4.0) ||
                                  waypointDistToTarget > (maxStandoff + 10.0);

            if (needNewWaypoint)
            {
                var rel = npcWt.Position - targetPos;
                var curFwd = Vector3D.Dot(rel, frameFwd);
                var curRight = Vector3D.Dot(rel, frameRight);

                double orbitDir;
                if (!hasState)
                {
                    orbitDir = rng.NextDouble() < 0.5 ? -1.0 : 1.0;
                }
                else if (stalledAgainstObstacle || rng.NextDouble() < 0.25)
                {
                    orbitDir = -state.OrbitDirection;
                }
                else
                {
                    orbitDir = state.OrbitDirection;
                }

                var angleStep = 0.55 + (rng.NextDouble() * 0.65);
                var preferredStandoff = minStandoff + (rng.NextDouble() * (maxStandoff - minStandoff));
                var elevationOffset = (rng.NextDouble() - 0.42) * 18.0;

                var nextOffset = CombatDirectorMath.ComputeZeroGravityOrbitOffset(
                    curFwd,
                    curRight,
                    orbitDir,
                    angleStep,
                    preferredStandoff,
                    minStandoff,
                    maxStandoff,
                    elevationOffset);

                var nextWaypoint = targetPos +
                                   (frameFwd * nextOffset.ForwardMeters) +
                                   (frameRight * nextOffset.RightMeters) +
                                   (referenceUp * nextOffset.UpMeters);
                var holdSeconds = 2.8 + (rng.NextDouble() * 2.4);
                state = new ZeroGravityManeuverState(nextWaypoint, now, now.AddSeconds(holdSeconds), orbitDir);
                _zeroGravityManeuvers[entity] = state;
            }

            try
            {
                _ = aiMove.HoldInAir(state.Waypoint, targetEntity!, targetPos);
            }
            catch
            {
            }
        }
    }

    private void ReleaseZeroGravityAirHold(Entity? entity)
    {
        if (entity is null || !_zeroGravityManeuvers.Remove(entity))
        {
            return;
        }

        if (!Se2DefinitionHelper.IsEntityActive(entity))
        {
            return;
        }

        try
        {
            Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(entity)?.ReleaseAirHold();
        }
        catch
        {
        }
    }

    private void ReleaseAllZeroGravityAirHolds()
    {
        if (_zeroGravityManeuvers.Count == 0)
        {
            return;
        }

        foreach (var entity in _zeroGravityManeuvers.Keys)
        {
            if (!Se2DefinitionHelper.IsEntityActive(entity))
            {
                continue;
            }

            try
            {
                Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(entity)?.ReleaseAirHold();
            }
            catch
            {
            }
        }

        _zeroGravityManeuvers.Clear();
    }

    private void ApplySemiAutoSniperWeaponCadence(Entity sniperEntity, DefinitionManager dm)
    {
        try
        {
            var tools = Se2DefinitionHelper.FindComponentOnEntity<ToolsComponent>(sniperEntity);
            var currentTool = tools?.CurrentTool;
            if (!Se2DefinitionHelper.IsEntityActive(currentTool))
            {
                return;
            }

            var weapon = Se2DefinitionHelper.FindComponentOnEntity<ProjectileWeaponBaseComponent>(currentTool!);
            if (weapon is null)
            {
                return;
            }

            if (_weaponSuppressionReasons.TryGetValue(sniperEntity, out var activeReasons) && activeReasons.Count > 0)
            {
                return;
            }

            // Configure sniper cadence and tight dispersion strictly through ProjectileWeaponData — never clone GunToolDefinition
            // or set HasUnlimitedAmmo = false on NPC GunToolComponents (prevents OnBeforeRemovedFromScene KeyNotFoundException/NRE).
            if (weapon.Data.TryGet<ProjectileWeaponBaseComponent.ProjectileWeaponData>(out var wData))
            {
                if (!_modifiedNpcWeaponData.ContainsKey(currentTool!))
                {
                    _modifiedNpcWeaponData[currentTool!] = (wData.MinSpreadAngle, wData.MaxSpreadAngle, wData.CooldownTime);
                }

                if (wData.CooldownTime < GhostSniperShotCooldown ||
                    Math.Abs(wData.MinSpreadAngle - 0.0055f) > 0.0001f ||
                    Math.Abs(wData.MaxSpreadAngle - 0.012f) > 0.0001f)
                {
                    wData.CooldownTime = GhostSniperShotCooldown;
                    wData.MinSpreadAngle = 0.0055f;
                    wData.MaxSpreadAngle = 0.012f;
                    weapon.Data.Set(wData);
                }
            }

            _ = dm;
        }
        catch
        {
        }
    }

    private static float ComputeHostileTrooperMinSpread(float accMult) =>
        Math.Clamp(0.052f / MathF.Sqrt(Math.Max(0.35f, accMult)), 0.026f, 0.14f);

    private static float ComputeHostileTrooperMaxSpread(float accMult) =>
        Math.Clamp(0.118f / MathF.Sqrt(Math.Max(0.35f, accMult)), 0.055f, 0.24f);

    private void ApplyHostileTrooperRifleDispersion(Entity npcEntity, DefinitionManager dm, float accMult)
    {
        try
        {
            var tools = Se2DefinitionHelper.FindComponentOnEntity<ToolsComponent>(npcEntity);
            var currentTool = tools?.CurrentTool;
            if (!Se2DefinitionHelper.IsEntityActive(currentTool))
            {
                return;
            }

            var weapon = Se2DefinitionHelper.FindComponentOnEntity<ProjectileWeaponBaseComponent>(currentTool!);
            if (weapon is null) return;

            var sharedRifleDef = Se2DefinitionHelper.TryGetDef<GunToolDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleGunTool);
            var curDef = GunToolDefinitionField?.GetValue(weapon) as GunToolDefinition;
            if (curDef is null || (sharedRifleDef is not null && !ReferenceEquals(curDef, sharedRifleDef)))
            {
                return; // Not a standard Rifle (e.g. Saboteur RocketLauncher or equipped grenade).
            }

            var minSpread = ComputeHostileTrooperMinSpread(accMult);
            var maxSpread = ComputeHostileTrooperMaxSpread(accMult);

            if (!(_weaponSuppressionReasons.TryGetValue(npcEntity, out var activeReasons) && activeReasons.Count > 0) &&
                weapon.Data.TryGet<ProjectileWeaponBaseComponent.ProjectileWeaponData>(out var wData))
            {
                if (!_modifiedNpcWeaponData.ContainsKey(currentTool!))
                {
                    _modifiedNpcWeaponData[currentTool!] = (wData.MinSpreadAngle, wData.MaxSpreadAngle, wData.CooldownTime);
                }

                wData.MinSpreadAngle = minSpread;
                wData.MaxSpreadAngle = maxSpread;
                weapon.Data.Set(wData);
            }

            _rifleSpreadConfiguredNpcs.Add(npcEntity);
        }
        catch
        {
        }
    }

    private sealed record TrackedPluginSpawn(NPCSpawnerSessionComponent.SpawnedNPC Spawned, Entity Character, PluginSpawnCategory Category);

    private readonly record struct ZeroGravityManeuverState(
        Vector3D Waypoint,
        DateTime WaypointIssuedAtUtc,
        DateTime NextRepositionAtUtc,
        double OrbitDirection);

    private readonly record struct PendingSpawnItem(
        PluginSpawnCategory Category,
        WorldTransform? ExplicitTransform,
        double ForwardOffset,
        double RightOffset,
        double HeightOffset,
        PrefabDefinition? NpcPrefab,
        PrefabDefinition? WeaponPrefab,
        BehaviorTreeDefinition? BehaviorTree,
        string DebugName,
        Vector3D? InitialThreatPosition,
        double InitialThreatDurationSeconds,
        bool IsCustomBossManaged,
        bool? OverrideGhostSniperRole,
        Action<Entity>? OnSpawned);
}

internal enum PluginSpawnCategory
{
    ExtraEncounter = 0,
    Wave = 1,
    Ambush = 2,
    Paratrooper = 3,
    Boss = 4,
    BossEscort = 5
}

internal sealed record DirectedSpawnRequest(
    WorldTransform Transform,
    PluginSpawnCategory Category,
    string DebugName,
    PrefabDefinition? NpcPrefab = null,
    PrefabDefinition? WeaponPrefab = null,
    BehaviorTreeDefinition? BehaviorTree = null,
    Vector3D? InitialThreatPosition = null,
    double InitialThreatDurationSeconds = 90.0,
    bool IsCustomBossManaged = false,
    bool? OverrideGhostSniperRole = null,
    Action<Entity>? OnSpawned = null);
