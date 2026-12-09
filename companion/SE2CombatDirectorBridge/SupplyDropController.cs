namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.FloatingObjects;
using Keen.Game2.Simulation.GameSystems.GPS;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.AI.Perception;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Client.Effects.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Implements Phase 6 contested Supply Drops (Decision D6-3): spawns lootable supply containers via
/// <see cref="FloatingObjectSpawnerSessionComponent.TrySpawnContainer"/> with a hovering flare/smoke beacon
/// and best-effort HUD <see cref="GPSMarker"/>, and directs nearby hostile NPCs to race the player to claim
/// the supplies (healing + buffing the thief to 1.5x Virtual HP so killing them recovers the loot).
/// </summary>
internal sealed class SupplyDropController
{
    private const double DefaultBurnDurationSeconds = 90.0;
    private const double NpcClaimDistanceMeters = 2.5;
    private const double PlayerProximityIgnoreMeters = 25.0;
    private const int MaxActiveDrops = 2;

    private static readonly FieldInfo? GpsDataField =
        typeof(GPSSessionComponent).GetField("_data", BindingFlags.NonPublic | BindingFlags.Instance);

    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly SmokeAndWeatherDirector _smokeAndWeather;
    private readonly VirtualEffectiveHpController _virtualHp;
    private readonly List<ActiveSupplyDrop> _activeDrops = new();

    private SupplyDropSettings _settings = new();
    private DateTime? _nextAutoDropAtUtc;
    private int _dropsSpawnedThisSession;

    public SupplyDropController(
        NpcDefinitionPatcher npcPatcher,
        SmokeAndWeatherDirector smokeAndWeather,
        VirtualEffectiveHpController virtualHp)
    {
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
        _smokeAndWeather = smokeAndWeather ?? throw new ArgumentNullException(nameof(smokeAndWeather));
        _virtualHp = virtualHp ?? throw new ArgumentNullException(nameof(virtualHp));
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
            if (!Se2DefinitionHelper.IsEntityActive(drop.ContainerEntity))
            {
                CloseAndExtinguishDrop(serverSession, drop, clearInventory: false);
                _activeDrops.RemoveAt(i);
                continue;
            }

            // Single-burn expiry: once the fire burns out, extinguish beacon and despawn the supply drop container.
            if (now >= drop.BurnExpiresUtc)
            {
                CloseAndExtinguishDrop(serverSession, drop, clearInventory: true);
                _activeDrops.RemoveAt(i);
                BridgeDiagnosticsLogger.Info("SupplyDrop", "Supply Drop fire burned out; despawned container.");
                continue;
            }

            var containerInv = Se2DefinitionHelper.FindComponentOnEntity<InventoryComponent>(drop.ContainerEntity);
            if (containerInv is null || !containerInv.HasAnyItem())
            {
                CloseAndExtinguishDrop(serverSession, drop, clearInventory: false);
                _activeDrops.RemoveAt(i);
                continue;
            }

            if (Se2WorldContextScanner.TryReadWorldTransform(drop.ContainerEntity, out var liveWt))
            {
                drop.GroundPos = liveWt.Position;
            }

            if (contestRadius > 0.5 && hostiles.Count > 0)
            {
                if (TryProcessNpcInterception(serverSession, drop, containerInv, hostiles, perception, player, contestRadius))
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

    public void Reset(Session? serverSession)
    {
        foreach (var drop in _activeDrops)
        {
            CloseAndExtinguishDrop(serverSession, drop, clearInventory: true);
        }

        _activeDrops.Clear();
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
        var floatingSpawner = Se2WorldContextScanner.TryFindComponent<FloatingObjectSpawnerSessionComponent>(serverSession);
        if (dm is null || floatingSpawner is null)
        {
            return (false, "Cannot spawn supply drop — FloatingObjectSpawnerSessionComponent or DefinitionManager unavailable.");
        }

        var stacks = BuildSupplyCrateStacks(dm, profile.Loot, rng);
        if (stacks.Count == 0)
        {
            return (false, "Cannot spawn supply drop — no vanilla supply item definitions found.");
        }

        var serializableStacks = new List<InventoryObjectBuilder.ItemStackSerializable>(stacks.Count);
        foreach (var stack in stacks)
        {
            serializableStacks.Add(new InventoryObjectBuilder.ItemStackSerializable(stack));
        }

        var minDist = Math.Clamp(overrideMinDist ?? _settings.DropMinDistanceMeters, 10.0, 350.0);
        var maxDist = Math.Clamp(overrideMaxDist ?? _settings.DropMaxDistanceMeters, minDist, 400.0);
        var distance = minDist + (rng.NextDouble() * (maxDist - minDist));
        var angle = rng.NextDouble() * (2.0 * Math.PI);

        var playerPos = player.PlayerPosition!.Value;
        var dropTransform = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
            serverSession,
            player,
            playerPos,
            playerPos,
            Math.Cos(angle) * distance,
            Math.Sin(angle) * distance,
            heightAboveSurface: 0.35);

        var burnDurationSeconds = Math.Clamp(
            _settings.FireBurnDurationSeconds > 0 ? _settings.FireBurnDurationSeconds : DefaultBurnDurationSeconds,
            10.0,
            600.0);

        Entity? containerEntity;
        try
        {
            containerEntity = floatingSpawner.TrySpawnContainer(new IFloatingObjectSpawner.ContainerParameters
            {
                Items = serializableStacks,
                Transform = dropTransform,
                ContainerName = "Supply Drop",
                OverrideDespawnTime = TimeSpan.FromSeconds(burnDurationSeconds + 2.0)
            });
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("SupplyDrop", "TrySpawnContainer threw an exception.", ex);
            return (false, $"Failed spawning supply drop container: {ex.Message}");
        }

        if (!Se2DefinitionHelper.IsEntityActive(containerEntity))
        {
            return (false, "FloatingObjectSpawnerSessionComponent.TrySpawnContainer returned no active container.");
        }

        var groundPos = dropTransform.Position;
        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, groundPos, player);
        var hoverHeight = Math.Clamp(_settings.SignalHoverHeightMeters, 1.0, 25.0);
        var signalPos = groundPos + (localUp * hoverHeight);
        var orient = Se2DefinitionHelper.CreateOrientedTransform(signalPos, signalPos + localUp, localUp).Orientation;

        // Spawn ONE single fire + smoke beacon for the drop's burn lifetime (never repeating).
        var (fireHandle, smokeHandle) = _smokeAndWeather.SpawnSingleBurnSupplyBeacon(
            clientSession,
            signalPos,
            orient,
            burnDurationSeconds,
            smokeScale: 1.8f);
        var (hudMarker, markerOwnerData) = TryCreateHudMarker(serverSession, dm, containerEntity!, signalPos, localUp * hoverHeight);

        var now = DateTime.UtcNow;
        var drop = new ActiveSupplyDrop(
            ContainerEntity: containerEntity!,
            GroundPos: groundPos,
            LocalUp: localUp,
            SpawnedUtc: now,
            BurnExpiresUtc: now.AddSeconds(burnDurationSeconds),
            FireHandle: fireHandle,
            SmokeHandle: smokeHandle,
            HudMarker: hudMarker,
            MarkerOwnerData: markerOwnerData);

        _activeDrops.Add(drop);
        _dropsSpawnedThisSession++;
        BridgeDiagnosticsLogger.Info(
            "SupplyDrop",
            $"Spawned Supply Drop {Math.Round(distance)} m away ({stacks.Count} stack(s), singleBurn={burnDurationSeconds:0}s, HUDMarker={hudMarker is not null}).");

        return (true, $"Supply Drop deployed {Math.Round(distance)} m away ({burnDurationSeconds:0}s signal burn).");
    }

