namespace SE2CombatDirectorBridge;

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Keen.Game2.Client.WorldObjects.Character;
using Keen.Game2.Client.WorldObjects.Tools;
using Keen.Game2.Client.WorldObjects.Weather;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.AI.NPC;
using Keen.Game2.Simulation.GameSystems.Encounters.Loot;
using Keen.Game2.Simulation.GameSystems.Explosions;
using Keen.Game2.Simulation.GameSystems.FloatingObjects;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.GameSystems.Weather;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Characters.Stats;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.AI.BehaviorTree.Definitions;
using Keen.VRage.AI.Perception;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Client.Effects.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Components;
using Keen.VRage.Physics.Data;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;

/// <summary>
/// Game-thread-only Phase 0 de-risking spike harness implementing executable probes for
/// <c>P0-1</c> through <c>P0-15</c>. Every vanilla definition mutation is snapshotted once
/// before mutating and restored on <see cref="ResetAllOnGameThread"/> or plugin unload.
/// </summary>
internal sealed class Phase0SpikeRunner
{
    private static readonly Guid RenegadeMalePrefabGuid = new("f3f9fff0-e60e-4f76-b4ac-03e8759493ec");
    private static readonly Guid RifleServerPrefabGuid = new("eb2e3c27-2542-4274-adfc-a1c82dab9b47");
    private static readonly Guid PatrolAndRestBtGuid = new("eed52698-0074-4aaa-85b9-399b84a44921");
    private static readonly Guid PerceptionProfileGuid = new("eef3712d-27f4-4422-8fdd-fda61122c53e");
    private static readonly Guid RenegadeTargetingGuid = new("f9116236-0c26-4a3f-8e55-9218859fa5b0");
    private static readonly Guid BoatmanTargetingGuid = new("8eca5cff-0381-4830-b91d-5ae89a8b684c");
    private static readonly Guid ProjectileRifleGuid = new("12953d5b-2c87-4f9b-8375-edbe4b25fbdb");
    private static readonly Guid RifleGunToolDefGuid = new("15598221-dc91-4fd4-9a16-9fb00c9bb90b");
    private static readonly Guid GunCameraAdsDefGuid = new("84f771be-af7e-4fcf-8502-0f62553afece");
    private static readonly Guid SocialIndicatorDefGuid = new("5017917f-78cb-4896-a3ac-0c3102680da5");
    private static readonly Guid NpcAmmoLootTierGuid = new("c0729674-361a-428a-ad9f-3f1a9cd1ec4a");
    private static readonly Guid ConsumableLootTierGuid = new("940393d9-de8c-4cbc-9296-5266dc640971");
    private static readonly Guid MedkitItemGuid = new("3042ad6b-e888-4ee0-9e04-bf7cf77afd4a");
    private static readonly Guid JetpackFuelItemGuid = new("e5554fdd-3bd3-4489-99a7-3fdbaeea3e8b");
    private static readonly Guid SmokeMediumEffectGuid = new("211a8659-ce9a-43df-acf0-b9b7f78cde1e");
    private static readonly Guid RainWeatherModifierGuid = new("95784259-6d27-4b55-bff4-b1e406ee5688");
    private static readonly Guid Warhead50ExplosionGuid = new("613fb81e-fe8d-40a7-9058-61c93c7cca4a");

    private readonly Dictionary<(object Target, string MemberName), object?> _snapshots = new();
    private readonly List<NPCSpawnerSessionComponent.SpawnedNPC> _spawnedNpcs = new();
    private readonly List<(ParticleEffectHandle Handle, DateTimeOffset ExpiresAtUtc)> _activeSmokeHandles = new();
    private readonly List<ParatrooperState> _activeParatroopers = new();
    private readonly List<VirtualHealthState> _virtualHealthNpcs = new();
    private bool _virtualHealthTickScheduled;
    private readonly Func<Action, bool> _tryEnqueueOnGameThread;
    private readonly Func<Action, TimeSpan, bool> _tryEnqueueOnGameThreadDelayed;

    internal int TrackedSpikeNpcCount => _spawnedNpcs.Count;

    internal int ActiveSmokeCount => _activeSmokeHandles.Count;

    public Phase0SpikeRunner(
        Func<Action, bool> tryEnqueueOnGameThread,
        Func<Action, TimeSpan, bool> tryEnqueueOnGameThreadDelayed)
    {
        _tryEnqueueOnGameThread = tryEnqueueOnGameThread;
        _tryEnqueueOnGameThreadDelayed = tryEnqueueOnGameThreadDelayed;
    }

    public object GetTelemetryOnGameThread()
    {
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var clientSession = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
        var serverSession = Se2WorldContextScanner.TryGetActiveServerSession(coreScene);
        var player = Se2WorldContextScanner.ResolvePlayerContext(coreScene, clientSession, serverSession);
        var dm = Singleton<DefinitionManager>.Instance;

        var spawner = Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(serverSession);
        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
        var floatingSpawner = Se2WorldContextScanner.TryFindComponent<FloatingObjectSpawnerSessionComponent>(serverSession);
        var explosions = Se2WorldContextScanner.TryFindComponent<ExplosionsServerSessionComponent>(serverSession);
        var particles = Se2WorldContextScanner.TryFindComponent<ParticleEffectsSessionComponent>(clientSession);
        var planetWeathers = Se2WorldContextScanner.FindAllComponents<PlanetWeatherComponent>(serverSession);

        var activeNpcs = CollectActiveNpcTelemetry(serverSession, perception, player.PlayerPosition);

        var perceptionDef = TryGetDef<PerceptionProfileDefinition>(dm, PerceptionProfileGuid);
        var rifleProj = TryGetDef<ProjectileDefinition>(dm, ProjectileRifleGuid);
        var rifleTool = TryGetDef<GunToolDefinition>(dm, RifleGunToolDefGuid);
        var renegadeTarget = TryGetDef<AITargetingDefinition>(dm, RenegadeTargetingGuid);

        return new
        {
            ok = true,
            inWorld = clientSession is not null || serverSession is not null,
            hasClientSession = clientSession is not null,
            hasServerSession = serverSession is not null,
            hasDefinitionManager = dm is not null,
            services = new
            {
                npcSpawner = spawner is not null,
                perception = perception is not null,
                ownership = ownership is not null,
                floatingObjectSpawner = floatingSpawner is not null,
                explosions = explosions is not null,
                particleEffects = particles is not null,
                planetWeatherCount = planetWeathers.Count
            },
            player = new
            {
                hasPosition = player.PlayerPosition.HasValue,
                x = player.PlayerPosition?.X,
                y = player.PlayerPosition?.Y,
                z = player.PlayerPosition?.Z,
                localOwnerId = player.LocalOwnerId
            },
            trackedSpikeNpcs = _spawnedNpcs.Count,
            activeSmokeEffects = _activeSmokeHandles.Count,
            activeParatroopers = _activeParatroopers.Count,
            mutatedFieldsSnapshotted = _snapshots.Count,
            currentDefs = new
            {
                visionMaxDistance = perceptionDef?.VisionMaxDistance,
                hearingMaxDistance = perceptionDef?.HearingMaxDistance,
                rifleProjectileRange = rifleProj?.Range,
                rifleMaxAdsDeviation = rifleTool?.MaxADSAngleDeviation,
                rifleMinDeviation = rifleTool?.MinAngleDeviation,
                renegadeMinOpenFireHitChance = renegadeTarget?.MinOpenFireHitChance,
                renegadePreferredHitChance = renegadeTarget?.PreferredHitChance,
                renegadeShootingAccuracy = renegadeTarget?.ShootingAccuracy
            },
            activeNpcs
        };
    }

