namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.FloatingObjects;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Serialization;

/// <summary>
/// Provisions the configured <see cref="PlayerLoadoutSettings"/> into the local player's inventories
/// using top-up-to-minimum semantics so repeated Wingman deployments or clicks never flood inventory slots.
/// Drops an overflow <c>Battle Loadout Crate</c> 2.5 m ahead when backpack slots are full.
/// </summary>
internal sealed class PlayerLoadoutProvisioner
{
    private Entity? _lastOverflowCrateEntity;

    public (bool Ok, string Message) ProvisionLoadout(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        PlayerLoadoutSettings? loadout,
        string sourceTag)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Load into a Space Engineers 2 world first before granting Battle Loadout.");
        }

        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null)
        {
            return (false, "DefinitionManager unavailable.");
        }

        var settings = SanitizeLoadout(loadout ?? new PlayerLoadoutSettings());
        var requested = BuildRequestedItems(settings);
        if (requested.Count == 0)
        {
            return (true, "No Battle Loadout items enabled in current configuration.");
        }

        var serverPlayerChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition)
                               ?? player.CharacterEntity;
        if (!Se2DefinitionHelper.IsEntityActive(serverPlayerChar))
        {
            return (false, "Active player character entity not found.");
        }

        var stockedLabels = new List<string>(requested.Count);
        var overflow = new List<(Guid ItemGuid, int Count, string Label)>();

        for (var i = 0; i < requested.Count; i++)
        {
            var item = requested[i];
            var ok = Se2DefinitionHelper.EnsureMinimumInventoryItemCount(serverPlayerChar, dm, item.ItemGuid, item.Count);
            if (ok)
            {
                stockedLabels.Add(item.Label);
            }
            else
            {
                overflow.Add(item);
            }
        }

        if (overflow.Count == 0)
        {
            var summary = $"Battle Loadout ready ({string.Join(", ", stockedLabels)}).";
            BridgeDiagnosticsLogger.Info("Loadout", $"[{sourceTag}] {summary}");
            return (true, summary);
        }

        var droppedCrate = TrySpawnOverflowCrate(serverSession, dm, player, overflow);
        if (droppedCrate)
        {
            var overflowLabels = new List<string>(overflow.Count);
            for (var i = 0; i < overflow.Count; i++)
            {
                overflowLabels.Add(overflow[i].Label);
            }

            var summary = stockedLabels.Count > 0
                ? $"Stocked {string.Join(", ", stockedLabels)}; backpack full for {string.Join(", ", overflowLabels)} — dropped Battle Loadout Crate 2.5 m ahead."
                : $"Backpack full — dropped Battle Loadout Crate ({string.Join(", ", overflowLabels)}) 2.5 m ahead.";
            BridgeDiagnosticsLogger.Info("Loadout", $"[{sourceTag}] {summary}");
            return (true, summary);
        }

        var partialSummary = stockedLabels.Count > 0
            ? $"Stocked {string.Join(", ", stockedLabels)} (backpack full for remaining {overflow.Count} item type(s))."
            : "Player backpack is full and could not spawn overflow crate.";
        BridgeDiagnosticsLogger.Warn("Loadout", $"[{sourceTag}] {partialSummary}");
        return (stockedLabels.Count > 0, partialSummary);
    }

    public void Reset(Session? serverSession)
    {
        CloseOverflowCrate(serverSession);
    }

    public static PlayerLoadoutSettings ResolveFromActionParameters(JsonElement? parameters, PlayerLoadoutSettings fallback)
    {
        var safeFallback = SanitizeLoadout(fallback ?? new PlayerLoadoutSettings());
        if (!parameters.HasValue || parameters.Value.ValueKind != JsonValueKind.Object)
        {
            return safeFallback;
        }

        var root = parameters.Value;
        if (root.TryGetProperty("loadout", out var loadoutProp) && loadoutProp.ValueKind == JsonValueKind.Object)
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<PlayerLoadoutSettings>(loadoutProp.GetRawText(), CombatJsonOptions.Default);
                if (parsed is not null)
                {
                    return SanitizeLoadout(parsed);
                }
            }
            catch
            {
            }
        }

        return SanitizeLoadout(safeFallback with
        {
            GrantOnWingmanSpawn = Se2DefinitionHelper.TryReadBool(parameters, "grantOnWingmanSpawn") ?? safeFallback.GrantOnWingmanSpawn,
            AutoGrantStartingGear = Se2DefinitionHelper.TryReadBool(parameters, "autoGrantStartingGear") ?? safeFallback.AutoGrantStartingGear,
            IncludeRifle = Se2DefinitionHelper.TryReadBool(parameters, "includeRifle") ?? safeFallback.IncludeRifle,
            RifleAmmoCount = Se2DefinitionHelper.TryReadInt(parameters, "rifleAmmoCount") ?? safeFallback.RifleAmmoCount,
            IncludePistol = Se2DefinitionHelper.TryReadBool(parameters, "includePistol") ?? safeFallback.IncludePistol,
            PistolAmmoCount = Se2DefinitionHelper.TryReadInt(parameters, "pistolAmmoCount") ?? safeFallback.PistolAmmoCount,
            IncludeRocketLauncher = Se2DefinitionHelper.TryReadBool(parameters, "includeRocketLauncher") ?? safeFallback.IncludeRocketLauncher,
            RocketAmmoCount = Se2DefinitionHelper.TryReadInt(parameters, "rocketAmmoCount") ?? safeFallback.RocketAmmoCount,
            FragGrenadeCount = Se2DefinitionHelper.TryReadInt(parameters, "fragGrenadeCount") ?? safeFallback.FragGrenadeCount,
            FlashbangCount = Se2DefinitionHelper.TryReadInt(parameters, "flashbangCount") ?? safeFallback.FlashbangCount,
            IncludeMedkits = Se2DefinitionHelper.TryReadBool(parameters, "includeMedkits") ?? safeFallback.IncludeMedkits,
            MedkitCount = Se2DefinitionHelper.TryReadInt(parameters, "medkitCount") ?? safeFallback.MedkitCount,
            IncludeSuitBatteries = Se2DefinitionHelper.TryReadBool(parameters, "includeSuitBatteries") ?? safeFallback.IncludeSuitBatteries,
            SuitBatteryCount = Se2DefinitionHelper.TryReadInt(parameters, "suitBatteryCount") ?? safeFallback.SuitBatteryCount,
            IncludeJetpackFuel = Se2DefinitionHelper.TryReadBool(parameters, "includeJetpackFuel") ?? safeFallback.IncludeJetpackFuel,
            JetpackFuelCount = Se2DefinitionHelper.TryReadInt(parameters, "jetpackFuelCount") ?? safeFallback.JetpackFuelCount
        });
    }

    private static PlayerLoadoutSettings SanitizeLoadout(PlayerLoadoutSettings l) =>
        l with
        {
            RifleAmmoCount = Math.Clamp(l.RifleAmmoCount, 0, 30),
            PistolAmmoCount = Math.Clamp(l.PistolAmmoCount, 0, 30),
            RocketAmmoCount = Math.Clamp(l.RocketAmmoCount, 0, 15),
            FragGrenadeCount = Math.Clamp(l.FragGrenadeCount, 0, 10),
            FlashbangCount = Math.Clamp(l.FlashbangCount, 0, 10),
            MedkitCount = Math.Clamp(l.MedkitCount, 0, 20),
            SuitBatteryCount = Math.Clamp(l.SuitBatteryCount, 0, 20),
            JetpackFuelCount = Math.Clamp(l.JetpackFuelCount, 0, 20)
        };

    private static List<(Guid ItemGuid, int Count, string Label)> BuildRequestedItems(PlayerLoadoutSettings s)
    {
        var list = new List<(Guid, int, string)>(11);

        if (s.IncludeRifle)
        {
            list.Add((Se2DefinitionHelper.VanillaGuids.RifleWeaponItem, 1, "Rifle"));
        }

        if (s.RifleAmmoCount > 0)
        {
            list.Add((Se2DefinitionHelper.VanillaGuids.RifleAmmoItem, s.RifleAmmoCount, $"{s.RifleAmmoCount}x Rifle Ammo"));
        }

        if (s.IncludePistol)
        {
            list.Add((Se2DefinitionHelper.VanillaGuids.PistolWeaponItem, 1, "Pistol"));
        }

        if (s.PistolAmmoCount > 0)
        {
            list.Add((Se2DefinitionHelper.VanillaGuids.PistolAmmoItem, s.PistolAmmoCount, $"{s.PistolAmmoCount}x Pistol Ammo"));
        }

        if (s.IncludeRocketLauncher)
        {
            list.Add((Se2DefinitionHelper.VanillaGuids.RocketLauncherWeaponItem, 1, "Rocket Launcher"));
        }

        if (s.RocketAmmoCount > 0)
        {
            list.Add((Se2DefinitionHelper.VanillaGuids.RocketLauncherAmmoItem, s.RocketAmmoCount, $"{s.RocketAmmoCount}x Rockets"));
        }

        if (s.FragGrenadeCount > 0)
        {
            list.Add((Se2DefinitionHelper.VanillaGuids.FragGrenadeItemDef, s.FragGrenadeCount, $"{s.FragGrenadeCount}x Frag"));
        }

        if (s.FlashbangCount > 0)
        {
            list.Add((Se2DefinitionHelper.VanillaGuids.FlashGrenadeItemDef, s.FlashbangCount, $"{s.FlashbangCount}x Flash"));
        }

        if (s.IncludeMedkits && s.MedkitCount > 0)
        {
            list.Add((Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall, s.MedkitCount, $"{s.MedkitCount}x Medkit"));
        }

        if (s.IncludeSuitBatteries && s.SuitBatteryCount > 0)
        {
            list.Add((Se2DefinitionHelper.VanillaGuids.ConsumableSuitBattery, s.SuitBatteryCount, $"{s.SuitBatteryCount}x Suit Battery"));
        }

        if (s.IncludeJetpackFuel && s.JetpackFuelCount > 0)
        {
            list.Add((Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank, s.JetpackFuelCount, $"{s.JetpackFuelCount}x Jetpack Fuel"));
        }

        return list;
    }

    private bool TrySpawnOverflowCrate(
        Session serverSession,
        DefinitionManager dm,
        Se2WorldContextScanner.PlayerContextInfo player,
        List<(Guid ItemGuid, int Count, string Label)> overflow)
    {
        if (!player.PlayerPosition.HasValue || overflow.Count == 0) return false;
        var floatingSpawner = Se2WorldContextScanner.TryFindComponent<FloatingObjectSpawnerSessionComponent>(serverSession);
        if (floatingSpawner is null) return false;

        var stacks = new List<InventoryObjectBuilder.ItemStackSerializable>(overflow.Count);
        for (var i = 0; i < overflow.Count; i++)
        {
            var (guid, count, _) = overflow[i];
            if (count <= 0) continue;
            if (Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, guid) is { } def)
            {
                var stack = new ItemStack(def, FixedPoint.MultiplySafe(FixedPoint.One, count));
                stacks.Add(new InventoryObjectBuilder.ItemStackSerializable(stack));
            }
        }

        if (stacks.Count == 0) return false;

        CloseOverflowCrate(serverSession);

        var origin = player.PlayerPosition.Value;
        var crateTransform = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
            serverSession,
            player,
            origin,
            origin,
            offsetX: 2.5,
            offsetZ: 0.0,
            heightAboveSurface: 0.45);

        try
        {
            _lastOverflowCrateEntity = floatingSpawner.TrySpawnContainer(new IFloatingObjectSpawner.ContainerParameters
            {
                Items = stacks,
                Transform = crateTransform,
                ContainerName = "Battle Loadout Crate",
                OverrideDespawnTime = TimeSpan.FromSeconds(180.0)
            });
            return Se2DefinitionHelper.IsEntityActive(_lastOverflowCrateEntity);
        }
        catch
        {
            return false;
        }
    }

    private void CloseOverflowCrate(Session? serverSession)
    {
        if (serverSession is not null && Se2DefinitionHelper.IsEntityActive(_lastOverflowCrateEntity))
        {
            try
            {
                var inv = Se2DefinitionHelper.FindComponentOnEntity<InventoryComponent>(_lastOverflowCrateEntity!);
                inv?.RemoveAllItems();
                Se2DefinitionHelper.SafeCloseServerEntity(serverSession, _lastOverflowCrateEntity);
            }
            catch
            {
            }
        }

        _lastOverflowCrateEntity = null;
    }
}
