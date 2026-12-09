namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.AI.Definitions;
using Keen.Game2.Simulation.GameSystems.AI.NPC;
using Keen.Game2.Simulation.GameSystems.AI.NPC.Dialog;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.AI.BehaviorTree.Components;
using Keen.VRage.AI.BehaviorTree.Definitions;
using Keen.VRage.AI.Perception;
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
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Implements Phase 3 "Protocol: RAMBO" boss encounters: spawns an armored Boatman boss with
/// dedicated <see cref="BossSettings.BossHealth"/> virtual HP, sight/accuracy/speed scaling,
/// Decision D4 <see cref="RamboWeaponMode"/> weapon handling (Rocket/Rifle hybrid, Heavy Rifle,
/// or Rocket Barrage), escort guards, automatic cooldown respawns, and <c>unleash-rambo</c>.
/// </summary>
internal sealed class BossController
{
    private static readonly Vector2 HumanSilhouette = new(0.6f, 1.8f);
    private const double InitialAutoBossDelaySeconds = 20.0;
    private const double AutoBossRespawnCooldownSeconds = 120.0;

    private static readonly FieldInfo? CosPrimaryFovField =
        typeof(PerceptionProfileDefinition).GetField("_cosPrimaryFOVHalf", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? CosSecondaryFovField =
        typeof(PerceptionProfileDefinition).GetField("_cosSecondaryFOVHalf", BindingFlags.NonPublic | BindingFlags.Instance);

    private readonly VanillaDefinitionSnapshotStore _snapshots;
    private readonly VirtualEffectiveHpController _virtualHp;
    private readonly NpcDefinitionPatcher _npcPatcher;

    private BossSettings _settings = new();
    private Entity? _bossEntity;
    private bool _bossSpawnQueued;
    private DateTime? _nextAutoBossAtUtc;

    // Pending / active per-boss configuration state (re-checked until components finish initializing).
    private RamboWeaponMode _activeWeaponMode = RamboWeaponMode.HeavyRifle;
    private float _activeDesiredHp = 3300f;
    private float _activeSightMeters = 120f;
    private float _activeAccuracyMult = 1.6f;
    private float _activeSpeedMult = 1.25f;
    private double _activeRocketCooldownSec = 3.8;
    private bool _hpApplied;
    private bool _perceptionApplied;
    private bool _targetingApplied;
    private bool _movementApplied;
    private bool _inventoryApplied;
    private bool _capturedBaseTargeting;
    private float _baseTargetingAccuracy;
    private float _baseTargetingMaxError;
    private bool _capturedBaseMovement;
    private float _baseWalkSpeed;
    private float _baseRunSpeed;
    private float _baseAccel;
    private float _baseDecel;
    private bool _hybridUseRockets = true;
    private DateTime _nextHybridSwapUtc = DateTime.MinValue;

    public BossController(
        VanillaDefinitionSnapshotStore snapshots,
        VirtualEffectiveHpController virtualHp,
        NpcDefinitionPatcher npcPatcher)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _virtualHp = virtualHp ?? throw new ArgumentNullException(nameof(virtualHp));
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
    }

    public bool IsBossAlive => IsBossEntityLiving(_bossEntity);

    public event Action<string>? BossCueRaised;

    public void Apply(BossSettings settings, Random rng)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;

        if (IsBossAlive)
        {
            // Refresh live boss parameters when profile tweaks arrive mid-fight.
            _activeWeaponMode = settings.WeaponMode;
            _activeDesiredHp = Math.Clamp((float)settings.BossHealth.Resolve(rng), 300f, 50000f);
            _activeSightMeters = Math.Clamp((float)settings.BossSightRangeMeters.Resolve(rng), 30f, 600f);
            _activeAccuracyMult = Math.Clamp((float)settings.BossAccuracyMultiplier.Resolve(rng), 0.25f, 3.0f);
            _activeSpeedMult = Math.Clamp((float)settings.BossSpeedMultiplier.Resolve(rng), 0.5f, 3.5f);
            _activeRocketCooldownSec = Math.Clamp(settings.RocketCooldownSeconds.Resolve(rng), 2.5, 15.0);
            _hpApplied = false;
            _perceptionApplied = false;
            _targetingApplied = false;
            _movementApplied = false;
        }