    private bool TryProcessNpcInterception(
        Session serverSession,
        ActiveSupplyDrop drop,
        InventoryComponent containerInv,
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
                TransferContainerLootToNpc(containerInv, npc);
                try
                {
                    life.Heal(life.MaxHealth);
                }
                catch
                {
                }

                _virtualHp.RegisterOrUpdateNpc(npc, 1.5f);
                BridgeDiagnosticsLogger.Info("SupplyDrop", "Hostile NPC intercepted Supply Drop!");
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

    private static void TransferContainerLootToNpc(InventoryComponent containerInv, Entity npc)
    {
        try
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
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("SupplyDrop", "Failed transferring supply drop contents to intercepting NPC.", ex);
        }
    }

    private void CloseAndExtinguishDrop(Session? serverSession, ActiveSupplyDrop drop, bool clearInventory)
    {
        _smokeAndWeather.ExtinguishSupplyBeacon(drop.FireHandle, drop.SmokeHandle);
        drop.FireHandle = null;
        drop.SmokeHandle = null;
        RemoveHudMarker(serverSession, drop);

        try
        {
            if (Se2DefinitionHelper.IsEntityActive(drop.ContainerEntity))
            {
                if (clearInventory)
                {
                    var inv = Se2DefinitionHelper.FindComponentOnEntity<InventoryComponent>(drop.ContainerEntity);
                    inv?.RemoveAllItems();
                }

                Se2DefinitionHelper.SafeCloseServerEntity(serverSession, drop.ContainerEntity);
            }
        }
        catch
        {
        }
    }