    public object RunSpikeTestOnGameThread(string testId, JsonElement? args)
    {
        var normalized = testId.Trim().ToUpperInvariant();
        BridgeDiagnosticsLogger.Info("Phase0Spike", $"Executing spike test '{normalized}'.");

        try
        {
            return normalized switch
            {
                "P0-1" or "SPAWN-RENEGADE" => RunP0_1_SpawnRenegade(args),
                "P0-2" or "PERCEPTION-EDIT" => RunP0_2_EditPerception(args),
                "P0-3" or "PER-NPC-HEALTH" => RunP0_3_PerNpcHealth(args),
                "P0-4" or "SNIPER-RIFLE" => RunP0_4_SniperRifle(args),
                "P0-5" or "LOOT-EDIT" => RunP0_5_LootEdit(args),
                "P0-6" or "FLOATING-ITEM" => RunP0_6_FloatingItem(args),
                "P0-7" or "PARATROOPER" => RunP0_7_Paratrooper(args),
                "P0-8" or "OPEN-FIRE-PROBE" => RunP0_8_OpenFireProbe(),
                "P0-9" or "GRID-OWNERSHIP" => RunP0_9_GridOwnership(),
                "P0-10" or "SAVE-SAFETY" => RunP0_10_SaveSafety(args),
                "P0-11" or "RIFLE-RANGE-CHECK" => RunP0_11_RifleRangeCheck(),
                "P0-12" or "SIGHT-VS-ENGAGE" => RunP0_12_SightVsEngagement(args),
                "P0-13" or "SMOKE" => RunP0_13_SmokeParticle(args),
                "P0-14" or "WEATHER" => RunP0_14_WeatherRain(args),
                "P0-15" or "EXPLOSION" => RunP0_15_Explosion(args),
                "RESET" => ResetAllOnGameThread(),
                _ => new { ok = false, test = normalized, error = $"Unknown Phase 0 test '{testId}'. Valid tests: P0-1..P0-15, RESET." }
            };
        }
        catch (Exception ex)
        {
            var inner = ex is TargetInvocationException tie && tie.InnerException is not null ? tie.InnerException : ex;
            BridgeDiagnosticsLogger.Error("Phase0Spike", $"Spike test '{normalized}' threw {inner.GetType().Name}.", inner);
            return new { ok = false, test = normalized, error = $"{inner.GetType().Name}: {inner.Message}" };
        }
    }

    public object ResetAllOnGameThread()
    {
        var restoredFields = 0;
        var failedRestores = new List<string>();

        foreach (var ((target, memberName), originalValue) in _snapshots)
        {
            try
            {
                SetMemberValue(target, memberName, originalValue);
                restoredFields++;
            }
            catch (Exception ex)
            {
                failedRestores.Add($"{target.GetType().Name}.{memberName}: {ex.Message}");
            }
        }

        _snapshots.Clear();

        // Invalidate cached FOV cosines on PerceptionProfileDefinition and rebuild loot samplers
        var dm = Singleton<DefinitionManager>.Instance;
        if (TryGetDef<PerceptionProfileDefinition>(dm, PerceptionProfileGuid) is { } percDef)
        {
            ClearPerceptionCosineCache(percDef);
        }

        RebuildLootSampler(TryGetDef<LootTierDefinition>(dm, NpcAmmoLootTierGuid));
        RebuildLootSampler(TryGetDef<LootTierDefinition>(dm, ConsumableLootTierGuid));

        var despawnedNpcs = DespawnAllTrackedNpcs();
        var removedSmoke = ClearAllActiveSmoke();
        _activeParatroopers.Clear();
        _virtualHealthNpcs.Clear();
        _virtualHealthTickScheduled = false;

        BridgeDiagnosticsLogger.Info("Phase0Spike", $"Reset complete: restored {restoredFields} fields, despawned {despawnedNpcs} NPCs, removed {removedSmoke} smoke handles.");
        return new
        {
            ok = failedRestores.Count == 0,
            restoredFields,
            despawnedNpcs,
            removedSmoke,
            failedRestores
        };
    }

    private object RunP0_1_SpawnRenegade(JsonElement? args)
    {
        var (server, _, player, err) = ResolveSessionsAndPlayer();
        if (err is not null) return new { ok = false, test = "P0-1", error = err };

        var spawner = Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(server);
        if (spawner is null) return new { ok = false, test = "P0-1", error = "NPCSpawnerSessionComponent not found in GameServer session." };

        var dm = Singleton<DefinitionManager>.Instance;
        var npcPrefab = TryGetDef<PrefabDefinition>(dm, RenegadeMalePrefabGuid);
        var riflePrefab = TryGetDef<PrefabDefinition>(dm, RifleServerPrefabGuid);
        var btDef = TryGetDef<BehaviorTreeDefinition>(dm, PatrolAndRestBtGuid);
        if (npcPrefab is null || riflePrefab is null || btDef is null)
        {
            return new
            {
                ok = false,
                test = "P0-1",
                error = $"Missing vanilla definitions (npcPrefab={npcPrefab is not null}, rifle={riflePrefab is not null}, bt={btDef is not null})."
            };
        }

        var distance = ReadDouble(args, "distance", 22.0);
        var heightOffset = ReadDouble(args, "heightOffset", 1.0);
        var hostile = ReadBool(args, "hostile", true);

        var spawnTransform = ComputeOffsetTransform(player, distance, heightOffset);
        var spawned = spawner.SpawnNPC(npcPrefab, in spawnTransform, hostile, btDef, "P0_1_SpikeRenegade", riflePrefab);
        if (spawned.Character is null)
        {
            return new { ok = false, test = "P0-1", error = "NPCSpawnerSessionComponent.SpawnNPC returned null Character." };
        }

        _spawnedNpcs.Add(spawned);
        var life = FindComponentOnEntity<CharacterLifeComponent>(spawned.Character);
        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(server);
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(server);
        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(server);
        var npcOwner = ownership?.TryGetOwnerOf(spawned.Character);
        var isHostileNpc = identities?.IsHostileNPC(spawned.Character);
        var serverPlayerChar = FindServerPlayerCharacter(server, player.PlayerPosition);
        var playerOwner = serverPlayerChar is not null ? ownership?.TryGetOwnerOf(serverPlayerChar) : null;
        var relToPlayer = serverPlayerChar is not null ? spawner.GetRelationship(spawned.Character, serverPlayerChar).ToString() : "NoServerPlayerChar";
        var pState = perception?.GetPerceptionState(spawned.Character);

        return new
        {
            ok = true,
            test = "P0-1",
            entityId = Se2WorldContextScanner.TryReadEntityPackedId(spawned.Character, spawned.Character),
            spawnPosition = new { spawnTransform.Position.X, spawnTransform.Position.Y, spawnTransform.Position.Z },
            distanceFromPlayer = distance,
            requestedHostile = hostile,
            npcOwnerId = npcOwner?.ToString(),
            isHostileNpc,
            playerOwnerId = playerOwner?.ToString(),
            relationshipToPlayer = relToPlayer,
            perceptionRegistered = pState is not null,
            health = life?.Health,
            maxHealth = life?.MaxHealth,
            trackedCount = _spawnedNpcs.Count
        };
    }

    private object RunP0_2_EditPerception(JsonElement? args)
    {
        var dm = Singleton<DefinitionManager>.Instance;
        var percDef = TryGetDef<PerceptionProfileDefinition>(dm, PerceptionProfileGuid);
        if (percDef is null) return new { ok = false, test = "P0-2", error = "PerceptionProfileDefinition not found." };

        var newVision = (float)ReadDouble(args, "visionMaxDistance", 180.0);
        var beforeVision = percDef.VisionMaxDistance;

