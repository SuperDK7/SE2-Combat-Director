namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Keen.Game2.Simulation.GameSystems.AI.NPC;
using Keen.Game2.Simulation.GameSystems.Encounters.Loot;
using Keen.Game2.Simulation.GameSystems.FloatingObjects;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Collections;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Patches vanilla NPC loot tables and loot tiers (§3.4), rebuilds <see cref="DiscreteSampler{T}"/> instances
/// matching Keen's <c>PostInit</c> semantics (including the <c>NoItemProbability</c> bin), and hooks
/// <see cref="NPCSpawnerSessionComponent.NPCDied"/> for optional Boatman richer loot and floating item drops.
/// </summary>
internal sealed class LootDropPatcher
{
    private readonly VanillaDefinitionSnapshotStore _snapshots;
    private readonly HashSet<Entity> _seededNpcs = new();
    private NPCSpawnerSessionComponent? _hookedSpawner;
    private LootDropSettings _activeSettings = BuiltInCombatPresets.VanillaStandard.Loot;
    private bool _avoidSeedingLivingGrenades;
    private Random _rng = new();

    public LootDropPatcher(VanillaDefinitionSnapshotStore snapshots)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
    }

    public void Apply(CombatDirectorProfile profile, Session? serverSession, Random rng, List<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _activeSettings = profile.Loot;
        _avoidSeedingLivingGrenades = !profile.Grenades.EnableNpcGrenades && profile.Grenades.StripVanillaNpcGrenadesWhenDisabled;
        _rng = rng;
        _seededNpcs.Clear();

        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null)
        {
            warnings.Add("DefinitionManager unavailable while applying loot patches.");
            return;
        }

        UpdateDeathHook(
            serverSession,
            profile.Loot.AlsoDropFloatingItems || (profile.Loot.EnableGrenadeLootDrops && _avoidSeedingLivingGrenades));

        if (IsPureVanillaLoot(profile.Loot))
        {
            return;
        }

        var ammoTier = Se2DefinitionHelper.TryGetDef<LootTierDefinition>(dm, Se2DefinitionHelper.VanillaGuids.NpcAmmoLootTier);
        var consTier = Se2DefinitionHelper.TryGetDef<LootTierDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ConsumableLootTier);
        var ftueConsTier = Se2DefinitionHelper.TryGetDef<LootTierDefinition>(dm, Se2DefinitionHelper.VanillaGuids.FtueConsumableLootTier);

        if (consTier is null && ftueConsTier is null)
        {
            warnings.Add("Missing NPC consumable loot tier definitions (standard and FTUE).");
        }

        if (ammoTier is not null && (profile.Loot.AmmoMinStack != 1 || profile.Loot.AmmoMaxStack != 5))
        {
            PatchAmmoTier(ammoTier, profile.Loot);
        }

        if (consTier is not null)
        {
            PatchConsumableTier(consTier, dm, profile.Loot);
        }

        if (ftueConsTier is not null)
        {
            PatchConsumableTier(ftueConsTier, dm, profile.Loot);
        }
    }

    public void ProcessRuntimeTick(Session? serverSession, Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || IsPureVanillaLoot(_activeSettings))
        {
            return;
        }

        var dm = Singleton<DefinitionManager>.Instance;
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        if (dm is null || identities is null)
        {
            return;
        }

        _seededNpcs.RemoveWhere(e => !Se2DefinitionHelper.IsEntityActive(e));

        foreach (var life in Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities))
        {
            var entity = life.Entity;
            if (entity is null || !_seededNpcs.Add(entity))
            {
                continue;
            }

            try
            {
                if (!HasAnyConsumableInInventories(entity, dm))
                {
                    SeedConsumablesIntoLiveNpc(entity, dm, _activeSettings, rng);
                }

                if (_activeSettings.EnableBoatmanRicherLoot && Se2DefinitionHelper.IsBoatmanNpc(dm, entity))
                {
                    Se2DefinitionHelper.TryAddItemToCompatibleInventory(entity, dm, Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall, 1);
                    Se2DefinitionHelper.TryAddItemToCompatibleInventory(entity, dm, Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank, 1);
                    Se2DefinitionHelper.TryAddItemToCompatibleInventory(entity, dm, Se2DefinitionHelper.VanillaGuids.ConsumableSuitBattery, 1);
                    Se2DefinitionHelper.TryAddItemToCompatibleInventory(entity, dm, Se2DefinitionHelper.VanillaGuids.RifleAmmoItem, 3);
                }

                if (_activeSettings.EnableGrenadeLootDrops && !_avoidSeedingLivingGrenades)
                {
                    SeedGrenadeLootIntoNpc(entity, dm, _activeSettings, rng);
                }
            }
            catch (Exception ex)
            {
                BridgeDiagnosticsLogger.Warn("LootDropPatcher", "Error seeding live NPC consumable inventory.", ex);
            }
        }
    }

    public void DetachHooks()
    {
        if (_hookedSpawner is not null)
        {
            _hookedSpawner.NPCDied -= OnNpcDied;
            _hookedSpawner = null;
        }

        _seededNpcs.Clear();
        _activeSettings = BuiltInCombatPresets.VanillaStandard.Loot;
    }

    private void PatchAmmoTier(LootTierDefinition ammoTier, LootDropSettings settings)
    {
        var origItems = _snapshots.GetOriginalOrCurrent<ImmutableArray<LootItemData>>(ammoTier, nameof(LootTierDefinition.Items));
        var minStack = Math.Clamp(settings.AmmoMinStack, 0, 50);
        var maxStack = Math.Clamp(Math.Max(minStack, settings.AmmoMaxStack), minStack, 50);

        var updated = ImmutableArray.CreateBuilder<LootItemData>(origItems.Length);
        foreach (var entry in origItems)
        {
            var copy = entry;
            copy.MinInStack = minStack;
            copy.MaxInStack = maxStack;
            updated.Add(copy);
        }

        _snapshots.SnapshotAndSet(ammoTier, nameof(LootTierDefinition.Items), updated.MoveToImmutable());
        _snapshots.SnapshotMember(ammoTier, nameof(LootTierDefinition.LootSampler));
        SetSampler(ammoTier, BuildLootSampler(ammoTier));
        _snapshots.RegisterPostRestoreAction("LootDropPatcher.AmmoSampler", () => RebuildSamplerWithoutSnapshot(ammoTier));
    }

    private void PatchConsumableTier(LootTierDefinition consTier, DefinitionManager dm, LootDropSettings settings)
    {
        var noItemProb = (float)Math.Clamp(settings.ConsumableNoItemProbability, 0.0, 1.0);
        var minPicks = Math.Clamp(settings.ConsumableMinPicks, 0, 10);
        var maxPicks = Math.Clamp(Math.Max(minPicks, settings.ConsumableMaxPicks), minPicks, 10);

        _snapshots.SnapshotAndSet(consTier, nameof(LootTierDefinition.NoItemProbability), noItemProb);
        _snapshots.SnapshotAndSet(consTier, nameof(LootTierDefinition.MinItemPicks), minPicks);
        _snapshots.SnapshotAndSet(consTier, nameof(LootTierDefinition.MaxItemPicks), maxPicks);

        var origItems = _snapshots.GetOriginalOrCurrent<ImmutableArray<LootItemData>>(consTier, nameof(LootTierDefinition.Items));
        var updated = ImmutableArray.CreateBuilder<LootItemData>(Math.Max(origItems.Length, 3));
        var hasMedkit = false;
        var hasFuel = false;
        var hasBattery = false;

        foreach (var entry in origItems)
        {
            var copy = entry;
            var itemGuid = copy.ItemType?.Guid;
            if (itemGuid == Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall)
            {
                hasMedkit = true;
                copy.Probability = (float)Math.Clamp(settings.MedkitWeight, 0.0, 20.0);
                copy.MinInStack = Math.Clamp(settings.MedkitMinStack, 0, 10);
                copy.MaxInStack = Math.Clamp(Math.Max(copy.MinInStack, settings.MedkitMaxStack), copy.MinInStack, 10);
            }
            else if (itemGuid == Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank)
            {
                hasFuel = true;
                copy.Probability = (float)Math.Clamp(settings.JetpackFuelWeight, 0.0, 20.0);
                copy.MinInStack = Math.Clamp(settings.JetpackFuelMinStack, 0, 10);
                copy.MaxInStack = Math.Clamp(Math.Max(copy.MinInStack, settings.JetpackFuelMaxStack), copy.MinInStack, 10);
            }
            else if (itemGuid == Se2DefinitionHelper.VanillaGuids.ConsumableSuitBattery)
            {
                hasBattery = true;
                copy.Probability = (float)Math.Clamp(settings.SuitBatteryWeight, 0.0, 20.0);
                copy.MinInStack = Math.Clamp(settings.SuitBatteryMinStack, 0, 10);
                copy.MaxInStack = Math.Clamp(Math.Max(copy.MinInStack, settings.SuitBatteryMaxStack), copy.MinInStack, 10);
            }

            updated.Add(copy);
        }

        if (!hasMedkit && Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall) is { } medDef)
        {
            var min = Math.Clamp(settings.MedkitMinStack, 0, 10);
            updated.Add(new LootItemData
            {
                ItemType = medDef,
                Probability = (float)Math.Clamp(settings.MedkitWeight, 0.0, 20.0),
                MinInStack = min,
                MaxInStack = Math.Clamp(Math.Max(min, settings.MedkitMaxStack), min, 10)
            });
        }

        if (!hasFuel && Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank) is { } fuelDef)
        {
            var min = Math.Clamp(settings.JetpackFuelMinStack, 0, 10);
            updated.Add(new LootItemData
            {
                ItemType = fuelDef,
                Probability = (float)Math.Clamp(settings.JetpackFuelWeight, 0.0, 20.0),
                MinInStack = min,
                MaxInStack = Math.Clamp(Math.Max(min, settings.JetpackFuelMaxStack), min, 10)
            });
        }

        if (!hasBattery && Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ConsumableSuitBattery) is { } batDef)
        {
            var min = Math.Clamp(settings.SuitBatteryMinStack, 0, 10);
            updated.Add(new LootItemData
            {
                ItemType = batDef,
                Probability = (float)Math.Clamp(settings.SuitBatteryWeight, 0.0, 20.0),
                MinInStack = min,
                MaxInStack = Math.Clamp(Math.Max(min, settings.SuitBatteryMaxStack), min, 10)
            });
        }

        _snapshots.SnapshotAndSet(consTier, nameof(LootTierDefinition.Items), updated.MoveToImmutable());
        _snapshots.SnapshotMember(consTier, nameof(LootTierDefinition.LootSampler));
        SetSampler(consTier, BuildLootSampler(consTier));
        _snapshots.RegisterPostRestoreAction($"LootDropPatcher.ConsumableSampler.{consTier.Guid:N}", () => RebuildSamplerWithoutSnapshot(consTier));
    }

    private static bool HasAnyConsumableInInventories(Entity npcEntity, DefinitionManager dm)
    {
        var probeItem = Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall)
            ?? Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank)
            ?? Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ConsumableSuitBattery);
        if (probeItem is null)
        {
            return false;
        }

        foreach (var inv in Se2DefinitionHelper.FindAllComponentsOnEntity<InventoryComponent>(npcEntity))
        {
            try
            {
                if (InventoryComponent.IsItemCompatibleWithInventory(probeItem.Type, inv.StaticWhitelistedTypes) && inv.HasAnyItem())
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

    private static void SeedConsumablesIntoLiveNpc(Entity npcEntity, DefinitionManager dm, LootDropSettings settings, Random rng)
    {
        var noItemProb = Math.Clamp(settings.ConsumableNoItemProbability, 0.0, 1.0);
        var minPicks = Math.Clamp(settings.ConsumableMinPicks, 0, 10);
        var maxPicks = Math.Clamp(Math.Max(minPicks, settings.ConsumableMaxPicks), minPicks, 10);
        if (maxPicks <= 0)
        {
            return;
        }

        var wMed = Math.Max(0.0, settings.MedkitWeight);
        var wFuel = Math.Max(0.0, settings.JetpackFuelWeight);
        var wBatt = Math.Max(0.0, settings.SuitBatteryWeight);
        var totalWeight = wMed + wFuel + wBatt;
        if (totalWeight <= 1e-6)
        {
            return;
        }

        var picks = rng.Next(minPicks, maxPicks + 1);
        for (var i = 0; i < picks; i++)
        {
            if (noItemProb > 0.0 && rng.NextDouble() < noItemProb)
            {
                continue;
            }

            var roll = rng.NextDouble() * totalWeight;
            Guid guid;
            int minStack;
            int maxStack;
            if (roll < wMed)
            {
                guid = Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall;
                minStack = Math.Clamp(settings.MedkitMinStack, 0, 10);
                maxStack = Math.Clamp(Math.Max(minStack, settings.MedkitMaxStack), minStack, 10);
            }
            else if (roll < wMed + wFuel)
            {
                guid = Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank;
                minStack = Math.Clamp(settings.JetpackFuelMinStack, 0, 10);
                maxStack = Math.Clamp(Math.Max(minStack, settings.JetpackFuelMaxStack), minStack, 10);
            }
            else
            {
                guid = Se2DefinitionHelper.VanillaGuids.ConsumableSuitBattery;
                minStack = Math.Clamp(settings.SuitBatteryMinStack, 0, 10);
                maxStack = Math.Clamp(Math.Max(minStack, settings.SuitBatteryMaxStack), minStack, 10);
            }

            var amount = maxStack > minStack ? rng.Next(minStack, maxStack + 1) : minStack;
            if (amount > 0)
            {
                Se2DefinitionHelper.TryAddItemToCompatibleInventory(npcEntity, dm, guid, amount);
            }
        }
    }

    private void UpdateDeathHook(Session? serverSession, bool shouldHook)
    {
        var currentSpawner = serverSession is not null
            ? Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(serverSession)
            : null;

        if (!shouldHook || !ReferenceEquals(_hookedSpawner, currentSpawner))
        {
            if (_hookedSpawner is not null)
            {
                _hookedSpawner.NPCDied -= OnNpcDied;
                _hookedSpawner = null;
            }
        }

        if (shouldHook && currentSpawner is not null && _hookedSpawner is null)
        {
            currentSpawner.NPCDied += OnNpcDied;
            _hookedSpawner = currentSpawner;
        }
    }

    private void OnNpcDied(string groupName, Entity npcEntity)
    {
        if (!Se2DefinitionHelper.IsEntityActive(npcEntity)) return;

        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return;

        try
        {
            var shouldDropConsumable = _activeSettings.AlsoDropFloatingItems;
            var shouldDropDeadGrenade = _activeSettings.EnableGrenadeLootDrops && _avoidSeedingLivingGrenades;
            if ((shouldDropConsumable || shouldDropDeadGrenade) &&
                Se2WorldContextScanner.TryReadWorldTransform(npcEntity, out var wt))
            {
                var server = Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());
                var floatingSpawner = Se2WorldContextScanner.TryFindComponent<FloatingObjectSpawnerSessionComponent>(server);
                var dropItem = shouldDropConsumable ? PickFloatingBonusItem(dm) : null;
                if (floatingSpawner is not null && dropItem is not null)
                {
                    SpawnFloatingItem(floatingSpawner, dropItem, FixedPoint.One, wt);
                }

                if (floatingSpawner is not null && shouldDropDeadGrenade)
                {
                    var fragMax = Math.Clamp(_activeSettings.FragGrenadeLootMaxStack, 0, 10);
                    if (fragMax > 0 &&
                        _rng.NextDouble() < 0.45 &&
                        Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, Se2DefinitionHelper.VanillaGuids.FragGrenadeItemDef) is { } fragDef)
                    {
                        var qty = FixedPoint.MultiplySafe(FixedPoint.One, _rng.Next(1, fragMax + 1));
                        SpawnFloatingItem(floatingSpawner, fragDef, qty, wt);
                    }

                    var flashMax = Math.Clamp(_activeSettings.FlashbangLootMaxStack, 0, 10);
                    if (flashMax > 0 &&
                        _rng.NextDouble() < 0.30 &&
                        Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, Se2DefinitionHelper.VanillaGuids.FlashGrenadeItemDef) is { } flashDef)
                    {
                        var qty = FixedPoint.MultiplySafe(FixedPoint.One, _rng.Next(1, flashMax + 1));
                        SpawnFloatingItem(floatingSpawner, flashDef, qty, wt);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("LootDropPatcher", $"Error processing OnNpcDied bonus loot ({groupName}).", ex);
        }
    }

    private void SpawnFloatingItem(IFloatingObjectSpawner floatingSpawner, ItemDefinition itemDef, FixedPoint amount, WorldTransform wt)
    {
        var spawnPos = wt.Position + new Vector3D(0.0, 0.9, 0.0);
        var dropTransform = new WorldTransform(spawnPos, wt.Orientation);
        floatingSpawner.SpawnItem(new IFloatingObjectSpawner.Parameters
        {
            Stack = new ItemStack(itemDef, amount),
            Transform = dropTransform,
            LinearVelocity = new Vector3((float)(_rng.NextDouble() - 0.5) * 1.5f, 1.5f, (float)(_rng.NextDouble() - 0.5) * 1.5f),
            AngularVelocity = Vector3.Zero
        });
    }

    private static void SeedGrenadeLootIntoNpc(Entity npcEntity, DefinitionManager dm, LootDropSettings settings, Random rng)
    {
        var isBoatman = Se2DefinitionHelper.IsBoatmanNpc(dm, npcEntity);
        var fragMax = Math.Clamp(settings.FragGrenadeLootMaxStack, 0, 10);
        if (fragMax > 0 && rng.NextDouble() < (isBoatman ? 0.65 : 0.40))
        {
            Se2DefinitionHelper.TryAddItemToCompatibleInventory(
                npcEntity,
                dm,
                Se2DefinitionHelper.VanillaGuids.FragGrenadeItemDef,
                rng.Next(1, fragMax + 1));
        }

        var flashMax = Math.Clamp(settings.FlashbangLootMaxStack, 0, 10);
        if (flashMax > 0 && rng.NextDouble() < (isBoatman ? 0.45 : 0.25))
        {
            Se2DefinitionHelper.TryAddItemToCompatibleInventory(
                npcEntity,
                dm,
                Se2DefinitionHelper.VanillaGuids.FlashGrenadeItemDef,
                rng.Next(1, flashMax + 1));
        }
    }

    private ItemDefinition? PickFloatingBonusItem(DefinitionManager dm)
    {
        var wMed = Math.Max(0.0, _activeSettings.MedkitWeight);
        var wFuel = Math.Max(0.0, _activeSettings.JetpackFuelWeight);
        var wBatt = Math.Max(0.0, _activeSettings.SuitBatteryWeight);
        var total = wMed + wFuel + wBatt;

        Guid guid;
        if (total <= 1e-6)
        {
            guid = Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall;
        }
        else
        {
            var roll = _rng.NextDouble() * total;
            if (roll < wMed) guid = Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall;
            else if (roll < wMed + wFuel) guid = Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank;
            else guid = Se2DefinitionHelper.VanillaGuids.ConsumableSuitBattery;
        }

        return Se2DefinitionHelper.TryGetDef<ItemDefinition>(dm, guid);
    }

    private static DiscreteSampler<SampledLootItem> BuildLootSampler(LootTierDefinition tier)
    {
        var entries = new List<(float Probability, SampledLootItem Item)>();
        var totalItemWeight = 0f;

        foreach (var item in tier.Items)
        {
            if (item.Probability > 0f && item.ItemType is not null)
            {
                totalItemWeight += item.Probability;
            }
        }

        // Preserve Keen's PostInit bin structure: NoItemProbability sits first, even if weight is 0 when items are empty.
        if (tier.NoItemProbability > 0f || totalItemWeight <= 0f)
        {
            entries.Add((totalItemWeight <= 0f ? Math.Max(1f, tier.NoItemProbability) : tier.NoItemProbability, default));
        }

        foreach (var item in tier.Items)
        {
            if (item.Probability > 0f && item.ItemType is not null)
            {
                entries.Add((item.Probability, new SampledLootItem
                {
                    Item = item.ItemType,
                    MinInStack = Math.Max(0, item.MinInStack),
                    MaxInStack = Math.Max(item.MinInStack, item.MaxInStack)
                }));
            }
        }

        return new DiscreteSampler<SampledLootItem>(entries);
    }

    private static void RebuildSamplerWithoutSnapshot(LootTierDefinition tier) => SetSampler(tier, BuildLootSampler(tier));

    private static void SetSampler(LootTierDefinition tier, DiscreteSampler<SampledLootItem> sampler) =>
        BridgeReflectionHelpers.SetMemberValue(tier, nameof(LootTierDefinition.LootSampler), sampler);

    private static bool IsPureVanillaLoot(LootDropSettings loot) =>
        loot.PresetMode == LootPresetMode.Vanilla &&
        loot.AmmoMinStack == 1 &&
        loot.AmmoMaxStack == 5 &&
        Math.Abs(loot.ConsumableNoItemProbability - 0.7) < 0.005 &&
        loot.ConsumableMinPicks == 0 &&
        loot.ConsumableMaxPicks == 1 &&
        Math.Abs(loot.MedkitWeight - 1.0) < 0.005 &&
        loot.MedkitMinStack == 0 &&
        loot.MedkitMaxStack == 1 &&
        Math.Abs(loot.JetpackFuelWeight - 1.0) < 0.005 &&
        loot.JetpackFuelMinStack == 0 &&
        loot.JetpackFuelMaxStack == 1 &&
        Math.Abs(loot.SuitBatteryWeight - 1.0) < 0.005 &&
        loot.SuitBatteryMinStack == 0 &&
        loot.SuitBatteryMaxStack == 1 &&
        !loot.EnableBoatmanRicherLoot &&
        !loot.AlsoDropFloatingItems &&
        !loot.EnableGrenadeLootDrops &&
        !loot.EnableBlockSchematicRewards;
}