        if (!settings.Enabled)
        {
            _nextAutoBossAtUtc = null;
            return;
        }

        _nextAutoBossAtUtc ??= DateTime.UtcNow.AddSeconds(InitialAutoBossDelaySeconds);
    }

    public void ProcessRuntimeTick(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading) return;

        if (_bossEntity is not null && !IsBossEntityLiving(_bossEntity))
        {
            ClearActiveBossTracking();
            if (_settings.Enabled)
            {
                _nextAutoBossAtUtc = DateTime.UtcNow.AddSeconds(AutoBossRespawnCooldownSeconds);
            }
        }

        if (IsBossAlive)
        {
            if (_bossEntity is { } aliveBoss)
            {
                _npcPatcher.SetBackpackMalfunctionShield(aliveBoss, _settings.EnableJetpackBoss && _settings.DisableBackpackInstantMalfunction);
            }

            MaintainActiveBoss(serverSession, player);
            return;
        }

        if (!_settings.Enabled || _bossSpawnQueued || !player.PlayerPosition.HasValue)
        {
            return;
        }

        var now = DateTime.UtcNow;
        _nextAutoBossAtUtc ??= now.AddSeconds(InitialAutoBossDelaySeconds);
        if (now < _nextAutoBossAtUtc.Value)
        {
            return;
        }

        var (ok, _, _) = SpawnRamboInternal(
            serverSession,
            player,
            profile,
            overrideWeaponMode: null,
            overrideHealth: null,
            overrideEscorts: null,
            overrideSpawnDistanceMeters: null,
            rng);

        if (ok)
        {
            _nextAutoBossAtUtc = DateTime.UtcNow.AddSeconds(AutoBossRespawnCooldownSeconds);
        }
    }

    public (bool Ok, string Message, int EnqueuedCount) UnleashRamboNow(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        JsonElement? parameters,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot unleash Protocol: RAMBO — no active server session or player position.", 0);
        }

        var force = Se2DefinitionHelper.TryReadBool(parameters, "force") == true;
        if (!force && (IsBossAlive || _bossSpawnQueued))
        {
            return (true, "Protocol: RAMBO boss is already active in the sector.", 0);
        }

        if (force)
        {
            ClearActiveBossTracking();
        }

        var mode = Se2DefinitionHelper.TryReadEnum<RamboWeaponMode>(parameters, "weaponMode");
        var health = Se2DefinitionHelper.TryReadDouble(parameters, "health");
        var escorts = Se2DefinitionHelper.TryReadInt(parameters, "escorts")
                      ?? Se2DefinitionHelper.TryReadInt(parameters, "escortCount");
        var spawnDistance = Se2DefinitionHelper.TryReadDouble(parameters, "spawnDistanceMeters");

        var (ok, message, enqueued) = SpawnRamboInternal(
            serverSession,
            player,
            profile,
            mode,
            health,
            escorts,
            spawnDistance,
            rng);

        if (ok && _settings.Enabled)
        {
            _nextAutoBossAtUtc = DateTime.UtcNow.AddSeconds(AutoBossRespawnCooldownSeconds);
        }

        return (ok, message, enqueued);
    }

    public void ClearTrackedState()
    {
        ClearActiveBossTracking();
    }

    public void Reset()
    {
        ClearActiveBossTracking();
        _settings = new BossSettings();
        _nextAutoBossAtUtc = null;
    }

    private void ClearActiveBossTracking()
    {
        _bossEntity = null;
        _bossSpawnQueued = false;
        _hpApplied = false;
        _perceptionApplied = false;
        _targetingApplied = false;
        _movementApplied = false;
        _inventoryApplied = false;
        _capturedBaseTargeting = false;
        _capturedBaseMovement = false;
    }

    private (bool Ok, string Message, int EnqueuedCount) SpawnRamboInternal(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        RamboWeaponMode? overrideWeaponMode,
        double? overrideHealth,
        int? overrideEscorts,
        double? overrideSpawnDistanceMeters,
        Random rng)
    {
        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null)
        {
            return (false, "Cannot unleash Protocol: RAMBO — DefinitionManager unavailable.", 0);
        }

        var groundBossPrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.BoatmanMalePrefab) ??
                               Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RenegadeMalePrefab);
        var bossPrefab = _settings.EnableJetpackBoss
            ? (_npcPatcher.PickNativeJetpackPrefab(dm, rng, preferBoatman: true) ?? groundBossPrefab)
            : groundBossPrefab;
        var bossBt = _settings.EnableJetpackBoss
            ? (Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.JetpackPatrolAndRestBt)
               ?? Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.BoatmanPatrolAndRestBt)
               ?? Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PatrolAndRestBt))
            : (Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.BoatmanPatrolAndRestBt)
               ?? Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PatrolAndRestBt));
        var riflePrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleServerPrefab);
        var rocketPrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RocketLauncherServerPrefab);

        if (bossPrefab is null || riflePrefab is null || bossBt is null)
        {
            return (false, "Cannot unleash Protocol: RAMBO — required vanilla Boatman/weapon definitions not found.", 0);
        }

        var mode = overrideWeaponMode ?? _settings.WeaponMode;
        var allowRocketsNow = !_settings.RocketsOnlyAgainstShipsAndBases || IsPlayerInShipOrShelteredBase(serverSession, player);
        var initialWeapon = allowRocketsNow &&
                            mode is RamboWeaponMode.RocketBarrage or RamboWeaponMode.RocketAndRifleHybrid &&
                            rocketPrefab is not null
            ? rocketPrefab
            : riflePrefab;

        _activeWeaponMode = mode;
        _activeDesiredHp = Math.Clamp((float)(overrideHealth ?? _settings.BossHealth.Resolve(rng)), 300f, 50000f);
        _activeSightMeters = Math.Clamp((float)_settings.BossSightRangeMeters.Resolve(rng), 30f, 600f);
        _activeAccuracyMult = Math.Clamp((float)_settings.BossAccuracyMultiplier.Resolve(rng), 0.25f, 3.0f);
        _activeSpeedMult = Math.Clamp((float)_settings.BossSpeedMultiplier.Resolve(rng), 0.5f, 3.5f);
        _activeRocketCooldownSec = Math.Clamp(_settings.RocketCooldownSeconds.Resolve(rng), 2.5, 15.0);
        _hybridUseRockets = allowRocketsNow;
        _nextHybridSwapUtc = DateTime.UtcNow.AddSeconds(5.0);

        var cap = Math.Clamp(profile.Safety.MaxActivePluginNpcs, BridgeProtocolConstants.MinActiveNpcCap, BridgeProtocolConstants.MaxActiveNpcCap);
        var escortsCount = Math.Clamp(
            overrideEscorts ?? (int)Math.Round(_settings.EscortGuardCount.Resolve(rng), MidpointRounding.AwayFromZero),
            0,
            Math.Min(8, Math.Max(0, cap - 1)));

        var playerPos = player.PlayerPosition!.Value;
        var anchorUp = Se2DefinitionHelper.ResolveLocalUp(player);
        var (fwd, right) = Se2DefinitionHelper.BuildTangentFrame(anchorUp, player.CameraForward);
        var approachAngle = (rng.NextDouble() - 0.5) * 1.6; // Forward arc in front of player
        var spawnDist = overrideSpawnDistanceMeters.HasValue
            ? Math.Clamp(overrideSpawnDistanceMeters.Value + ((rng.NextDouble() - 0.5) * 8.0), 26.0, 140.0)
            : 46.0 + (rng.NextDouble() * 14.0);
        var bossOffX = Math.Cos(approachAngle) * spawnDist;
        var bossOffZ = Math.Sin(approachAngle) * spawnDist;

        var bossTransform = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
            serverSession,
            player,
            playerPos,
            playerPos,
            bossOffX,
            bossOffZ,
            heightAboveSurface: 0.45);

        var requests = new List<DirectedSpawnRequest>(1 + escortsCount)
        {
            new(
                Transform: bossTransform,
                Category: PluginSpawnCategory.Boss,
                DebugName: "CD_RAMBO_Boss",
                NpcPrefab: bossPrefab,
                WeaponPrefab: initialWeapon,
                BehaviorTree: bossBt,
                InitialThreatPosition: playerPos,
                InitialThreatDurationSeconds: 8.0,
                IsCustomBossManaged: true,
                OnSpawned: entity => OnBossSpawned(entity, serverSession, player))
        };

        var jetpackEscortShare = Math.Clamp(_settings.JetpackEscortSharePercent, 0.0, 100.0);
        var jetpackEscortBt = Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.JetpackPatrolAndRestBt);
        var boatmanRatio = Math.Clamp(profile.Npc.BoatmanRatioPercent.Resolve(rng), 0.0, 100.0);

        var flankSign = 1.0;
        for (var i = 0; i < escortsCount; i++)
        {
            var ring = 1 + (i / 2);
            var sideOffset = flankSign * (4.0 * ring + rng.NextDouble() * 2.5);
            flankSign *= -1.0;
            var depthOffset = (rng.NextDouble() - 0.5) * 4.0;
            var escortPos = bossTransform.Position + right * sideOffset + fwd * depthOffset;

            var escortUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, escortPos, player);
            var groundPos = Se2DefinitionHelper.TrySnapToPlanetSurface(
                serverSession,
                escortPos,
                bossTransform.Position,
                escortUp,
                maxVerticalDeltaMeters: 80.0,
                out var snapped)
                ? snapped
                : escortPos;

            var useJetpackEscort = jetpackEscortBt is not null && (rng.NextDouble() * 100.0) < jetpackEscortShare;
            var preferBoatman = boatmanRatio >= 50.0 || (rng.NextDouble() * 100.0) < boatmanRatio;
            var escortPrefab = useJetpackEscort ? _npcPatcher.PickNativeJetpackPrefab(dm, rng, preferBoatman) : null;

            var escortTransform = Se2DefinitionHelper.CreateOrientedTransform(groundPos + escortUp * 0.4, playerPos, escortUp);
            requests.Add(new DirectedSpawnRequest(
                Transform: escortTransform,
                Category: PluginSpawnCategory.BossEscort,
                DebugName: escortPrefab is not null ? $"CD_RAMBO_JetEscort_{i + 1}" : $"CD_RAMBO_Escort_{i + 1}",
                NpcPrefab: escortPrefab,
                WeaponPrefab: riflePrefab,
                BehaviorTree: escortPrefab is not null ? jetpackEscortBt : null,
                InitialThreatPosition: playerPos));
        }

        _bossSpawnQueued = true;
        var enqueued = _npcPatcher.EnqueueDirectedSpawns(requests, serverSession, evictAmbientIfFull: true);
        if (enqueued <= 0)
        {
            _bossSpawnQueued = false;
            return (false, "Protocol: RAMBO spawn failed: active NPC cap reached.", 0);
        }

        _npcPatcher.TriggerImmediateDrain(serverSession, player, rng);
        return (
            true,
            $"Protocol: RAMBO unleashed [{mode}, {Math.Round(_activeDesiredHp)} HP] with {Math.Max(0, enqueued - 1)} escort(s).",
            enqueued);
    }

    private void OnBossSpawned(Entity entity, Session serverSession, Se2WorldContextScanner.PlayerContextInfo player)
    {
        _bossSpawnQueued = false;
        _bossEntity = entity;
        _hpApplied = false;
        _perceptionApplied = false;
        _targetingApplied = false;
        _movementApplied = false;
        _inventoryApplied = false;

        _npcPatcher.SetBackpackMalfunctionShield(entity, _settings.EnableJetpackBoss && _settings.DisableBackpackInstantMalfunction);
        MaintainActiveBoss(serverSession, player);
    }

    private void MaintainActiveBoss(Session serverSession, Se2WorldContextScanner.PlayerContextInfo player)
    {
        if (_bossEntity is null || !IsBossEntityLiving(_bossEntity)) return;

        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return;

        var boss = _bossEntity;

        if (!_hpApplied)
        {
            var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(boss);
            if (life is not null && life.IsAlive)
            {
                var baseMax = Math.Max(1f, life.MaxHealth);
                var mult = Math.Clamp(_activeDesiredHp / baseMax, 1f, 1000f);
                _hpApplied = _virtualHp.RegisterOrUpdateNpc(boss, mult);
            }
        }

        if (!_perceptionApplied)
        {
            var perceptionSession = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
            var percState = perceptionSession?.GetPerceptionState(boss);
            var sharedPerc = Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PerceptionProfile);
            var basePerc = percState?.Profile ?? sharedPerc;

            if (percState is not null && basePerc is not null)
            {
                _npcPatcher.TrackEntityPerceptionOrigin(boss, basePerc);
                var clone = BridgeReflectionHelpers.CloneViaMemberwise(basePerc);
                BridgeReflectionHelpers.SetMemberValue(clone, nameof(PerceptionProfileDefinition.VisionMaxDistance), _activeSightMeters);
                BridgeReflectionHelpers.SetMemberValue(clone, nameof(PerceptionProfileDefinition.HearingMaxDistance), Math.Max(_activeSightMeters, 180f));
                BridgeReflectionHelpers.SetMemberValue(clone, nameof(PerceptionProfileDefinition.PrimaryFOVDegrees), 220f);
                BridgeReflectionHelpers.SetMemberValue(clone, nameof(PerceptionProfileDefinition.SecondaryFOVDegrees), 360f);
                BridgeReflectionHelpers.SetMemberValue(clone, nameof(PerceptionProfileDefinition.RaycastInterval), 0.08f);
                CosPrimaryFovField?.SetValue(clone, null);
                CosSecondaryFovField?.SetValue(clone, null);

                percState.Profile = clone;
                _npcPatcher.RegisterCustomBossEntity(boss, clone, _activeSightMeters);
                _perceptionApplied = true;
            }
        }

        if (!_targetingApplied)
        {
            var npcComp = Se2DefinitionHelper.FindComponentOnEntity<NPCComponent>(boss);
            if (npcComp?.Definition is { } origNpcDef && origNpcDef.Targeting is { } origTargeting)
            {
                _npcPatcher.TrackNpcDefinitionOrigin(npcComp, origNpcDef);
                if (!_capturedBaseTargeting)
                {
                    _baseTargetingAccuracy = _snapshots.GetOriginalOrCurrent<float>(origTargeting, nameof(AITargetingDefinition.ShootingAccuracy));
                    _baseTargetingMaxError = _snapshots.GetOriginalOrCurrent<float>(origTargeting, nameof(AITargetingDefinition.MaxAimError));
                    _capturedBaseTargeting = true;
                }

                var origAcc = _baseTargetingAccuracy;
                var origMaxErr = _baseTargetingMaxError;

                var clonedNpc = BridgeReflectionHelpers.CloneViaMemberwise(origNpcDef);
                var clonedTargeting = BridgeReflectionHelpers.CloneViaMemberwise(origTargeting);

                var newAcc = Math.Clamp(origAcc * _activeAccuracyMult, 0.10f, 1.0f);
                var newMaxErr = Math.Clamp(origMaxErr / Math.Max(0.25f, _activeAccuracyMult), 0.01f, 0.65f);
                var aimScale = AITargetingDefinition.GetAimErrorScale(newAcc);
                var engageDist = Math.Min(_activeSightMeters, Math.Max(80f, _npcPatcher.CurrentRifleMaxRange));
                var prefHit = Math.Clamp(
                    AITargetingDefinition.EstimateHitChance(engageDist, HumanSilhouette, _npcPatcher.CurrentRifleMinDev, aimScale, newMaxErr),
                    0.0005f,
                    0.92f);
                var minOpen = Math.Clamp(prefHit * 0.25f, 0f, 0.50f);

                BridgeReflectionHelpers.SetMemberValue(clonedTargeting, nameof(AITargetingDefinition.ShootingAccuracy), newAcc);
                BridgeReflectionHelpers.SetMemberValue(clonedTargeting, nameof(AITargetingDefinition.MaxAimError), newMaxErr);
                BridgeReflectionHelpers.SetMemberValue(clonedTargeting, nameof(AITargetingDefinition.PreferredHitChance), prefHit);
                BridgeReflectionHelpers.SetMemberValue(clonedTargeting, nameof(AITargetingDefinition.MinOpenFireHitChance), minOpen);
                BridgeReflectionHelpers.SetMemberValue(clonedNpc, nameof(NPCDefinition.Targeting), clonedTargeting);
                BridgeReflectionHelpers.SetMemberValue(npcComp, nameof(NPCComponent.Definition), clonedNpc);
                _targetingApplied = true;
            }
        }

        if (!_movementApplied)
        {
            var moveComp = Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(boss);
            if (moveComp is not null)
            {
                _npcPatcher.TrackAiMovementOrigin(moveComp);
                if (!_capturedBaseMovement)
                {
                    _baseWalkSpeed = moveComp.WalkSpeedMultiplier;
                    _baseRunSpeed = moveComp.RunSpeedMultiplier;
                    _baseAccel = moveComp.Acceleration;
                    _baseDecel = moveComp.Deceleration;
                    _capturedBaseMovement = true;
                }

                var totalScale = Math.Clamp(_activeSpeedMult * _npcPatcher.SharedPlayerMoveScale, 0.35f, 4.0f);
                moveComp.WalkSpeedMultiplier = Math.Clamp(_baseWalkSpeed * totalScale, 0.35f, 4.0f);
                moveComp.RunSpeedMultiplier = Math.Clamp(_baseRunSpeed * totalScale, 0.35f, 4.0f);
                moveComp.Acceleration = Math.Clamp(_baseAccel * totalScale, 0.35f, 4.0f);
                moveComp.Deceleration = Math.Clamp(_baseDecel * totalScale, 0.35f, 4.0f);
                _movementApplied = true;
            }
        }

        if (!_inventoryApplied)
        {
            var inventories = Se2DefinitionHelper.FindAllComponentsOnEntity<InventoryComponent>(boss);
            if (inventories.Count > 0)
            {
                Se2DefinitionHelper.TryAddItemToCompatibleInventory(boss, dm, Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall, 3);
                Se2DefinitionHelper.TryAddItemToCompatibleInventory(boss, dm, Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank, 2);
                Se2DefinitionHelper.TryAddItemToCompatibleInventory(boss, dm, Se2DefinitionHelper.VanillaGuids.ConsumableSuitBattery, 2);
                Se2DefinitionHelper.TryAddItemToCompatibleInventory(boss, dm, Se2DefinitionHelper.VanillaGuids.RifleAmmoItem, 8);
                if (_activeWeaponMode is RamboWeaponMode.RocketAndRifleHybrid or RamboWeaponMode.RocketBarrage)
                {
                    Se2DefinitionHelper.TryAddItemToCompatibleInventory(boss, dm, Se2DefinitionHelper.VanillaGuids.RocketLauncherAmmoItem, 2);
                }

                if (_settings.DropBonusWeaponAndSuppliesOnDeath)
                {
                    Se2DefinitionHelper.TryAddItemToCompatibleInventory(boss, dm, Se2DefinitionHelper.VanillaGuids.RifleWeaponItem, 1);
                }

                _inventoryApplied = true;
            }
        }

        RefreshBossThreatTracking(boss, serverSession, player);
        MaintainBossWeapon(boss, dm, serverSession, player);
    }

    private void RefreshBossThreatTracking(
        Entity boss,
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player)
    {
        if (!player.PlayerPosition.HasValue || !Se2WorldContextScanner.TryReadWorldTransform(boss, out var bossWt))
        {
            return;
        }

        try
        {
            var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
            var percState = perception?.GetPerceptionState(boss);
            var btComp = Se2DefinitionHelper.FindComponentOnEntity<BehaviorTreeComponent>(boss);
            var bb = btComp?.EntityBlackboard;
            var dist = Se2DefinitionHelper.DistanceBetween(bossWt.Position, player.PlayerPosition.Value);

            if (dist <= _activeSightMeters * 1.35)
            {
                var elapsed = Se2DefinitionHelper.GetPerceptionElapsedTime(perception);
                var serverPlayerChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition);

                if (percState is not null)
                {
                    percState.HasAudioThreat = true;
                    percState.AudioThreatPosition = player.PlayerPosition.Value;
                    percState.AudioThreatExpireTime = elapsed + 4.0;
                }

                if (bb is not null)
                {
                    bb.Set(PerceptionBlackboardKeys.HasThreat, true);
                    bb.Set(PerceptionBlackboardKeys.ThreatPosition, player.PlayerPosition.Value);
                    if (serverPlayerChar is not null)
                    {
                        try
                        {
                            bb.Set(PerceptionBlackboardKeys.ThreatEntity, serverPlayerChar);
                        }
                        catch
                        {
                        }
                    }
                }
            }
            else if (dist > _activeSightMeters * 1.5 && percState?.PrimaryThreat is null)
            {
                if (percState is not null)
                {
                    percState.HasAudioThreat = false;
                }

                bb?.Set(PerceptionBlackboardKeys.HasThreat, false);
            }
        }
        catch
        {
        }
    }

    private bool IsPlayerInShipOrShelteredBase(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player)
    {
        if (player.PlayerPosition.HasValue)
        {
            var serverPlayerChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition);
            if (serverPlayerChar is not null)
            {
                var charPhys = Se2DefinitionHelper.FindComponentOnEntity<CharacterPhysicsComponent>(serverPlayerChar);
                if (charPhys is not null && charPhys.Data.TryGet<CharacterPhysicsState>(out var physState))
                {
                    if (physState.State == CharacterState.Floating)
                    {
                        return false;
                    }

                    if (!physState.Supported)
                    {
                        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, player.PlayerPosition.Value, player);
                        if (Se2DefinitionHelper.TrySnapToPlanetSurface(
                                serverSession,
                                player.PlayerPosition.Value,
                                player.PlayerPosition.Value,
                                localUp,
                                maxVerticalDeltaMeters: 150.0,
                                out var groundPos))
                        {
                            var agl = Vector3D.Dot(player.PlayerPosition.Value - groundPos, localUp);
                            if (agl > 2.5)
                            {
                                return false;
                            }
                        }
                    }
                }
            }
        }

        if (player.PilotedGrid is not null)
        {
            return true;
        }

        if (_npcPatcher.ResolvedBaseGrid is { } baseGrid &&
            baseGrid.IsOwnedByLocalPlayer &&
            (baseGrid.DistanceMeters ?? 999.0) <= 3.5)
        {
            return true;
        }

        return false;
    }

    private void MaintainBossWeapon(
        Entity boss,
        DefinitionManager dm,
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player)
    {
        var tools = Se2DefinitionHelper.FindComponentOnEntity<ToolsComponent>(boss);
        if (tools is null) return;

        var riflePrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleServerPrefab);
        var rocketPrefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RocketLauncherServerPrefab);

        PrefabDefinition? desiredPrefab;
        switch (_activeWeaponMode)
        {
            case RamboWeaponMode.HeavyRifle:
                desiredPrefab = riflePrefab;
                break;

            case RamboWeaponMode.RocketBarrage:
                desiredPrefab = rocketPrefab ?? riflePrefab;
                break;

            default:
                var now = DateTime.UtcNow;
                if (now >= _nextHybridSwapUtc)
                {
                    _hybridUseRockets = !_hybridUseRockets;
                    _nextHybridSwapUtc = now.AddSeconds(_hybridUseRockets ? 5.0 : 9.0);
                }

                desiredPrefab = (_hybridUseRockets ? rocketPrefab : riflePrefab) ?? riflePrefab;
                break;
        }

        if (_settings.RocketsOnlyAgainstShipsAndBases &&
            !IsPlayerInShipOrShelteredBase(serverSession, player) &&
            riflePrefab is not null)
        {
            desiredPrefab = riflePrefab;
        }

        if (desiredPrefab is not null && !tools.IsToolEquipped(desiredPrefab) && tools.CanEquipTool && !tools.IsEquipInProgress)
        {
            try
            {
                tools.EquipToolDirect(desiredPrefab);
                if (ReferenceEquals(desiredPrefab, rocketPrefab))
                {
                    BridgeDiagnosticsLogger.Info(
                        "Explosions",
                        $"BossRocket equipped on boss={boss.DebugName ?? Se2WorldContextScanner.TryReadEntityPackedId(boss, boss)} (mode={_activeWeaponMode}).");
                    BossCueRaised?.Invoke("RocketsInbound");
                }
            }
            catch
            {
            }
        }

        var currentTool = tools.CurrentTool;
        if (!Se2DefinitionHelper.IsEntityActive(currentTool)) return;

        var weapon = Se2DefinitionHelper.FindComponentOnEntity<ProjectileWeaponBaseComponent>(currentTool!);
        if (weapon is null || !weapon.Data.TryGet<ProjectileWeaponBaseComponent.ProjectileWeaponData>(out var wData))
        {
            return;
        }

        if (rocketPrefab is not null && tools.IsToolEquipped(rocketPrefab))
        {
            // Enforce single-shot 1-round clip + cooldown so vanilla 800 RPM rocket launcher never spams.
            wData.HasUnlimitedAmmo = false;
            wData.Ammo = Math.Min(wData.Ammo, 1);
            wData.CooldownTime = TimeSpan.FromSeconds(Math.Clamp(_activeRocketCooldownSec, 2.5, 15.0));
            wData.MinSpreadAngle = 0.012f;
            wData.MaxSpreadAngle = 0.035f;
            weapon.Data.Set(wData);

            TopUpRocketReserveIfLow(boss, dm);
        }
        else if (riflePrefab is not null && tools.IsToolEquipped(riflePrefab))
        {
            // Per-entity Heavy Rifle LMG tuning (100-round drum, 85 ms cadence, tighter spread) without touching global Rifle_GunToolDefinition.
            wData.HasUnlimitedAmmo = true;
            wData.Ammo = Math.Max(wData.Ammo, 100);
            wData.CooldownTime = TimeSpan.FromMilliseconds(85);
            wData.MinSpreadAngle = Math.Min(wData.MinSpreadAngle, 0.014f);
            wData.MaxSpreadAngle = Math.Min(wData.MaxSpreadAngle, 0.028f);
            weapon.Data.Set(wData);
        }
    }

    private static void TopUpRocketReserveIfLow(Entity npc, DefinitionManager dm)
    {
        var rocketAmmoDef = Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RocketLauncherAmmoItem);
        if (rocketAmmoDef is null) return;

        try
        {
            var total = FixedPoint.Zero;
            foreach (var inv in Se2DefinitionHelper.FindAllComponentsOnEntity<InventoryComponent>(npc))
            {
                total += inv.CountItem(rocketAmmoDef);
            }

            if (total < FixedPoint.MultiplySafe(FixedPoint.One, 2))
            {
                Se2DefinitionHelper.TryAddItemToCompatibleInventory(npc, new ItemStack(rocketAmmoDef, FixedPoint.One));
            }
        }
        catch
        {
        }
    }

    private static bool IsBossEntityLiving(Entity? entity)
    {
        if (!Se2DefinitionHelper.IsEntityActive(entity)) return false;
        var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(entity!);
        return life is null || life.IsAlive;
    }
}