        SnapshotAndSet(percDef, nameof(PerceptionProfileDefinition.VisionMaxDistance), newVision);
        ClearPerceptionCosineCache(percDef);

        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var server = Se2WorldContextScanner.TryGetActiveServerSession(coreScene);
        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(server);
        float? observedLiveNpcVision = null;
        if (perception is not null && _spawnedNpcs.Count > 0 && _spawnedNpcs[^1].Character is { } npc)
        {
            var state = perception.GetPerceptionState(npc);
            observedLiveNpcVision = state?.Profile?.VisionMaxDistance;
        }

        return new
        {
            ok = Math.Abs(percDef.VisionMaxDistance - newVision) < 0.01f,
            test = "P0-2",
            beforeVision,
            afterVision = percDef.VisionMaxDistance,
            observedLiveNpcVision
        };
    }

    private object RunP0_3_PerNpcHealth(JsonElement? args)
    {
        var (server, _, player, err) = ResolveSessionsAndPlayer();
        if (err is not null) return new { ok = false, test = "P0-3", error = err };

        if (_spawnedNpcs.Count == 0)
        {
            RunP0_1_SpawnRenegade(args);
        }

        if (_spawnedNpcs.Count == 0 || _spawnedNpcs[^1].Character is null)
        {
            return new { ok = false, test = "P0-3", error = "No spawned NPC available to test per-NPC health." };
        }

        var targetNpc = _spawnedNpcs[^1].Character;
        var targetHp = Math.Max(1f, (float)ReadDouble(args, "health", 500.0));
        var life = FindComponentOnEntity<CharacterLifeComponent>(targetNpc);
        var stats = FindComponentOnEntity<StatCollectionComponent>(targetNpc);
        if (life is null || stats is null)
        {
            return new { ok = false, test = "P0-3", error = $"Missing CharacterLifeComponent ({life is not null}) or StatCollectionComponent ({stats is not null})." };
        }

        var beforeHealth = life.Health;
        var beforeMax = life.MaxHealth;

        // Use native registered vanilla StatDefinition with a game-thread Virtual Effective-HP controller.
        // Why: StatCollectionComponent.UpdateStatHandler is a [Clients] replicated RPC; replacing the StatDefinition
        // reference with an unregistered clone causes client replication to drop updates (frozen HUD bar + no client ragdoll).
        var lifeDefField = typeof(CharacterLifeComponent).GetField("_definition", BindingFlags.NonPublic | BindingFlags.Instance);
        var origLifeDef = lifeDefField?.GetValue(life) as CharacterLifeComponentDefinition;
        var origStatDef = origLifeDef?.HealthStat;
        if (origStatDef is null)
        {
            return new { ok = false, test = "P0-3", error = "CharacterLifeComponentDefinition.HealthStat is null." };
        }

        var baseMaxHp = Math.Max(1f, origStatDef.MaxValue);
        stats.TrySetValue(origStatDef, baseMaxHp, ignoreCreative: true);

        _virtualHealthNpcs.RemoveAll(x => ReferenceEquals(x.NpcEntity, targetNpc));
        var state = new VirtualHealthState(targetNpc, life, stats, origStatDef, baseMaxHp, targetHp, targetHp, life.Health);
        _virtualHealthNpcs.Add(state);
        EnsureVirtualHealthTickRunning();

        return new
        {
            ok = true,
            test = "P0-3",
            mode = "VirtualEffectiveHpNativeStat",
            beforeHealth,
            beforeMax,
            nativeHealth = life.Health,
            nativeMaxHealth = life.MaxHealth,
            virtualHealth = state.VirtualHp,
            virtualMaxHealth = state.EffectiveMaxHp,
            sharedVanillaStatMaxValue = origStatDef.MaxValue,
            saveSafeVanillaGuidPreserved = origStatDef.Guid
        };
    }

    private object RunP0_4_SniperRifle(JsonElement? args)
    {
        var dm = Singleton<DefinitionManager>.Instance;
        var proj = TryGetDef<ProjectileDefinition>(dm, ProjectileRifleGuid);
        var gun = TryGetDef<GunToolDefinition>(dm, RifleGunToolDefGuid);
        var hud = TryGetDef<CharacterSocialIndicatorComponentDefinition>(dm, SocialIndicatorDefGuid);
        var adsCam = TryGetDef<GunToolCameraADSDefinition>(dm, GunCameraAdsDefGuid);
        if (proj is null || gun is null)
        {
            return new { ok = false, test = "P0-4", error = $"Missing rifle defs (proj={proj is not null}, gun={gun is not null})." };
        }

        var newRange = (float)ReadDouble(args, "range", 250.0);
        var newAdsDev = (float)ReadDouble(args, "adsDeviation", 0.0025);
        var newMinDev = (float)ReadDouble(args, "minDeviation", 0.003);
        var newZoom = (float)Math.Max(1.0, ReadDouble(args, "scopeZoom", 4.0));

        var beforeRange = proj.Range;
        var beforeAds = gun.MaxADSAngleDeviation;
        var beforeMin = gun.MinAngleDeviation;
        var beforeHud = hud?.MaxDisplayDistance;
        var beforeZoom = adsCam?.FieldOfViewMultiplier;
        var beforeSens = adsCam?.ADSSensitivityMultiplier;

        SnapshotAndSet(proj, nameof(ProjectileDefinition.Range), newRange);
        SnapshotAndSet(gun, nameof(GunToolDefinition.MaxADSAngleDeviation), newAdsDev);
        SnapshotAndSet(gun, nameof(GunToolDefinition.MinAngleDeviation), newMinDev);
        if (hud is not null)
        {
            SnapshotAndSet(hud, nameof(CharacterSocialIndicatorComponentDefinition.MaxDisplayDistance), newRange);
        }

        if (adsCam is not null)
        {
            SnapshotMember(adsCam, nameof(GunToolCameraADSDefinition.FieldOfViewMultiplier));
            SnapshotMember(adsCam, nameof(GunToolCameraADSDefinition.ADSSensitivityMultiplier));
            var baseZoom = _snapshots[(adsCam, nameof(GunToolCameraADSDefinition.FieldOfViewMultiplier))] is float bz && bz > 0.1f ? bz : 1.5f;
            var baseSens = _snapshots[(adsCam, nameof(GunToolCameraADSDefinition.ADSSensitivityMultiplier))] is float bs && bs > 0.01f ? bs : 0.5f;
            var scaledSens = Math.Clamp(baseSens * (baseZoom / newZoom), 0.05f, 2.0f);
            SetMemberValue(adsCam, nameof(GunToolCameraADSDefinition.FieldOfViewMultiplier), newZoom);
            SetMemberValue(adsCam, nameof(GunToolCameraADSDefinition.ADSSensitivityMultiplier), scaledSens);
        }

        return new
        {
            ok = Math.Abs(proj.Range - newRange) < 0.01f,
            test = "P0-4",
            before = new { range = beforeRange, adsDev = beforeAds, minDev = beforeMin, hudDisplayDist = beforeHud, scopeZoom = beforeZoom, adsSens = beforeSens },
            after = new { range = proj.Range, adsDev = gun.MaxADSAngleDeviation, minDev = gun.MinAngleDeviation, hudDisplayDist = hud?.MaxDisplayDistance, scopeZoom = adsCam?.FieldOfViewMultiplier, adsSens = adsCam?.ADSSensitivityMultiplier },
            note = "Aim down sights (RMB) to verify scope zoom & fire at a target > 60 m."
        };
    }

    private object RunP0_5_LootEdit(JsonElement? args)
    {
        var dm = Singleton<DefinitionManager>.Instance;
        var ammoTier = TryGetDef<LootTierDefinition>(dm, NpcAmmoLootTierGuid);
        var consTier = TryGetDef<LootTierDefinition>(dm, ConsumableLootTierGuid);
        if (ammoTier is null || consTier is null)
        {
            return new { ok = false, test = "P0-5", error = $"Missing loot tiers (ammo={ammoTier is not null}, consumable={consTier is not null})." };
        }