    private static List<ItemStack> BuildSupplyCrateStacks(DefinitionManager dm, LootDropSettings loot, Random rng)
    {
        var stacks = new List<ItemStack>(4);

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

    private static (GPSMarker? Marker, GPSMarkersData? OwnerData) TryCreateHudMarker(
        Session serverSession,
        DefinitionManager dm,
        Entity containerEntity,
        Vector3D signalPos,
        Vector3D entityOffset)
    {
        try
        {
            var gpsComp = Se2WorldContextScanner.TryFindComponent<GPSSessionComponent>(serverSession);
            var gpsConfig = Se2DefinitionHelper.TryGetDef<GPSMarkersConfiguration>(dm, Se2DefinitionHelper.VanillaGuids.GpsMarkersConfig);
            var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
            if (gpsComp is null || gpsConfig is null || ownership is null)
            {
                return (null, null);
            }

            var perPlayerData = GpsDataField?.GetValue(gpsComp);
            if (perPlayerData is null)
            {
                return (null, null);
            }

            var defaultOwner = ownership.GetDefaultOwner();
            var serverData = TryResolvePlayerGpsData(perPlayerData, defaultOwner);
            if (serverData is null)
            {
                return (null, null);
            }

            var markerParams = GPSMarkerParams.PlayerPlaced("SUPPLY DROP", signalPos, gpsConfig);
            var marker = new GPSMarker(
                type: markerParams.Type ?? gpsConfig.PlayerMadeMarkerType,
                name: "SUPPLY DROP",
                description: "Contested Supply Drop — claim before hostile patrols intercept it.",
                position: signalPos,
                icon: markerParams.Icon,
                color: new ColorSRGB(1f, 0.72f, 0.15f, 1f),
                alwaysShow: true,
                hidden: false,
                removeWithEntity: true,
                identifier: $"CD_SupplyDrop_{Guid.NewGuid():N}",
                showOnMap: true);

            serverData.GPSMarkers.Add(marker);
            if (serverData is GPSMarkersServerData srvGps)
            {
                srvGps.AttachToEntity(marker, containerEntity, entityOffset);
            }

            return (marker, serverData);
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("SupplyDrop", "Optional HUD GPSMarker creation unavailable; continuing with flare/smoke beacon.", ex);
            return (null, null);
        }
    }

    private static GPSMarkersData? TryResolvePlayerGpsData(object perPlayerData, object playerIdentity)
    {
        try
        {
            var dataType = perPlayerData.GetType();
            foreach (var method in dataType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (!method.IsGenericMethodDefinition) continue;
                var ps = method.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType.IsInstanceOfType(playerIdentity))
                {
                    try
                    {
                        var closed = method.MakeGenericMethod(typeof(GPSMarkersServerData));
                        if (closed.Invoke(perPlayerData, [playerIdentity]) is GPSMarkersData matched)
                        {
                            return matched;
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private static void RemoveHudMarker(Session? serverSession, ActiveSupplyDrop drop)
    {
        if (drop.HudMarker is null || drop.MarkerOwnerData is null)
        {
            return;
        }

        try
        {
            if (drop.MarkerOwnerData is GPSMarkersServerData srvGps)
            {
                for (var i = srvGps.GPSEntityList.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(srvGps.GPSEntityList[i].Marker, drop.HudMarker) ||
                        Equals(srvGps.GPSEntityList[i].Marker, drop.HudMarker))
                    {
                        srvGps.GPSEntityList.RemoveAt(i);
                    }
                }
            }

            drop.MarkerOwnerData.GPSMarkers.Remove(drop.HudMarker);
        }
        catch
        {
        }
        finally
        {
            drop.HudMarker = null;
            drop.MarkerOwnerData = null;
        }
    }

    private void PruneInactiveDrops(Session? serverSession)
    {
        for (var i = _activeDrops.Count - 1; i >= 0; i--)
        {
            var drop = _activeDrops[i];
            if (!Se2DefinitionHelper.IsEntityActive(drop.ContainerEntity))
            {
                _smokeAndWeather.ExtinguishSupplyBeacon(drop.FireHandle, drop.SmokeHandle);
                RemoveHudMarker(serverSession, drop);
                _activeDrops.RemoveAt(i);
            }
        }
    }

    private sealed class ActiveSupplyDrop(
        Entity ContainerEntity,
        Vector3D GroundPos,
        Vector3D LocalUp,
        DateTime SpawnedUtc,
        DateTime BurnExpiresUtc,
        ParticleEffectHandle? FireHandle,
        ParticleEffectHandle? SmokeHandle,
        GPSMarker? HudMarker,
        GPSMarkersData? MarkerOwnerData)
    {
        public Entity ContainerEntity { get; } = ContainerEntity;
        public Vector3D GroundPos { get; set; } = GroundPos;
        public Vector3D LocalUp { get; } = LocalUp;
        public DateTime SpawnedUtc { get; } = SpawnedUtc;
        public DateTime BurnExpiresUtc { get; } = BurnExpiresUtc;
        public ParticleEffectHandle? FireHandle { get; set; } = FireHandle;
        public ParticleEffectHandle? SmokeHandle { get; set; } = SmokeHandle;
        public GPSMarker? HudMarker { get; set; } = HudMarker;
        public GPSMarkersData? MarkerOwnerData { get; set; } = MarkerOwnerData;
    }
}
