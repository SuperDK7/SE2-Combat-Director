namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.AI.NPC;
using Keen.Game2.Simulation.GameSystems.FloatingObjects;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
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
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Campaign;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Serialization;

/// <summary>
/// Implements Phase 7 Bounty &amp; Nemesis Rival System and Spendable Requisition Support (Decision D7-6):
/// - Persists rivals, ranks, traits, Requisition Points, and Chronicles to
///   <c>%LocalAppData%\SE2 Combat Director\nemesis-roster.json</c> (zero world-save poisoning)
/// - Promotes/mints rivals when an elite/boss defeats the player or retreats in smoke below threshold HP
/// - Spawns active Nemesis or reloads surviving boss on demand, drops Legendary War-Chest loot on kill
/// - Spends Requisition Points for Allied Supply Drops, Orbital Smoke, Wingman Reinforcement, and Artillery
/// </summary>
internal sealed class NemesisAndRequisitionController
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly VirtualEffectiveHpController _virtualHp;
    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly SmokeAndWeatherDirector _smokeAndWeather;
    private readonly Func<Action, TimeSpan, bool> _tryEnqueueDelayed;

    private NemesisSystemSettings _settings = new();
    private NemesisRosterDocument _roster = new();
    private Entity? _activeNemesisEntity;
    private NemesisRecord? _activeNemesisRecord;
    private Se2GpsHelper.MarkerHandle? _nemesisMarker;
    private DateTime? _retreatingUntilUtc;
    private bool _playerDeathHandledForLife;

    public NemesisAndRequisitionController(
        VirtualEffectiveHpController virtualHp,
        NpcDefinitionPatcher npcPatcher,
        SmokeAndWeatherDirector smokeAndWeather,
        Func<Action, TimeSpan, bool> tryEnqueueDelayed)
    {
        _virtualHp = virtualHp ?? throw new ArgumentNullException(nameof(virtualHp));
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
        _smokeAndWeather = smokeAndWeather ?? throw new ArgumentNullException(nameof(smokeAndWeather));
        _tryEnqueueDelayed = tryEnqueueDelayed ?? throw new ArgumentNullException(nameof(tryEnqueueDelayed));
        LoadRosterFromDisk();
    }

    public NemesisRosterDocument CurrentRoster => _roster;

    public int RequisitionPoints => _roster.RequisitionPoints;

    public string? ActiveNemesisDisplayName =>
        IsNemesisLiving(_activeNemesisEntity) && _activeNemesisRecord is not null
            ? _activeNemesisRecord.DisplayLabel
            : null;

    public bool IsNemesisAlive => IsNemesisLiving(_activeNemesisEntity);

    public event Action<string>? NemesisCueRaised;

    public static string GetRosterFilePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(
            localAppData,
            BridgeProtocolConstants.AppDataFolderName,
            BridgeProtocolConstants.NemesisRosterFileName);
    }

    public void Apply(NemesisSystemSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        LoadRosterFromDisk();
    }

    public void AwardRequisition(int points, string reason)
    {
        if (points <= 0) return;
        var chronicle = AppendChronicle($"+{points} RP: {reason}");
        _roster = _roster with
        {
            RequisitionPoints = Math.Max(0, _roster.RequisitionPoints + points),
            ChronicleEntries = chronicle
        };
        SaveRosterToDisk();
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

        // Check player death promotion
        var playerEntity = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition);
        var playerLife = playerEntity is not null
            ? Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(playerEntity)
            : null;

        if (playerLife is not null)
        {
            if (playerLife.IsAlive)
            {
                _playerDeathHandledForLife = false;
            }
            else if (!_playerDeathHandledForLife && _settings.Enabled)
            {
                _playerDeathHandledForLife = true;
                HandlePlayerDefeatedByNemesisOrElite(rng);
            }
        }

        if (_activeNemesisEntity is null || _activeNemesisRecord is null)
        {
            return;
        }

        if (!IsNemesisLiving(_activeNemesisEntity))
        {
            HandleNemesisDefeated(serverSession, clientSession, player, profile, rng);
            return;
        }

        // Check tactical smoke retreat threshold
        var now = DateTime.UtcNow;
        if (_retreatingUntilUtc.HasValue)
        {
            if (now >= _retreatingUntilUtc.Value)
            {
                CompleteNemesisRetreat(serverSession, rng);
            }

            return;
        }

        if (_settings.Enabled &&
            _virtualHp.TryGetState(_activeNemesisEntity, out var vHp, out var vMax) &&
            vMax > 1.0 &&
            (vHp / vMax) * 100.0 <= Math.Clamp(_settings.RetreatHealthThresholdPercent, 5.0, 50.0) &&
            rng.NextDouble() < 0.08)
        {
            BeginNemesisRetreat(serverSession, clientSession, player);
        }
    }

    public (bool Ok, string Message) SpawnNemesisNow(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        JsonElement? parameters,
        Random rng,
        bool preferSurvivingBoss = false)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot spawn Nemesis: no active server session or player position.");
        }

        if (IsNemesisLiving(_activeNemesisEntity))
        {
            return (true, $"Nemesis '{_activeNemesisRecord?.DisplayLabel}' is already hunting in the sector.");
        }

        LoadRosterFromDisk();
        var requestedId = Se2DefinitionHelper.TryReadString(parameters, "nemesisId")
            ?? Se2DefinitionHelper.TryReadString(parameters, "rivalId");

        NemesisRecord? rival = null;
        if (!string.IsNullOrWhiteSpace(requestedId))
        {
            rival = _roster.Rivals.FirstOrDefault(r => string.Equals(r.Id, requestedId, StringComparison.OrdinalIgnoreCase));
        }

        if (rival is null && !string.IsNullOrWhiteSpace(_roster.ActiveNemesisId))
        {
            rival = _roster.Rivals.FirstOrDefault(r => string.Equals(r.Id, _roster.ActiveNemesisId, StringComparison.OrdinalIgnoreCase) && !r.IsDefeated);
        }

        if (rival is null && preferSurvivingBoss)
        {
            rival = _roster.Rivals.FirstOrDefault(r => !r.IsDefeated);
        }

        if (rival is null)
        {
            rival = NemesisNameGenerator.CreateRival(rng, initialRank: 1);
            var list = new List<NemesisRecord>(_roster.Rivals) { rival };
            _roster = _roster with
            {
                ActiveNemesisId = rival.Id,
                Rivals = list,
                ChronicleEntries = AppendChronicle($"New Rival emerged: {rival.DisplayLabel} ({rival.Archetype}).")
            };
            SaveRosterToDisk();
        }

        return SpawnRivalEntity(serverSession, clientSession, player, rival);
    }

    public (bool Ok, string Message) ResetRosterNow(Session? serverSession)
    {
        ClearTrackedState(serverSession);
        _roster = new NemesisRosterDocument();
        SaveRosterToDisk();
        BridgeDiagnosticsLogger.Info("Nemesis", "Reset persistent Nemesis roster and requisition points.");
        return (true, "Reset Nemesis roster and Requisition Points.");
    }

    public (bool Ok, string Message) CallRequisitionSupport(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        WingmanCompanionController wingmen,
        JsonElement? parameters,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot call Requisition Support: not in world.");
        }

        var kind = Se2DefinitionHelper.TryReadEnum<RequisitionSupportKind>(parameters, "supportKind")
            ?? RequisitionSupportKind.AlliedSupplyDrop;
        var cost = kind switch
        {
            RequisitionSupportKind.OrbitalSmokeScreen => 20,
            RequisitionSupportKind.AlliedSupplyDrop => 25,
            RequisitionSupportKind.WingmanReinforcement => 40,
            RequisitionSupportKind.DangerCloseArtillery => 50,
            _ => 25
        };

        if (_roster.RequisitionPoints < cost)
        {
            return (false, $"Insufficient Requisition Points ({_roster.RequisitionPoints}/{cost} RP needed for {kind}).");
        }

        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return (false, "DefinitionManager unavailable.");

        var playerPos = player.PlayerPosition.Value;
        switch (kind)
        {
            case RequisitionSupportKind.AlliedSupplyDrop:
            {
                var spawner = Se2WorldContextScanner.TryFindComponent<FloatingObjectSpawnerSessionComponent>(serverSession);
                if (spawner is null) return (false, "FloatingObjectSpawner unavailable.");
                var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, playerPos, playerPos, 10.0, 4.0, 0.35);
                var items = WorldOperationsDirector.ToSerializableStacks(WorldOperationsDirector.BuildHighTierLootList(dm, profile.Loot, 2));
                spawner.TrySpawnContainer(new IFloatingObjectSpawner.ContainerParameters
                {
                    Items = items,
                    Transform = wt,
                    ContainerName = "Requisition Supply Pod",
                    OverrideDespawnTime = TimeSpan.FromMinutes(10)
                });
                _smokeAndWeather.SpawnArrivalSmokeAndFlare(clientSession, wt.Position, wt.Orientation);
                break;
            }
            case RequisitionSupportKind.OrbitalSmokeScreen:
            {
                for (var i = 0; i < 4; i++)
                {
                    var ang = i * (Math.PI * 0.5);
                    var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, playerPos, playerPos, Math.Cos(ang) * 9.0, Math.Sin(ang) * 9.0, 1.2);
                    _smokeAndWeather.SpawnSmokeCloud(clientSession, wt.Position, wt.Orientation, 10.0, 28.0, 2.5f, "CD_RequisitionSmoke");
                }

                break;
            }
            case RequisitionSupportKind.WingmanReinforcement:
            {
                wingmen.SpawnWingmanNow(serverSession, clientSession, player, profile.Campaign.Wingman, rng);
                break;
            }
            case RequisitionSupportKind.DangerCloseArtillery:
            {
                TriggerRequisitionArtillery(serverSession, clientSession, player);
                break;
            }
        }

        _roster = _roster with
        {
            RequisitionPoints = Math.Max(0, _roster.RequisitionPoints - cost),
            ChronicleEntries = AppendChronicle($"Called Requisition Support: {kind} (-{cost} RP).")
        };
        SaveRosterToDisk();

        var supportCue = kind switch
        {
            RequisitionSupportKind.OrbitalSmokeScreen => SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.RequisitionOrbitalSmoke,
            RequisitionSupportKind.AlliedSupplyDrop => SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.RequisitionSupplyDrop,
            RequisitionSupportKind.WingmanReinforcement => SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.RequisitionWingman,
            _ => null // DangerCloseArtillery already emits RequisitionArtillerySplash inside TriggerRequisitionArtillery
        };
        if (supportCue is not null)
        {
            NemesisCueRaised?.Invoke(supportCue);
        }

        return (true, $"Deployed {kind} (-{cost} RP, remaining {_roster.RequisitionPoints} RP).");
    }

    public void ClearTrackedState(Session? serverSession)
    {
        Se2GpsHelper.TryRemoveMarker(_nemesisMarker);
        _nemesisMarker = null;
        if (_activeNemesisEntity is not null && serverSession is not null && Se2DefinitionHelper.IsEntityActive(_activeNemesisEntity))
        {
            Se2DefinitionHelper.SafeCloseServerEntity(serverSession, _activeNemesisEntity);
        }

        _activeNemesisEntity = null;
        _activeNemesisRecord = null;
        _retreatingUntilUtc = null;
    }

    public void Reset(Session? serverSession)
    {
        ClearTrackedState(serverSession);
        _playerDeathHandledForLife = false;
    }

    private (bool Ok, string Message) SpawnRivalEntity(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        NemesisRecord rival)
    {
        var dm = Singleton<DefinitionManager>.Instance;
        var spawner = Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(serverSession);
        if (dm is null || spawner is null)
        {
            return (false, "NPCSpawner unavailable for Nemesis spawn.");
        }

        var allowJetpack = _settings.AllowJetpackNemesis &&
                           rival.Archetype != NemesisArchetype.NightStalker &&
                           (rival.Archetype == NemesisArchetype.ShockCommander || Random.Shared.NextDouble() < 0.45);
        var prefabGuid = rival.Archetype == NemesisArchetype.NightStalker
            ? Se2DefinitionHelper.VanillaGuids.BoatmanFemalePrefab
            : Se2DefinitionHelper.VanillaGuids.BoatmanMalePrefab;
        var prefab = allowJetpack
            ? (_npcPatcher.PickNativeJetpackPrefab(dm, Random.Shared, preferBoatman: true)
               ?? Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, prefabGuid))
            : (Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, prefabGuid)
               ?? Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.BoatmanMalePrefab));
        var weaponGuid = rival.PreferredWeapon == RamboWeaponMode.RocketBarrage
            ? Se2DefinitionHelper.VanillaGuids.RocketLauncherServerPrefab
            : Se2DefinitionHelper.VanillaGuids.RifleServerPrefab;
        var weapon = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, weaponGuid);
        var bt = allowJetpack
            ? (Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.JetpackPatrolAndRestBt)
               ?? Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.BoatmanPatrolAndRestBt)
               ?? Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PatrolAndRestBt))
            : (Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.BoatmanPatrolAndRestBt)
               ?? Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PatrolAndRestBt));

        if (prefab is null || weapon is null || bt is null)
        {
            return (false, "Nemesis Boatman definitions unavailable.");
        }

        var playerPos = player.PlayerPosition!.Value;
        var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, playerPos, playerPos, 75.0, 20.0, 0.4);
        var spawned = spawner.SpawnNPC(prefab, in wt, hostile: true, bt, $"CD_Nemesis_{rival.Name}", weapon);
        if (!Se2DefinitionHelper.IsEntityActive(spawned.Character))
        {
            return (false, "SpawnNPC failed to materialize Nemesis.");
        }

        _activeNemesisEntity = spawned.Character;
        Se2DefinitionHelper.SuppressFtueBarkOnNpc(spawned.Character);
        _activeNemesisRecord = rival;
        _retreatingUntilUtc = null;

        var hpMult = (float)Math.Clamp(rival.HealthPool / 275.0, 2.0, 150.0);
        _virtualHp.RegisterOrUpdateNpc(spawned.Character, hpMult);
        _npcPatcher.RegisterCustomBossEntity(spawned.Character, null, allowJetpack ? 220f : 180f);
        if (allowJetpack) _npcPatcher.SetBackpackMalfunctionShield(spawned.Character, true);
        Se2DefinitionHelper.TryWriteInitialThreat(spawned.Character, serverSession, playerPos, 10.0);

        _nemesisMarker = Se2GpsHelper.TryCreateMarker(
            serverSession,
            $"☠ NEMESIS: {rival.DisplayLabel}",
            $"Archetype: {rival.Archetype} | Traits: {string.Join(", ", rival.Traits)}",
            wt.Position,
            new ColorSRGB(1f, 0.18f, 0.32f, 1f),
            spawned.Character,
            new Vector3(0, 2.6f, 0));

        _smokeAndWeather.SpawnArrivalSmokeAndFlare(clientSession, wt.Position, wt.Orientation);
        NemesisCueRaised?.Invoke("NemesisArrived");
        return (true, $"NEMESIS ARRIVAL: {rival.DisplayLabel} ({rival.HealthPool:0} HP, {rival.Archetype}) has entered the sector!");
    }

    private void BeginNemesisRetreat(Session serverSession, Session? clientSession, Se2WorldContextScanner.PlayerContextInfo player)
    {
        if (_activeNemesisEntity is null || _activeNemesisRecord is null) return;
        _retreatingUntilUtc = DateTime.UtcNow.AddSeconds(6.0);

        if (Se2WorldContextScanner.TryReadWorldTransform(_activeNemesisEntity, out var wt))
        {
            _smokeAndWeather.SpawnSmokeCloud(clientSession, wt.Position, wt.Orientation, 10.0, 15.0, 2.2f, "CD_NemesisSmoke");
            var away = wt.Position - (player.PlayerPosition ?? Vector3D.Zero);
            if (away.Normalize() > 1e-3)
            {
                var retreatPos = wt.Position + away * 85.0;
                Se2DefinitionHelper.TryMoveNpcTo(
                    Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(_activeNemesisEntity),
                    retreatPos,
                    false,
                    true,
                    MoveSpeed.Sprint,
                    0f,
                    3f);
            }
        }

        NemesisCueRaised?.Invoke(SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.NemesisRetreating);
        BridgeDiagnosticsLogger.Info("Nemesis", $"'{_activeNemesisRecord.DisplayLabel}' popped tactical smoke and began retreat.");
    }

    private void CompleteNemesisRetreat(Session serverSession, Random rng)
    {
        if (_activeNemesisRecord is null) return;

        var promoted = NemesisNameGenerator.PromoteRival(_activeNemesisRecord, killedPlayer: false, retreated: true, rng);
        UpsertRival(promoted, setActive: true, $"{promoted.DisplayLabel} escaped in smoke and grew stronger!");

        Se2GpsHelper.TryRemoveMarker(_nemesisMarker);
        _nemesisMarker = null;
        if (_activeNemesisEntity is not null && Se2DefinitionHelper.IsEntityActive(_activeNemesisEntity))
        {
            _virtualHp.UnregisterNpc(_activeNemesisEntity);
            Se2DefinitionHelper.SafeCloseServerEntity(serverSession, _activeNemesisEntity);
        }

        _activeNemesisEntity = null;
        _activeNemesisRecord = null;
        _retreatingUntilUtc = null;
    }

    private void HandlePlayerDefeatedByNemesisOrElite(Random rng)
    {
        if (_activeNemesisRecord is not null)
        {
            var promoted = NemesisNameGenerator.PromoteRival(_activeNemesisRecord, killedPlayer: true, retreated: false, rng);
            _activeNemesisRecord = promoted;
            UpsertRival(promoted, setActive: true, $"{promoted.DisplayLabel} defeated the player (Rank {promoted.Rank})!");
            return;
        }

        var newRival = NemesisNameGenerator.CreateRival(rng, initialRank: 1, playerKills: 1);
        UpsertRival(newRival, setActive: true, $"Rival promoted after defeating player: {newRival.DisplayLabel}!");
    }

    private void HandleNemesisDefeated(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Random rng)
    {
        var defeated = _activeNemesisRecord!;
        var updated = defeated with { IsDefeated = true, LastSeenUtc = DateTimeOffset.UtcNow };
        var rpReward = 50 * Math.Clamp(defeated.Rank, 1, 5);

        _roster = _roster with
        {
            RequisitionPoints = _roster.RequisitionPoints + rpReward,
            ActiveNemesisId = _roster.ActiveNemesisId == defeated.Id ? null : _roster.ActiveNemesisId,
            Rivals = _roster.Rivals.Select(r => r.Id == defeated.Id ? updated : r).ToArray(),
            ChronicleEntries = AppendChronicle($"DEFEATED {defeated.DisplayLabel}! (+{rpReward} RP, Legendary War-Chest dropped)")
        };
        SaveRosterToDisk();

        Se2GpsHelper.TryRemoveMarker(_nemesisMarker);
        _nemesisMarker = null;

        // Drop Legendary War-Chest near death location or player
        var anchor = (_activeNemesisEntity is not null && Se2WorldContextScanner.TryReadWorldTransform(_activeNemesisEntity, out var nWt))
            ? nWt.Position
            : (player.PlayerPosition ?? Vector3D.Zero);

        var dm = Singleton<DefinitionManager>.Instance;
        var spawner = Se2WorldContextScanner.TryFindComponent<FloatingObjectSpawnerSessionComponent>(serverSession);
        if (dm is not null && spawner is not null)
        {
            var lootMult = Math.Clamp((int)Math.Round(_settings.LegendaryLootMultiplier.Resolve(rng)), 1, 10);
            var stacks = WorldOperationsDirector.ToSerializableStacks(WorldOperationsDirector.BuildHighTierLootList(dm, profile.Loot, Math.Max(3, lootMult)));
            var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, anchor, anchor, 1.5, 0.0, 0.35);
            var chest = spawner.TrySpawnContainer(new IFloatingObjectSpawner.ContainerParameters
            {
                Items = stacks,
                Transform = wt,
                ContainerName = $"{defeated.Name}'s Legendary War-Chest",
                OverrideDespawnTime = TimeSpan.FromMinutes(15)
            });
            if (chest is not null)
            {
                Se2DefinitionHelper.SeedCrateBonusRewards(chest, dm, profile.Loot, rng, guaranteedSchematic: true);
            }
            _smokeAndWeather.SpawnArrivalSmokeAndFlare(clientSession, wt.Position, wt.Orientation);
        }

        _activeNemesisEntity = null;
        _activeNemesisRecord = null;
        _retreatingUntilUtc = null;
        NemesisCueRaised?.Invoke("NemesisDefeated");
    }

    private void TriggerRequisitionArtillery(Session serverSession, Session? clientSession, Se2WorldContextScanner.PlayerContextInfo player)
    {
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        var hostiles = identities is not null ? Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities) : [];
        var playerPos = player.PlayerPosition!.Value;
        var targetPos = playerPos + (player.CameraForward ?? new Vector3D(0, 0, -1)) * 45.0;

        foreach (var h in hostiles)
        {
            if (h.Entity is not null && Se2WorldContextScanner.TryReadWorldTransform(h.Entity, out var hWt))
            {
                var d = Se2DefinitionHelper.DistanceBetween(playerPos, hWt.Position);
                if (d is >= 25.0 and <= 150.0)
                {
                    targetPos = hWt.Position;
                    break;
                }
            }
        }

        var up = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, targetPos, player);
        _smokeAndWeather.SpawnFlashBurst(clientSession, targetPos + up * 1.5, Quaternion.Identity);
        NemesisCueRaised?.Invoke("RequisitionArtillerySplash");

        for (var shot = 0; shot < 3; shot++)
        {
            var delay = TimeSpan.FromSeconds(1.8 + (shot * 0.7));
            var offset = new Vector3D((shot - 1) * 3.0, 0, (shot % 2) * 2.5);
            _tryEnqueueDelayed(() =>
            {
                if (serverSession.IsUnloading) return;
                FireStrike(serverSession, player, targetPos + offset, up);
            }, delay);
        }
    }

    private static void FireStrike(Session serverSession, Se2WorldContextScanner.PlayerContextInfo player, Vector3D targetPos, Vector3D up)
    {
        var dm = Singleton<DefinitionManager>.Instance;
        var projSys = Se2WorldContextScanner.TryFindComponent<ProjectileSystemSessionComponent>(serverSession);
        var rocketDef = Se2DefinitionHelper.TryGetDef<ProjectileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ProjectileRocketLauncher);
        var src = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition);
        if (projSys is null || rocketDef is null || src is null || !Se2WorldContextScanner.TryReadWorldTransform(src, out var srcWt))
        {
            return;
        }

        var (fwd, _) = Se2DefinitionHelper.BuildTangentFrame(up);
        var shotWorld = Se2DefinitionHelper.CreateOrientedTransform(targetPos + up * 12.0, targetPos, fwd);
        var invSrc = Quaternion.Conjugate(srcWt.Orientation);
        var relPos = Se2WorldContextScanner.RotateVectorByQuaternion(shotWorld.Position - srcWt.Position, invSrc);
        var relRot = Quaternion.Normalize(invSrc * shotWorld.Orientation);
        var rel = new RelativeTransform(new Vector3((float)relPos.X, (float)relPos.Y, (float)relPos.Z), relRot);

        try
        {
            BridgeDiagnosticsLogger.Info(
                "Explosions",
                $"RequisitionArtillery strike fired at ({targetPos.X:0.0},{targetPos.Y:0.0},{targetPos.Z:0.0}).");
            projSys.ShootProjectile(rocketDef, rel, src, src, src.DEntity, null, null);
        }
        catch
        {
        }
    }

    private void UpsertRival(NemesisRecord rival, bool setActive, string chronicleLine)
    {
        var list = _roster.Rivals.Where(r => r.Id != rival.Id).ToList();
        list.Insert(0, rival);
        if (list.Count > 16)
        {
            list.RemoveRange(16, list.Count - 16);
        }

        _roster = _roster with
        {
            ActiveNemesisId = setActive ? rival.Id : _roster.ActiveNemesisId,
            Rivals = list,
            ChronicleEntries = AppendChronicle(chronicleLine)
        };
        SaveRosterToDisk();
    }

    private IReadOnlyList<string> AppendChronicle(string entry)
    {
        var list = new List<string>(_roster.ChronicleEntries.Count + 1)
        {
            $"[{DateTime.Now:HH:mm}] {entry}"
        };
        list.AddRange(_roster.ChronicleEntries.Take(24));
        return list;
    }

    private void LoadRosterFromDisk()
    {
        var path = GetRosterFilePath();
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path, Utf8NoBom);
                var parsed = CombatJsonOptions.DeserializeNemesisRoster(json);
                if (parsed is not null)
                {
                    _roster = parsed;
                }
            }
        }
        catch
        {
        }
    }

    private void SaveRosterToDisk()
    {
        var path = GetRosterFilePath();
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, CombatJsonOptions.SerializeNemesisRoster(_roster, indented: true), Utf8NoBom);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Nemesis", "Could not persist nemesis-roster.json.", ex);
        }
    }

    private static bool IsNemesisLiving(Entity? entity) =>
        entity is not null &&
        Se2DefinitionHelper.IsEntityActive(entity) &&
        (Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(entity)?.IsAlive ?? false);
}