        var beforeNoItemProb = consTier.NoItemProbability;
        var beforeMinPicks = consTier.MinItemPicks;
        var beforeMaxPicks = consTier.MaxItemPicks;

        SnapshotAndSet(consTier, nameof(LootTierDefinition.NoItemProbability), 0.0f);
        SnapshotAndSet(consTier, nameof(LootTierDefinition.MinItemPicks), 2);
        SnapshotAndSet(consTier, nameof(LootTierDefinition.MaxItemPicks), 3);

        // Ensure MinInStack >= 1 on every consumable entry so kills always drop actual items
        SnapshotMember(consTier, nameof(LootTierDefinition.Items));
        var updatedItems = consTier.Items.Select(item =>
        {
            var copy = item;
            if (copy.MinInStack < 1) copy.MinInStack = 1;
            if (copy.MaxInStack < 2) copy.MaxInStack = 2;
            return copy;
        }).ToImmutableArray();
        SetMemberValue(consTier, nameof(LootTierDefinition.Items), updatedItems);
        RebuildLootSampler(consTier);

        return new
        {
            ok = true,
            test = "P0-5",
            before = new { noItemProbability = beforeNoItemProb, minPicks = beforeMinPicks, maxPicks = beforeMaxPicks },
            after = new { noItemProbability = consTier.NoItemProbability, minPicks = consTier.MinItemPicks, maxPicks = consTier.MaxItemPicks, itemCount = consTier.Items.Length },
            note = "Spawn and kill a new Renegade (P0-1) then loot the body to verify guaranteed Medkit/Fuel/SuitBattery + Ammo."
        };
    }

    private object RunP0_6_FloatingItem(JsonElement? args)
    {
        var (server, _, player, err) = ResolveSessionsAndPlayer();
        if (err is not null) return new { ok = false, test = "P0-6", error = err };

        var spawner = Se2WorldContextScanner.TryFindComponent<FloatingObjectSpawnerSessionComponent>(server);
        if (spawner is null) return new { ok = false, test = "P0-6", error = "FloatingObjectSpawnerSessionComponent not found in GameServer session." };

        var dm = Singleton<DefinitionManager>.Instance;
        var useFuel = string.Equals(ReadString(args, "item", "medkit"), "fuel", StringComparison.OrdinalIgnoreCase);
        var itemDef = TryGetDef<ItemDefinition>(dm, useFuel ? JetpackFuelItemGuid : MedkitItemGuid);
        if (itemDef is null) return new { ok = false, test = "P0-6", error = "ItemDefinition not found in DefinitionManager." };

        var wt = ComputeOffsetTransform(player, distance: 3.0, heightOffset: 1.0);
        var parameters = new IFloatingObjectSpawner.Parameters
        {
            Stack = new ItemStack(itemDef, FixedPoint.One),
            Transform = wt,
            LinearVelocity = Vector3.Zero,
            AngularVelocity = Vector3.Zero
        };

        var spawned = spawner.SpawnItem(parameters);
        return new
        {
            ok = spawned is not null,
            test = "P0-6",
            item = useFuel ? "JetpackFuelTank" : "Medkit",
            entityId = spawned is not null ? Se2WorldContextScanner.TryReadEntityPackedId(spawned, spawned) : null,
            position = new { wt.Position.X, wt.Position.Y, wt.Position.Z }
        };
    }

    private object RunP0_7_Paratrooper(JsonElement? args)
    {
        var (server, _, player, err) = ResolveSessionsAndPlayer();
        if (err is not null) return new { ok = false, test = "P0-7", error = err };

        var spawner = Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(server);
        if (spawner is null) return new { ok = false, test = "P0-7", error = "NPCSpawnerSessionComponent not found." };

        var dm = Singleton<DefinitionManager>.Instance;
        var npcPrefab = TryGetDef<PrefabDefinition>(dm, RenegadeMalePrefabGuid);
        var riflePrefab = TryGetDef<PrefabDefinition>(dm, RifleServerPrefabGuid);
        var btDef = TryGetDef<BehaviorTreeDefinition>(dm, PatrolAndRestBtGuid);
        if (npcPrefab is null || riflePrefab is null || btDef is null)
        {
            return new { ok = false, test = "P0-7", error = "Missing vanilla NPC/Rifle/BT definitions." };
        }

        var distance = ReadDouble(args, "distance", 20.0);
        var dropHeight = ReadDouble(args, "dropHeight", 35.0);
        var wt = ComputeOffsetTransform(player, distance, dropHeight);
        var spawned = spawner.SpawnNPC(npcPrefab, in wt, hostile: true, btDef, "P0_7_Paratrooper", riflePrefab);
        if (spawned.Character is null)
        {
            return new { ok = false, test = "P0-7", error = "SpawnNPC returned null Character." };
        }

        _spawnedNpcs.Add(spawned);
        var targetGroundY = player.PlayerPosition!.Value.Y;
        var para = new ParatrooperState(spawned.Character, targetGroundY, DateTimeOffset.UtcNow.AddSeconds(20));
        _activeParatroopers.Add(para);
        ScheduleParatrooperTick();

        return new
        {
            ok = true,
            test = "P0-7",
            entityId = Se2WorldContextScanner.TryReadEntityPackedId(spawned.Character, spawned.Character),
            dropHeight,
            spawnPosition = new { wt.Position.X, wt.Position.Y, wt.Position.Z },
            note = "Descent velocity clamping active for up to 20 s. Observe whether the NPC lands alive and fights."
        };
    }

    private object RunP0_8_OpenFireProbe()
    {
        var (server, _, player, err) = ResolveSessionsAndPlayer();
        if (err is not null) return new { ok = false, test = "P0-8", error = err };

        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(server);
        var dm = Singleton<DefinitionManager>.Instance;
        var percDef = TryGetDef<PerceptionProfileDefinition>(dm, PerceptionProfileGuid);
        var rifleProj = TryGetDef<ProjectileDefinition>(dm, ProjectileRifleGuid);
        var rifleGun = TryGetDef<GunToolDefinition>(dm, RifleGunToolDefGuid);
        var renegadeTarget = TryGetDef<AITargetingDefinition>(dm, RenegadeTargetingGuid);
        var boatmanTarget = TryGetDef<AITargetingDefinition>(dm, BoatmanTargetingGuid);

        var npcs = CollectActiveNpcTelemetry(server, perception, player.PlayerPosition);

        // Compute theoretical hit-chance curve using Keen's own AITargetingDefinition.EstimateHitChance
        var silhouette = new Vector2(0.6f, 1.8f);
        var aimScale = renegadeTarget is not null ? AITargetingDefinition.GetAimErrorScale(renegadeTarget.ShootingAccuracy) : 1f;
        var maxAimErr = renegadeTarget?.MaxAimError ?? 0.34907f;
        var weaponDev = rifleGun?.MinAngleDeviation ?? 0.03094f;
        var hitChanceAt30 = AITargetingDefinition.EstimateHitChance(30, silhouette, weaponDev, aimScale, maxAimErr);
        var hitChanceAt60 = AITargetingDefinition.EstimateHitChance(60, silhouette, weaponDev, aimScale, maxAimErr);
        var hitChanceAt100 = AITargetingDefinition.EstimateHitChance(100, silhouette, weaponDev, aimScale, maxAimErr);

        return new
        {
            ok = true,
            test = "P0-8",
            perceptionConfig = new
            {
                visionMaxDistance = percDef?.VisionMaxDistance,
                hearingMaxDistance = percDef?.HearingMaxDistance,
                takingFireDecayTime = percDef?.TakingFireDecayTime,
                memoryRetentionTime = percDef?.MemoryRetentionTime
            },
            weaponConfig = new
            {
                projectileRange = rifleProj?.Range,
                adsDeviation = rifleGun?.MaxADSAngleDeviation,
                minDeviation = rifleGun?.MinAngleDeviation
            },
            targetingConfig = new
            {
                renegade = new { renegadeTarget?.ShootingAccuracy, renegadeTarget?.MinOpenFireHitChance, renegadeTarget?.PreferredHitChance, renegadeTarget?.MinEngagementRange },
                boatman = new { boatmanTarget?.ShootingAccuracy, boatmanTarget?.MinOpenFireHitChance, boatmanTarget?.PreferredHitChance, boatmanTarget?.MinEngagementRange }
            },
            estimatedHitChance = new { at30m = hitChanceAt30, at60m = hitChanceAt60, at100m = hitChanceAt100 },
            activeNpcs = npcs
        };
    }

    private object RunP0_9_GridOwnership()
    {
        var (server, client, player, err) = ResolveSessionsAndPlayer();
        if (err is not null) return new { ok = false, test = "P0-9", error = err };

        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(server);
        var grids = Se2WorldContextScanner.CollectWorldGridCandidates(coreScene, server ?? client, player.PlayerPosition, ownership, player.LocalOwnerId);

        var ownedStaticWithin300 = grids.FirstOrDefault(g => g.IsStatic && g.IsOwnedByLocalPlayer && g.DistanceMeters <= 300.0);
        var fallbackStatic50 = grids.FirstOrDefault(g => g.IsStatic && g.BlockCount >= 50 && g.DistanceMeters <= 300.0);

        return new
        {
            ok = ownership is not null,
            test = "P0-9",
            ownershipComponentFound = ownership is not null,
            localOwnerId = player.LocalOwnerId,
            totalGrids = grids.Count,
            resolvedBaseD9 = ownedStaticWithin300?.DisplayName ?? fallbackStatic50?.DisplayName ?? "(fallback: Player)",
            resolvedBaseReason = ownedStaticWithin300 is not null
                ? "Owned static grid <= 300 m"
                : fallbackStatic50 is not null
                    ? "Fallback: static grid >= 50 blocks"
                    : "Fallback: Player position",
            grids = grids.Take(15).Select(g => new
            {
                g.EntityId,
                g.DisplayName,
                g.BlockCount,
                g.IsStatic,
                g.MotionType,
                g.OwnerId,
                g.IsOwnedByLocalPlayer,
                distanceMeters = g.DistanceMeters.HasValue ? Math.Round(g.DistanceMeters.Value, 1) : (double?)null
            }).ToList()
        };
    }

    private object RunP0_10_SaveSafety(JsonElement? args)
    {
        var despawnNow = ReadBool(args, "despawn", false);
        var countBefore = _spawnedNpcs.Count;
        var despawned = despawnNow ? DespawnAllTrackedNpcs() : 0;

        return new
        {
            ok = true,
            test = "P0-10",
            trackedNpcsBefore = countBefore,
            despawnedNow = despawned,
            trackedNpcsAfter = _spawnedNpcs.Count,
            instructions = "Test A: spawn 1 NPC (P0-1), save world, exit SE2, relaunch WITHOUT -plugins, verify world loads cleanly. Test B: call P0-10 with {\"despawn\":true} to confirm clean removal."
        };
    }

    private object RunP0_11_RifleRangeCheck()
    {
        var dm = Singleton<DefinitionManager>.Instance;
        var proj = TryGetDef<ProjectileDefinition>(dm, ProjectileRifleGuid);
        var hud = TryGetDef<CharacterSocialIndicatorComponentDefinition>(dm, SocialIndicatorDefGuid);
        var (server, _, player, _) = ResolveSessionsAndPlayer();
        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(server);
        var npcs = CollectActiveNpcTelemetry(server, perception, player.PlayerPosition);

        return new
        {
            ok = proj is not null,
            test = "P0-11",
            projectileRifleRange = proj?.Range,
            hudHealthBarMaxDisplayDistance = hud?.MaxDisplayDistance,
            nearestNpcs = npcs.Take(10).ToList(),
            note = "Stand > 60 m (e.g. 65 m, 80 m, 100 m) from an NPC with Vanilla Range=60 and shoot; re-run P0-11 to inspect NPC HP before/after."
        };
    }

    private object RunP0_12_SightVsEngagement(JsonElement? args)
    {
        var dm = Singleton<DefinitionManager>.Instance;
        var percDef = TryGetDef<PerceptionProfileDefinition>(dm, PerceptionProfileGuid);
        var renegadeTarget = TryGetDef<AITargetingDefinition>(dm, RenegadeTargetingGuid);
        var rifleGun = TryGetDef<GunToolDefinition>(dm, RifleGunToolDefGuid);
        if (percDef is null || renegadeTarget is null)
        {
            return new { ok = false, test = "P0-12", error = "Missing PerceptionProfileDefinition or RenegadeNPC_AITargetingDefinition." };
        }

        var sightRange = (float)ReadDouble(args, "sightRange", 250.0);
        var engageRange = (float)ReadDouble(args, "engagementRange", 60.0);

        // Compute the hit-chance threshold corresponding to engageRange using Keen's own formula!
        var silhouette = new Vector2(0.6f, 1.8f);
        var aimScale = AITargetingDefinition.GetAimErrorScale(renegadeTarget.ShootingAccuracy);
        var weaponDev = rifleGun?.MinAngleDeviation ?? 0.03094f;
        var computedMinOpenFireChance = AITargetingDefinition.EstimateHitChance(
            engageRange,
            silhouette,
            weaponDev,
            aimScale,
            renegadeTarget.MaxAimError);

        SnapshotAndSet(percDef, nameof(PerceptionProfileDefinition.VisionMaxDistance), sightRange);
        ClearPerceptionCosineCache(percDef);
        SnapshotAndSet(renegadeTarget, nameof(AITargetingDefinition.MinOpenFireHitChance), computedMinOpenFireChance);
        SnapshotAndSet(renegadeTarget, nameof(AITargetingDefinition.PreferredHitChance), Math.Max(computedMinOpenFireChance * 1.15f, renegadeTarget.PreferredHitChance));

        var verifyEstimate = new NPCShotEstimate(silhouette, weaponDev, aimScale, renegadeTarget.MaxAimError, 300f);
        var solvedEngageDist = verifyEstimate.SolveEngagementRange(computedMinOpenFireChance, renegadeTarget.MinEngagementRange);

        return new
        {
            ok = true,
            test = "P0-12",
            sightRange = percDef.VisionMaxDistance,
            requestedEngagementRange = engageRange,
            computedMinOpenFireHitChance = computedMinOpenFireChance,
            solvedEngagementRangeMeters = solvedEngageDist,
            note = "Spawn a Renegade at ~120 m (P0-1 with distance=120) and observe whether it spots/advances immediately and only opens fire inside ~60 m."
        };
    }

    private object RunP0_13_SmokeParticle(JsonElement? args)
    {
        var (_, client, player, err) = ResolveSessionsAndPlayer();
        if (err is not null) return new { ok = false, test = "P0-13", error = err };

        var particles = Se2WorldContextScanner.TryFindComponent<ParticleEffectsSessionComponent>(client);
        if (particles is null) return new { ok = false, test = "P0-13", error = "ParticleEffectsSessionComponent not found in GameClient session." };

        var dm = Singleton<DefinitionManager>.Instance;
        var smokeDef = TryGetDef<ParticleEffectBaseDefinition>(dm, SmokeMediumEffectGuid);
        if (smokeDef is null) return new { ok = false, test = "P0-13", error = "SmokeMedium_V3_ParticleEffect definition not found." };

        var distance = ReadDouble(args, "distance", 12.0);
        var durationSeconds = ReadDouble(args, "durationSeconds", 15.0);
        var scale = (float)ReadDouble(args, "scale", 2.5);

        var wt = ComputeOffsetTransform(player, distance, 0.5);
        var userParams = new ParticleEffectUserParameters
        {
            ColorMultiplier = new ColorSRGB(1f, 1f, 1f, 1f),
            EmitterScaleMultiplier = scale,
            EmitterSizeMultiplier = scale,
            VelocityMultiplier = 1f,
            ParticleAspectRatio = 1f,
            SpreadsheetAnimationSpeedMultiplier = 1f
        };

        var handle = particles.TrySpawnEffect(
            worldTransform: wt,
            effectBaseDefinition: smokeDef,
            userParams: userParams,
            rootRenderParent: null!,
            budgetIndex: -1,
            entityType: default,
            debugTag: "P0_13_SmokeSpike",
            distanceCull: false,
            isPooled: false);

        if (handle is null)
        {
            return new { ok = false, test = "P0-13", error = "ParticleEffectsSessionComponent.TrySpawnEffect returned null handle." };
        }

        _activeSmokeHandles.Add((handle, DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(durationSeconds, 2.0, 120.0))));
        ScheduleSmokeCleanupTick();

        return new
        {
            ok = true,
            test = "P0-13",
            scale,
            durationSeconds,
            position = new { wt.Position.X, wt.Position.Y, wt.Position.Z },
            isActive = handle.IsActive
        };
    }

    private object RunP0_14_WeatherRain(JsonElement? args)
    {
        var (server, _, player, err) = ResolveSessionsAndPlayer();
        if (err is not null) return new { ok = false, test = "P0-14", error = err };

        var weathers = Se2WorldContextScanner.FindAllComponents<PlanetWeatherComponent>(server);
        if (weathers.Count == 0)
        {
            return new { ok = false, test = "P0-14", error = "No PlanetWeatherComponent found in active world (are you on a planet?)." };
        }

        var action = ReadString(args, "action", "spawn").ToLowerInvariant();
        var eventName = ReadString(args, "eventName", "Rain");
        var fogMultiplier = (float)ReadDouble(args, "fogMultiplier", 3.0);

        // Pick closest planet weather component to player
        PlanetWeatherComponent targetWeather = weathers[0];
        if (player.PlayerPosition.HasValue && weathers.Count > 1)
        {
            var bestDist = double.PositiveInfinity;
            foreach (var w in weathers)
            {
                if (w.Entity is not null && Se2WorldContextScanner.TryReadWorldTransform(w.Entity, out var pwt))
                {
                    var d = (pwt.Position - player.PlayerPosition.Value).Length();
                    if (d < bestDist)
                    {
                        bestDist = d;
                        targetWeather = w;
                    }
                }
            }
        }

        if (action == "clear")
        {
            targetWeather.OnClearAllWeatherEvents();
            return new { ok = true, test = "P0-14", action = "clear", planetWeatherCount = weathers.Count };
        }

        var dm = Singleton<DefinitionManager>.Instance;
        var rainMod = TryGetDef<WeatherModifierRenderComponentDefinition>(dm, RainWeatherModifierGuid);
        float? beforeFogDensity = null;
        float? afterFogDensity = null;
        if (rainMod?.FogModifier is { } fog)
        {
            SnapshotMember(rainMod, nameof(WeatherModifierRenderComponentDefinition.FogModifier));
            beforeFogDensity = fog.Density;
            fog.Density *= fogMultiplier;
            fog.InternalDensity *= fogMultiplier;
            SetMemberValue(rainMod, nameof(WeatherModifierRenderComponentDefinition.FogModifier), (FogModifier?)fog);
            afterFogDensity = rainMod.FogModifier?.Density;
        }

        targetWeather.Enabled = true;
        targetWeather.OnSpawnWeatherEvent(StringId.Get(eventName), player.PlayerPosition);

        return new
        {
            ok = true,
            test = "P0-14",
            action = "spawn",
            eventName,
            planetWeatherCount = weathers.Count,
            beforeFogDensity,
            afterFogDensity,
            note = "Call P0-14 with {\"action\":\"clear\"} to verify weather clears on command."
        };
    }

    private object RunP0_15_Explosion(JsonElement? args)
    {
        var (server, _, player, err) = ResolveSessionsAndPlayer();
        if (err is not null) return new { ok = false, test = "P0-15", error = err };

        var explosions = Se2WorldContextScanner.TryFindComponent<ExplosionsServerSessionComponent>(server);
        if (explosions is null) return new { ok = false, test = "P0-15", error = "ExplosionsServerSessionComponent not found." };

        var dm = Singleton<DefinitionManager>.Instance;
        var expDef = TryGetDef<ExplosionDefinition>(dm, Warhead50ExplosionGuid);
        if (expDef is null) return new { ok = false, test = "P0-15", error = "Warhead50_ExplosionDefinition not found." };

        var distance = ReadDouble(args, "distance", 18.0);
        var damageScalar = (float)ReadDouble(args, "damageScalar", 0.25);
        var radiusScalar = (float)ReadDouble(args, "radiusScalar", 0.35);

        var wt = ComputeOffsetTransform(player, distance, 0.75);
        var hit = new ExplosionHit(
            definition: expDef,
            center: wt.Position,
            fromProjectile: false,
            damageScalar: damageScalar,
            radiusScalar: radiusScalar,
            destroyInRange: false,
            normalDirection: Vector3.Up);

        _ = explosions.CreateExplosionAsync(hit, materialHit: null!, applyDamage: true, useExtendedLightRadius: false);

        return new
        {
            ok = true,
            test = "P0-15",
            center = new { wt.Position.X, wt.Position.Y, wt.Position.Z },
            effectiveRadius = hit.Radius,
            damageScalar,
            radiusScalar
        };
    }

    private List<object> CollectActiveNpcTelemetry(Session? serverSession, PerceptionSessionComponent? perception, Vector3D? playerPos)
    {
        var list = new List<(double SortDist, object Entry)>();
        if (serverSession is null) return new List<object>();

        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);

        foreach (var entity in Se2WorldContextScanner.SafeEnumerateEntities(serverSession.Entities))
        {
            AIControllerComponent? aiCtrl = null;
            CharacterLifeComponent? life = null;
            foreach (var comp in Se2WorldContextScanner.EnumerateEntityComponents(entity))
            {
                if (comp is AIControllerComponent ac) aiCtrl = ac;
                else if (comp is CharacterLifeComponent cl) life = cl;
            }

            if (aiCtrl is null && life is null) continue;

            // For AIController entities, inspect their ControlledEntity for health & position
            var body = aiCtrl?.ControlledEntity ?? entity;
            if (aiCtrl is null) continue; // only list AI-controlled NPCs here

            var bodyLife = FindComponentOnEntity<CharacterLifeComponent>(body);
            var hasWt = Se2WorldContextScanner.TryReadWorldTransform(body, out var wt);
            double? dist = hasWt && playerPos.HasValue ? (wt.Position - playerPos.Value).Length() : null;
            var pState = perception?.GetPerceptionState(entity) ?? perception?.GetPerceptionState(body);
            var vh = _virtualHealthNpcs.FirstOrDefault(x => ReferenceEquals(x.NpcEntity, body));
            var npcOwner = ownership?.TryGetOwnerOf(body);
            var isHostileNpc = identities?.IsHostileNPC(body);
            var perceivedTargets = pState?.Targets?
                .Select(t => new
                {
                    relationship = t.Relationship.ToString(),
                    isPlayer = t.IsPlayer,
                    isDead = t.IsDead,
                    hasLoS = t.HasLineOfSight,
                    inPrimaryFov = t.IsInPrimaryFOV,
                    level = t.Level.ToString(),
                    perceivedAmount = Math.Round(t.PerceivedAmount, 3)
                })
                .ToList();

            list.Add((dist ?? double.PositiveInfinity, new
            {
                controllerEntityId = Se2WorldContextScanner.TryReadEntityPackedId(entity, entity),
                bodyEntityId = Se2WorldContextScanner.TryReadEntityPackedId(body, body),
                ownerId = npcOwner?.ToString(),
                isHostileNpc,
                isAlive = bodyLife?.IsAlive,
                health = bodyLife?.Health,
                maxHealth = bodyLife?.MaxHealth,
                virtualHealth = vh?.VirtualHp,
                virtualMaxHealth = vh?.EffectiveMaxHp,
                distanceMeters = dist.HasValue ? Math.Round(dist.Value, 1) : (double?)null,
                alertness = pState?.Alertness.ToString(),
                alertnessLevel = pState?.AlertnessLevel,
                takingFire = pState?.TakingFire,
                audioAlertBoost = pState?.AudioAlertBoost,
                profileVisionMaxDistance = pState?.Profile?.VisionMaxDistance,
                perceivedTargets
            }));
        }

        list.Sort((a, b) => a.SortDist.CompareTo(b.SortDist));
        return list.Select(x => x.Entry).ToList();
    }

    private void ScheduleParatrooperTick()
    {
        if (_activeParatroopers.Count == 0) return;

        _tryEnqueueOnGameThreadDelayed(() =>
        {
            var now = DateTimeOffset.UtcNow;
            for (var i = _activeParatroopers.Count - 1; i >= 0; i--)
            {
                var p = _activeParatroopers[i];
                if (now >= p.ExpiresAtUtc)
                {
                    _activeParatroopers.RemoveAt(i);
                    continue;
                }

                if (!Se2WorldContextScanner.TryReadWorldTransform(p.NpcEntity, out var wt))
                {
                    _activeParatroopers.RemoveAt(i);
                    continue;
                }

                // Clamp downward velocity via RigidBodyData / WorldTransformComponent fallback
                var agl = wt.Position.Y - p.ReferenceGroundY;
                if (agl <= 1.5)
                {
                    _activeParatroopers.RemoveAt(i);
                    continue;
                }

                TryClampEntityFallSpeed(p.NpcEntity, agl <= 15.0 ? 2.5f : 6.0f);
            }

            if (_activeParatroopers.Count > 0)
            {
                ScheduleParatrooperTick();
            }
        }, TimeSpan.FromMilliseconds(33));
    }

    private static void TryClampEntityFallSpeed(Entity npcEntity, float maxDownwardSpeed)
    {
        try
        {
            var wtComp = FindComponentOnEntity<WorldTransformComponent>(npcEntity);
            if (wtComp is null) return;

            // Gentle kinematic step clamp if direct Havok linear velocity isn't exposed on RigidBodyComponent
            var phys = FindComponentOnEntity<CharacterPhysicsComponent>(npcEntity);
            if (phys is not null)
            {
                var velProp = phys.GetType().GetProperty("LinearVelocity", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (velProp is not null && velProp.CanRead && velProp.CanWrite && velProp.GetValue(phys) is Vector3 v)
                {
                    if (v.Y < -maxDownwardSpeed)
                    {
                        velProp.SetValue(phys, new Vector3(v.X, -maxDownwardSpeed, v.Z));
                    }
                }
            }
        }
        catch
        {
        }
    }

    private void ScheduleSmokeCleanupTick()
    {
        if (_activeSmokeHandles.Count == 0) return;

        _tryEnqueueOnGameThread(() =>
        {
            var now = DateTimeOffset.UtcNow;
            for (var i = _activeSmokeHandles.Count - 1; i >= 0; i--)
            {
                var (handle, expiresAt) = _activeSmokeHandles[i];
                if (now >= expiresAt)
                {
                    try
                    {
                        handle.StopEmitting(killParticles: false);
                        handle.DisposeAfterParticlesDie();
                    }
                    catch
                    {
                    }

                    _activeSmokeHandles.RemoveAt(i);
                }
            }

            if (_activeSmokeHandles.Count > 0)
            {
                ScheduleSmokeCleanupTick();
            }
        });
    }

    private int DespawnAllTrackedNpcs()
    {
        var count = 0;
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var server = Se2WorldContextScanner.TryGetActiveServerSession(coreScene);
        var spawner = Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(server);

        if (spawner is not null)
        {
            for (var i = _spawnedNpcs.Count - 1; i >= 0; i--)
            {
                try
                {
                    var entry = _spawnedNpcs[i];
                    spawner.DespawnNPC(in entry);
                    count++;
                }
                catch
                {
                }
            }
        }

        _spawnedNpcs.Clear();
        return count;
    }

    private int ClearAllActiveSmoke()
    {
        var count = 0;
        foreach (var (handle, _) in _activeSmokeHandles)
        {
            try
            {
                handle.StopEmitting(killParticles: true);
                handle.Dispose(removeFromPool: true);
                count++;
            }
            catch
            {
            }
        }

        _activeSmokeHandles.Clear();
        return count;
    }

    private (Session? Server, Session? Client, Se2WorldContextScanner.PlayerContextInfo Player, string? Error) ResolveSessionsAndPlayer()
    {
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var client = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
        var server = Se2WorldContextScanner.TryGetActiveServerSession(coreScene);
        if (server is null && client is null)
        {
            return (null, null, default!, "No active SE2 world session found. Load into a world first.");
        }

        var player = Se2WorldContextScanner.ResolvePlayerContext(coreScene, client, server);
        if (!player.PlayerPosition.HasValue)
        {
            return (server, client, player, "Could not resolve local player world position.");
        }

        return (server, client, player, null);
    }

    private static Entity? FindServerPlayerCharacter(Session? serverSession, Vector3D? playerPos)
    {
        if (serverSession is null || !playerPos.HasValue) return null;
        Entity? best = null;
        var bestDistSq = double.PositiveInfinity;
        foreach (var entity in Se2WorldContextScanner.SafeEnumerateEntities(serverSession.Entities))
        {
            var hasLife = false;
            var hasAi = false;
            foreach (var comp in Se2WorldContextScanner.EnumerateEntityComponents(entity))
            {
                if (comp is CharacterLifeComponent) hasLife = true;
                else if (comp is AIControllerComponent) hasAi = true;
            }

            if (!hasLife || hasAi) continue;
            if (!Se2WorldContextScanner.TryReadWorldTransform(entity, out var wt)) continue;
            var dSq = (wt.Position - playerPos.Value).LengthSquared();
            if (dSq < bestDistSq && dSq < 25.0)
            {
                bestDistSq = dSq;
                best = entity;
            }
        }

        return best;
    }

    private static WorldTransform ComputeOffsetTransform(Se2WorldContextScanner.PlayerContextInfo player, double distance, double heightOffset)
    {
        var basePos = player.PlayerPosition ?? Vector3D.Zero;
        var orient = Quaternion.Identity;
        var localUp = new Vector3D(0, 1, 0);
        if (player.CharacterEntity is not null && Se2WorldContextScanner.TryReadWorldTransform(player.CharacterEntity, out var bodyWt))
        {
            orient = bodyWt.Orientation;
            var up3 = Vector3.Transform(Vector3.Up, orient);
            var upD = new Vector3D(up3.X, up3.Y, up3.Z);
            if (upD.Normalize() > 1e-4)
            {
                localUp = upD;
            }
        }

        var fwd = player.CameraForward ?? new Vector3D(0, 0, -1);
        var tangent = fwd - localUp * Vector3D.Dot(fwd, localUp);
        if (tangent.Normalize() < 1e-4)
        {
            var fallback = Vector3.Transform(Vector3.Forward, orient);
            tangent = new Vector3D(fallback.X, fallback.Y, fallback.Z);
            tangent -= localUp * Vector3D.Dot(tangent, localUp);
            if (tangent.Normalize() < 1e-4) tangent = new Vector3D(0, 0, -1);
        }

        var pos = basePos + tangent * distance + localUp * heightOffset;
        return new WorldTransform(pos, orient);
    }

    private static T? TryGetDef<T>(DefinitionManager? dm, Guid guid) where T : Definition
    {
        if (dm is null) return null;
        try
        {
            return dm.TryGetDefinition<T>(guid, out var def) ? def : null;
        }
        catch
        {
            return null;
        }
    }

    private static T? FindComponentOnEntity<T>(Entity entity) where T : class
    {
        foreach (var comp in Se2WorldContextScanner.EnumerateEntityComponents(entity))
        {
            if (comp is T match) return match;
        }

        return null;
    }

    private void SnapshotMember(object target, string memberName)
    {
        var key = (target, memberName);
        if (_snapshots.ContainsKey(key)) return;
        _snapshots[key] = GetMemberValue(target, memberName);
    }

    private void SnapshotAndSet(object target, string memberName, object? newValue)
    {
        SnapshotMember(target, memberName);
        SetMemberValue(target, memberName, newValue);
    }

    private static object? GetMemberValue(object target, string memberName) =>
        BridgeReflectionHelpers.GetMemberValue(target, memberName);

    private static void SetMemberValue(object target, string memberName, object? value) =>
        BridgeReflectionHelpers.SetMemberValue(target, memberName, value);

    private static readonly MethodInfo MemberwiseCloneMethod =
        typeof(object).GetMethod("MemberwiseClone", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new MissingMethodException(typeof(object).FullName, "MemberwiseClone");

    private static T CloneViaMemberwise<T>(T source) where T : class
    {
        return (T)MemberwiseCloneMethod.Invoke(source, null)!;
    }

    private static void ClearPerceptionCosineCache(PerceptionProfileDefinition percDef)
    {
        var t = typeof(PerceptionProfileDefinition);
        t.GetField("_cosPrimaryFOVHalf", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(percDef, null);
        t.GetField("_cosSecondaryFOVHalf", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(percDef, null);
    }

    private static void RebuildLootSampler(LootTierDefinition? tier)
    {
        if (tier is null) return;
        try
        {
            var samplerProp = typeof(LootTierDefinition).GetProperty(nameof(LootTierDefinition.LootSampler), BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            var samplerType = samplerProp?.PropertyType;
            if (samplerType is null) return;

            var weights = tier.Items.Select(x => (double)Math.Max(0f, x.Probability)).ToArray();
            var ctor = samplerType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(c => c.GetParameters().Length == 2);
            if (ctor is not null)
            {
                var p0 = ctor.GetParameters()[0].ParameterType;
                if (p0.IsAssignableFrom(typeof(ImmutableArray<LootItemData>)) || p0.IsAssignableFrom(typeof(LootItemData[])))
                {
                    var itemsArg = p0.IsAssignableFrom(typeof(ImmutableArray<LootItemData>)) ? (object)tier.Items : tier.Items.ToArray();
                    var p1 = ctor.GetParameters()[1].ParameterType;
                    object weightsArg = p1 == typeof(float[]) ? weights.Select(w => (float)w).ToArray() : weights;
                    var sampler = ctor.Invoke([itemsArg, weightsArg]);
                    SetMemberValue(tier, nameof(LootTierDefinition.LootSampler), sampler);
                }
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Phase0Spike", "Could not rebuild LootTierDefinition.LootSampler (PostInit fallback).", ex);
        }
    }

    private static double ReadDouble(JsonElement? args, string key, double defaultValue)
    {
        if (args.HasValue && args.Value.ValueKind == JsonValueKind.Object &&
            args.Value.TryGetProperty(key, out var prop) && prop.TryGetDouble(out var val))
        {
            return val;
        }

        return defaultValue;
    }

    private static bool ReadBool(JsonElement? args, string key, bool defaultValue)
    {
        if (args.HasValue && args.Value.ValueKind == JsonValueKind.Object &&
            args.Value.TryGetProperty(key, out var prop))
        {
            if (prop.ValueKind == JsonValueKind.True) return true;
            if (prop.ValueKind == JsonValueKind.False) return false;
        }

        return defaultValue;
    }

    private static string ReadString(JsonElement? args, string key, string defaultValue)
    {
        if (args.HasValue && args.Value.ValueKind == JsonValueKind.Object &&
            args.Value.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            var s = prop.GetString();
            if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
        }

        return defaultValue;
    }

    private void EnsureVirtualHealthTickRunning()
    {
        if (_virtualHealthTickScheduled || _virtualHealthNpcs.Count == 0) return;
        _virtualHealthTickScheduled = true;

        _tryEnqueueOnGameThreadDelayed(() =>
        {
            _virtualHealthTickScheduled = false;
            for (var i = _virtualHealthNpcs.Count - 1; i >= 0; i--)
            {
                var vh = _virtualHealthNpcs[i];
                if (!vh.Life.IsAlive)
                {
                    vh.VirtualHp = 0f;
                    _virtualHealthNpcs.RemoveAt(i);
                    continue;
                }

                var currentHp = vh.Life.Health;
                var rawDelta = vh.LastSyncedHp - currentHp;
                if (rawDelta > 0.01f)
                {
                    vh.VirtualHp = Math.Max(0f, vh.VirtualHp - rawDelta);
                    float desiredHp;
                    if (vh.VirtualHp <= 0.01f)
                    {
                        desiredHp = 0f;
                    }
                    else if (vh.EffectiveMaxHp <= vh.BaseMaxHp)
                    {
                        desiredHp = (vh.VirtualHp / vh.EffectiveMaxHp) * vh.BaseMaxHp;
                    }
                    else
                    {
                        var safeFloor = Math.Min(vh.BaseMaxHp * 0.45f, 55f);
                        if (vh.VirtualHp > safeFloor)
                        {
                            var t = (vh.VirtualHp - safeFloor) / (vh.EffectiveMaxHp - safeFloor);
                            desiredHp = safeFloor + t * (vh.BaseMaxHp - safeFloor);
                        }
                        else
                        {
                            desiredHp = vh.VirtualHp;
                        }
                    }

                    vh.Stats.TrySetValue(vh.HealthStat, desiredHp, ignoreCreative: true);
                    vh.LastSyncedHp = vh.Life.Health;
                }
                else if (currentHp > vh.LastSyncedHp + 0.01f)
                {
                    vh.LastSyncedHp = currentHp;
                }
            }

            if (_virtualHealthNpcs.Count > 0)
            {
                EnsureVirtualHealthTickRunning();
            }
        }, TimeSpan.FromMilliseconds(33));
    }

    private sealed record ParatrooperState(Entity NpcEntity, double ReferenceGroundY, DateTimeOffset ExpiresAtUtc);

    private sealed class VirtualHealthState(
        Entity npcEntity,
        CharacterLifeComponent life,
        StatCollectionComponent stats,
        StatDefinition healthStat,
        float baseMaxHp,
        float effectiveMaxHp,
        float virtualHp,
        float lastSyncedHp)
    {
        public Entity NpcEntity { get; } = npcEntity;
        public CharacterLifeComponent Life { get; } = life;
        public StatCollectionComponent Stats { get; } = stats;
        public StatDefinition HealthStat { get; } = healthStat;
        public float BaseMaxHp { get; } = baseMaxHp;
        public float EffectiveMaxHp { get; } = effectiveMaxHp;
        public float VirtualHp { get; set; } = virtualHp;
        public float LastSyncedHp { get; set; } = lastSyncedHp;
    }
}
