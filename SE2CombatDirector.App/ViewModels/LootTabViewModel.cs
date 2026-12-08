using CommunityToolkit.Mvvm.Input;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// ViewModel for the <c>Loot</c> tab controlling NPC backpack ammo/consumable tiers, Boatman bonuses,
/// optional secondary ground item drops (Q7), and contested Supply Drops (D6-3).
/// </summary>
public sealed class LootTabViewModel : SettingsSectionViewModelBase
{
    private LootPresetMode _presetMode = LootPresetMode.Vanilla;
    private int _ammoMinStack = 1;
    private int _ammoMaxStack = 5;
    private double _consumableNoItemProbability = 0.7;
    private int _consumableMinPicks;
    private int _consumableMaxPicks = 1;
    private double _medkitWeight = 1.0;
    private int _medkitMinStack;
    private int _medkitMaxStack = 1;
    private double _jetpackFuelWeight = 1.0;
    private int _jetpackFuelMinStack;
    private int _jetpackFuelMaxStack = 1;
    private double _suitBatteryWeight = 1.0;
    private int _suitBatteryMinStack;
    private int _suitBatteryMaxStack = 1;
    private bool _enableBoatmanRicherLoot;
    private bool _alsoDropFloatingItems;
    private double _floatingAutoPickupRadiusMeters;
    private bool _enableGrenadeLootDrops;
    private int _fragGrenadeLootMaxStack = 1;
    private int _flashbangLootMaxStack = 1;
    private bool _enableBlockSchematicRewards;
    private double _blockSchematicRewardChancePercent = 20.0;

    private bool _supplyDropsEnabled;
    private double _supplyDropSignalHoverHeightMeters = 3.5;
    private double _supplyDropNpcContestRadiusMeters = 85.0;
    private double _supplyDropMinDistanceMeters = 45.0;
    private double _supplyDropMaxDistanceMeters = 95.0;
    private double _supplyDropFireBurnDurationSeconds = 90.0;

    public LootTabViewModel(BridgeConnectionViewModel? bridge = null)
    {
        Bridge = bridge;
        if (Bridge is not null)
        {
            Bridge.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(BridgeConnectionViewModel.SpawnSupplyDropToolTip)
                    or nameof(BridgeConnectionViewModel.IsConnected)
                    or nameof(BridgeConnectionViewModel.IsInWorld))
                {
                    OnPropertyChanged(nameof(SpawnSupplyDropToolTip));
                }
            };
        }

        var supplyDefaults = new SupplyDropSettings();

        ConsumableNoItemProbabilityStat = RegisterFixedStat(
            "No-Consumable Probability",
            "",
            "Chance (0 to 1) that an enemy backpack rolls zero bonus consumables. Lower values drop more supplies.",
            _consumableNoItemProbability,
            0.0, 1.0,
            tickStep: 0.05,
            hardMin: 0.0,
            hardMax: 1.0,
            decimalPlaces: 2,
            onValueChanged: v =>
            {
                var clamped = Math.Clamp(Math.Round(v, 2), 0.0, 1.0);
                if (SetProperty(ref _consumableNoItemProbability, clamped, nameof(ConsumableNoItemProbability)))
                {
                    MarkCustomIfInteractive();
                    OnPropertyChanged(nameof(LootSummaryText));
                }
            });

        FloatingAutoPickupRadiusStat = RegisterFixedStat(
            "Ground Auto-Pickup Radius",
            "m",
            "Radius around the player where floating ground items auto-collect when optional ground drops are enabled.",
            _floatingAutoPickupRadiusMeters,
            0.0, 15.0,
            tickStep: 0.5,
            hardMin: 0.0,
            decimalPlaces: 1,
            onValueChanged: v =>
            {
                var clamped = Math.Max(0.0, Math.Round(v, 1));
                if (SetProperty(ref _floatingAutoPickupRadiusMeters, clamped, nameof(FloatingAutoPickupRadiusMeters)))
                {
                    MarkCustomIfInteractive();
                    OnPropertyChanged(nameof(LootSummaryText));
                }
            });

        SupplyDropIntervalMinutes = RegisterStat(
            "Supply Drop Interval",
            "min",
            "Time between automatic contested supply crate deployments.",
            supplyDefaults.IntervalMinutes,
            1.0, 30.0, tickStep: 0.5, hardMin: 0.25, decimalPlaces: 1);

        SupplyDropSignalHoverHeightStat = RegisterFixedStat(
            "Beacon Hover Height",
            "m",
            "Height above ground for the smoke/flare column and HUD SUPPLY DROP marker (1–25 m).",
            _supplyDropSignalHoverHeightMeters,
            1.0, 15.0,
            tickStep: 0.5,
            hardMin: 1.0,
            hardMax: 25.0,
            decimalPlaces: 1,
            onValueChanged: v =>
            {
                var clamped = Math.Clamp(Math.Round(v, 1), 1.0, 25.0);
                SetProperty(ref _supplyDropSignalHoverHeightMeters, clamped, nameof(SupplyDropSignalHoverHeightMeters));
            });

        SupplyDropNpcContestRadiusStat = RegisterFixedStat(
            "NPC Interception Radius",
            "m",
            "Distance within which hostile patrols race to steal the crate and gain 1.5× Virtual HP.",
            _supplyDropNpcContestRadiusMeters,
            0.0, 250.0,
            tickStep: 5.0,
            hardMin: 0.0,
            hardMax: 350.0,
            decimalPlaces: 0,
            onValueChanged: v =>
            {
                var clamped = Math.Clamp(Math.Round(v, 0), 0.0, 350.0);
                SetProperty(ref _supplyDropNpcContestRadiusMeters, clamped, nameof(SupplyDropNpcContestRadiusMeters));
            });

        SupplyDropFireBurnDurationStat = RegisterFixedStat(
            "Single Fire Burn & Despawn",
            "s",
            "How long the single non-repeating signal fire burns before extinguishing and despawning the crate (default 90 s; despawns immediately if looted empty).",
            _supplyDropFireBurnDurationSeconds,
            30.0, 300.0,
            tickStep: 15.0,
            hardMin: 10.0,
            hardMax: 600.0,
            decimalPlaces: 0,
            onValueChanged: v =>
            {
                var clamped = Math.Clamp(Math.Round(v, 0), 10.0, 600.0);
                SetProperty(ref _supplyDropFireBurnDurationSeconds, clamped, nameof(SupplyDropFireBurnDurationSeconds));
            });

        BlockSchematicRewardChanceStat = RegisterFixedStat(
            "T2/T3 Schematic Drop Chance",
            "%",
            "Percentage chance for high-value T2/T3 block research schematics inside Boatman drops & supply/expedition crates.",
            _blockSchematicRewardChancePercent,
            0.0, 100.0, tickStep: 5.0, hardMin: 0.0, hardMax: 100.0, decimalPlaces: 0,
            onValueChanged: v =>
            {
                var clamped = Math.Clamp(Math.Round(v, 0), 0.0, 100.0);
                if (SetProperty(ref _blockSchematicRewardChancePercent, clamped, nameof(BlockSchematicRewardChancePercent)))
                {
                    MarkCustomIfInteractive();
                    OnPropertyChanged(nameof(LootSummaryText));
                }
            });
    }

    public BridgeConnectionViewModel? Bridge { get; }

    public IRelayCommand? SpawnSupplyDropNowCommand => Bridge?.SpawnSupplyDropNowCommand;

    public string SpawnSupplyDropToolTip =>
        Bridge?.SpawnSupplyDropToolTip ?? "Deploy a contested Supply Drop crate near the player when connected to SE2.";

    public override string SectionKey => "loot";

    public override string NavigationTitle => "Loot";

    public override string PageSubtitle => "Balance enemy backpack ammo rolls, consumable drop weights, and elite bonus loot.";

    public override string IconKey => "IconLootCrate";

    public override string? StatusBadgeText => PresetMode switch
    {
        LootPresetMode.Vanilla => SupplyDropsEnabled ? "Drops ON" : null,
        LootPresetMode.Generous => "Generous",
        LootPresetMode.SupplyLine => "Supply Line",
        _ => "Custom"
    };

    public StatSettingViewModel ConsumableNoItemProbabilityStat { get; }

    public StatSettingViewModel FloatingAutoPickupRadiusStat { get; }

    public StatSettingViewModel SupplyDropIntervalMinutes { get; }

    public StatSettingViewModel SupplyDropSignalHoverHeightStat { get; }

    public StatSettingViewModel SupplyDropNpcContestRadiusStat { get; }

    public StatSettingViewModel BlockSchematicRewardChanceStat { get; }

    public IReadOnlyList<EnumOption<LootPresetMode>> LootPresetModes { get; } =
    [
        new(LootPresetMode.Vanilla, "Vanilla"),
        new(LootPresetMode.Generous, "Generous"),
        new(LootPresetMode.SupplyLine, "Supply Line"),
        new(LootPresetMode.Custom, "Custom")
    ];

    public LootPresetMode PresetMode
    {
        get => _presetMode;
        set
        {
            if (!SetProperty(ref _presetMode, value))
            {
                return;
            }

            if (!IsLoading && value != LootPresetMode.Custom)
            {
                var preset = BuiltInCombatPresets.CreateLootPreset(value);
                RunWhileLoading(() => ApplyFieldsFrom(preset with { PresetMode = value }));
            }

            OnPropertyChanged(nameof(LootSummaryText));
            RaiseChanged();
        }
    }

    public int AmmoMinStack
    {
        get => _ammoMinStack;
        set => UpdateMinInt(ref _ammoMinStack, ref _ammoMaxStack, value, nameof(AmmoMinStack), nameof(AmmoMaxStack));
    }

    public int AmmoMaxStack
    {
        get => _ammoMaxStack;
        set => UpdateMaxInt(ref _ammoMinStack, ref _ammoMaxStack, value, nameof(AmmoMinStack), nameof(AmmoMaxStack));
    }

    public double ConsumableNoItemProbability
    {
        get => _consumableNoItemProbability;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 2), 0.0, 1.0);
            if (!SetProperty(ref _consumableNoItemProbability, clamped))
            {
                return;
            }

            ConsumableNoItemProbabilityStat.Load(StatSetting.Fixed(clamped));
            MarkCustomIfInteractive();
            OnPropertyChanged(nameof(LootSummaryText));
            RaiseChanged();
        }
    }

    public int ConsumableMinPicks
    {
        get => _consumableMinPicks;
        set => UpdateMinInt(ref _consumableMinPicks, ref _consumableMaxPicks, value, nameof(ConsumableMinPicks), nameof(ConsumableMaxPicks));
    }

    public int ConsumableMaxPicks
    {
        get => _consumableMaxPicks;
        set => UpdateMaxInt(ref _consumableMinPicks, ref _consumableMaxPicks, value, nameof(ConsumableMinPicks), nameof(ConsumableMaxPicks));
    }

    public double MedkitWeight
    {
        get => _medkitWeight;
        set => UpdateCustomField(ref _medkitWeight, Math.Max(0.0, Math.Round(value, 2)));
    }

    public int MedkitMinStack
    {
        get => _medkitMinStack;
        set => UpdateMinInt(ref _medkitMinStack, ref _medkitMaxStack, value, nameof(MedkitMinStack), nameof(MedkitMaxStack));
    }

    public int MedkitMaxStack
    {
        get => _medkitMaxStack;
        set => UpdateMaxInt(ref _medkitMinStack, ref _medkitMaxStack, value, nameof(MedkitMinStack), nameof(MedkitMaxStack));
    }

    public double JetpackFuelWeight
    {
        get => _jetpackFuelWeight;
        set => UpdateCustomField(ref _jetpackFuelWeight, Math.Max(0.0, Math.Round(value, 2)));
    }

    public int JetpackFuelMinStack
    {
        get => _jetpackFuelMinStack;
        set => UpdateMinInt(ref _jetpackFuelMinStack, ref _jetpackFuelMaxStack, value, nameof(JetpackFuelMinStack), nameof(JetpackFuelMaxStack));
    }

    public int JetpackFuelMaxStack
    {
        get => _jetpackFuelMaxStack;
        set => UpdateMaxInt(ref _jetpackFuelMinStack, ref _jetpackFuelMaxStack, value, nameof(JetpackFuelMinStack), nameof(JetpackFuelMaxStack));
    }

    public double SuitBatteryWeight
    {
        get => _suitBatteryWeight;
        set => UpdateCustomField(ref _suitBatteryWeight, Math.Max(0.0, Math.Round(value, 2)));
    }

    public int SuitBatteryMinStack
    {
        get => _suitBatteryMinStack;
        set => UpdateMinInt(ref _suitBatteryMinStack, ref _suitBatteryMaxStack, value, nameof(SuitBatteryMinStack), nameof(SuitBatteryMaxStack));
    }

    public int SuitBatteryMaxStack
    {
        get => _suitBatteryMaxStack;
        set => UpdateMaxInt(ref _suitBatteryMinStack, ref _suitBatteryMaxStack, value, nameof(SuitBatteryMinStack), nameof(SuitBatteryMaxStack));
    }

    public bool EnableBoatmanRicherLoot
    {
        get => _enableBoatmanRicherLoot;
        set => UpdateCustomField(ref _enableBoatmanRicherLoot, value);
    }

    public bool AlsoDropFloatingItems
    {
        get => _alsoDropFloatingItems;
        set => UpdateCustomField(ref _alsoDropFloatingItems, value);
    }

    public double FloatingAutoPickupRadiusMeters
    {
        get => _floatingAutoPickupRadiusMeters;
        set
        {
            var clamped = Math.Max(0.0, Math.Round(value, 1));
            if (!SetProperty(ref _floatingAutoPickupRadiusMeters, clamped))
            {
                return;
            }

            FloatingAutoPickupRadiusStat.Load(StatSetting.Fixed(clamped));
            MarkCustomIfInteractive();
            OnPropertyChanged(nameof(LootSummaryText));
            RaiseChanged();
        }
    }

    public bool EnableGrenadeLootDrops
    {
        get => _enableGrenadeLootDrops;
        set => UpdateCustomField(ref _enableGrenadeLootDrops, value);
    }

    public int FragGrenadeLootMaxStack
    {
        get => _fragGrenadeLootMaxStack;
        set => UpdateCustomField(ref _fragGrenadeLootMaxStack, Math.Clamp(value, 0, 10));
    }

    public int FlashbangLootMaxStack
    {
        get => _flashbangLootMaxStack;
        set => UpdateCustomField(ref _flashbangLootMaxStack, Math.Clamp(value, 0, 10));
    }

    public bool EnableBlockSchematicRewards
    {
        get => _enableBlockSchematicRewards;
        set => UpdateCustomField(ref _enableBlockSchematicRewards, value);
    }

    public double BlockSchematicRewardChancePercent
    {
        get => _blockSchematicRewardChancePercent;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 0), 0.0, 100.0);
            if (!SetProperty(ref _blockSchematicRewardChancePercent, clamped))
            {
                return;
            }

            BlockSchematicRewardChanceStat.Load(StatSetting.Fixed(clamped));
            MarkCustomIfInteractive();
            OnPropertyChanged(nameof(LootSummaryText));
            RaiseChanged();
        }
    }

    public bool SupplyDropsEnabled
    {
        get => _supplyDropsEnabled;
        set => SetSectionProperty(ref _supplyDropsEnabled, value);
    }

    public double SupplyDropSignalHoverHeightMeters
    {
        get => _supplyDropSignalHoverHeightMeters;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 1), 1.0, 25.0);
            if (SetSectionProperty(ref _supplyDropSignalHoverHeightMeters, clamped))
            {
                SupplyDropSignalHoverHeightStat.Load(StatSetting.Fixed(clamped));
            }
        }
    }

    public double SupplyDropNpcContestRadiusMeters
    {
        get => _supplyDropNpcContestRadiusMeters;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 0), 0.0, 350.0);
            if (SetSectionProperty(ref _supplyDropNpcContestRadiusMeters, clamped))
            {
                SupplyDropNpcContestRadiusStat.Load(StatSetting.Fixed(clamped));
            }
        }
    }

    public double SupplyDropMinDistanceMeters
    {
        get => _supplyDropMinDistanceMeters;
        set
        {
            var clamped = Math.Max(10.0, Math.Round(value, 1));
            if (SetSectionProperty(ref _supplyDropMinDistanceMeters, clamped) && _supplyDropMaxDistanceMeters < clamped)
            {
                _supplyDropMaxDistanceMeters = clamped;
                OnPropertyChanged(nameof(SupplyDropMaxDistanceMeters));
            }
        }
    }

    public double SupplyDropMaxDistanceMeters
    {
        get => _supplyDropMaxDistanceMeters;
        set
        {
            var clamped = Math.Max(10.0, Math.Round(value, 1));
            if (SetSectionProperty(ref _supplyDropMaxDistanceMeters, clamped) && _supplyDropMinDistanceMeters > clamped)
            {
                _supplyDropMinDistanceMeters = clamped;
                OnPropertyChanged(nameof(SupplyDropMinDistanceMeters));
            }
        }
    }

    public StatSettingViewModel SupplyDropFireBurnDurationStat { get; }

    public double SupplyDropFireBurnDurationSeconds
    {
        get => _supplyDropFireBurnDurationSeconds;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 0), 10.0, 600.0);
            if (SetSectionProperty(ref _supplyDropFireBurnDurationSeconds, clamped))
            {
                SupplyDropFireBurnDurationStat.Load(StatSetting.Fixed(clamped));
            }
        }
    }

    public string LootSummaryText =>
        $"Ammo: {AmmoMinStack}–{AmmoMaxStack} mag(s) | Consumables: {ConsumableMinPicks}–{ConsumableMaxPicks} pick(s) ({Math.Round((1.0 - ConsumableNoItemProbability) * 100.0):0}% drop chance)";

    public void LoadFrom(LootDropSettings settings, SupplyDropSettings? supplyDrops = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        RunWhileLoading(() =>
        {
            ApplyFieldsFrom(settings);
            if (supplyDrops is not null)
            {
                SupplyDropsEnabled = supplyDrops.Enabled;
                SupplyDropIntervalMinutes.Load(supplyDrops.IntervalMinutes);
                SupplyDropSignalHoverHeightMeters = supplyDrops.SignalHoverHeightMeters;
                SupplyDropNpcContestRadiusMeters = supplyDrops.NpcContestRadiusMeters;
                SupplyDropMinDistanceMeters = supplyDrops.DropMinDistanceMeters;
                SupplyDropMaxDistanceMeters = supplyDrops.DropMaxDistanceMeters;
                SupplyDropFireBurnDurationSeconds = supplyDrops.FireBurnDurationSeconds;
            }
        });
        OnPropertyChanged(nameof(LootSummaryText));
    }

    public SupplyDropSettings BuildSupplyDropSettings() => new()
    {
        Enabled = SupplyDropsEnabled,
        IntervalMinutes = SupplyDropIntervalMinutes.ToStatSetting(),
        SignalHoverHeightMeters = SupplyDropSignalHoverHeightMeters,
        NpcContestRadiusMeters = SupplyDropNpcContestRadiusMeters,
        DropMinDistanceMeters = SupplyDropMinDistanceMeters,
        DropMaxDistanceMeters = SupplyDropMaxDistanceMeters,
        FireBurnDurationSeconds = SupplyDropFireBurnDurationSeconds
    };

    public LootDropSettings BuildSettings() => new()
    {
        PresetMode = PresetMode,
        AmmoMinStack = AmmoMinStack,
        AmmoMaxStack = AmmoMaxStack,
        ConsumableNoItemProbability = ConsumableNoItemProbability,
        ConsumableMinPicks = ConsumableMinPicks,
        ConsumableMaxPicks = ConsumableMaxPicks,
        MedkitWeight = MedkitWeight,
        MedkitMinStack = MedkitMinStack,
        MedkitMaxStack = MedkitMaxStack,
        JetpackFuelWeight = JetpackFuelWeight,
        JetpackFuelMinStack = JetpackFuelMinStack,
        JetpackFuelMaxStack = JetpackFuelMaxStack,
        SuitBatteryWeight = SuitBatteryWeight,
        SuitBatteryMinStack = SuitBatteryMinStack,
        SuitBatteryMaxStack = SuitBatteryMaxStack,
        EnableBoatmanRicherLoot = EnableBoatmanRicherLoot,
        AlsoDropFloatingItems = AlsoDropFloatingItems,
        FloatingAutoPickupRadiusMeters = FloatingAutoPickupRadiusMeters,
        EnableGrenadeLootDrops = EnableGrenadeLootDrops,
        FragGrenadeLootMaxStack = FragGrenadeLootMaxStack,
        FlashbangLootMaxStack = FlashbangLootMaxStack,
        EnableBlockSchematicRewards = EnableBlockSchematicRewards,
        BlockSchematicRewardChancePercent = BlockSchematicRewardChancePercent
    };

    private void ApplyFieldsFrom(LootDropSettings s)
    {
        _presetMode = s.PresetMode;
        OnPropertyChanged(nameof(PresetMode));

        SetProperty(ref _ammoMinStack, s.AmmoMinStack, nameof(AmmoMinStack));
        SetProperty(ref _ammoMaxStack, s.AmmoMaxStack, nameof(AmmoMaxStack));
        SetProperty(ref _consumableNoItemProbability, s.ConsumableNoItemProbability, nameof(ConsumableNoItemProbability));
        ConsumableNoItemProbabilityStat.Load(StatSetting.Fixed(s.ConsumableNoItemProbability));
        SetProperty(ref _consumableMinPicks, s.ConsumableMinPicks, nameof(ConsumableMinPicks));
        SetProperty(ref _consumableMaxPicks, s.ConsumableMaxPicks, nameof(ConsumableMaxPicks));
        SetProperty(ref _medkitWeight, s.MedkitWeight, nameof(MedkitWeight));
        SetProperty(ref _medkitMinStack, s.MedkitMinStack, nameof(MedkitMinStack));
        SetProperty(ref _medkitMaxStack, s.MedkitMaxStack, nameof(MedkitMaxStack));
        SetProperty(ref _jetpackFuelWeight, s.JetpackFuelWeight, nameof(JetpackFuelWeight));
        SetProperty(ref _jetpackFuelMinStack, s.JetpackFuelMinStack, nameof(JetpackFuelMinStack));
        SetProperty(ref _jetpackFuelMaxStack, s.JetpackFuelMaxStack, nameof(JetpackFuelMaxStack));
        SetProperty(ref _suitBatteryWeight, s.SuitBatteryWeight, nameof(SuitBatteryWeight));
        SetProperty(ref _suitBatteryMinStack, s.SuitBatteryMinStack, nameof(SuitBatteryMinStack));
        SetProperty(ref _suitBatteryMaxStack, s.SuitBatteryMaxStack, nameof(SuitBatteryMaxStack));
        SetProperty(ref _enableBoatmanRicherLoot, s.EnableBoatmanRicherLoot, nameof(EnableBoatmanRicherLoot));
        SetProperty(ref _alsoDropFloatingItems, s.AlsoDropFloatingItems, nameof(AlsoDropFloatingItems));
        SetProperty(ref _floatingAutoPickupRadiusMeters, s.FloatingAutoPickupRadiusMeters, nameof(FloatingAutoPickupRadiusMeters));
        FloatingAutoPickupRadiusStat.Load(StatSetting.Fixed(s.FloatingAutoPickupRadiusMeters));
        SetProperty(ref _enableGrenadeLootDrops, s.EnableGrenadeLootDrops, nameof(EnableGrenadeLootDrops));
        SetProperty(ref _fragGrenadeLootMaxStack, s.FragGrenadeLootMaxStack, nameof(FragGrenadeLootMaxStack));
        SetProperty(ref _flashbangLootMaxStack, s.FlashbangLootMaxStack, nameof(FlashbangLootMaxStack));
        SetProperty(ref _enableBlockSchematicRewards, s.EnableBlockSchematicRewards, nameof(EnableBlockSchematicRewards));
        SetProperty(ref _blockSchematicRewardChancePercent, s.BlockSchematicRewardChancePercent, nameof(BlockSchematicRewardChancePercent));
        BlockSchematicRewardChanceStat.Load(StatSetting.Fixed(s.BlockSchematicRewardChancePercent));
    }

    private void UpdateMinInt(ref int minField, ref int maxField, int rawValue, string minProp, string maxProp)
    {
        var clamped = Math.Max(0, rawValue);
        if (!SetProperty(ref minField, clamped, minProp))
        {
            return;
        }

        if (maxField < clamped)
        {
            maxField = clamped;
            OnPropertyChanged(maxProp);
        }

        MarkCustomIfInteractive();
        OnPropertyChanged(nameof(LootSummaryText));
        RaiseChanged();
    }

    private void UpdateMaxInt(ref int minField, ref int maxField, int rawValue, string minProp, string maxProp)
    {
        var clamped = Math.Max(0, rawValue);
        if (!SetProperty(ref maxField, clamped, maxProp))
        {
            return;
        }

        if (minField > clamped)
        {
            minField = clamped;
            OnPropertyChanged(minProp);
        }

        MarkCustomIfInteractive();
        OnPropertyChanged(nameof(LootSummaryText));
        RaiseChanged();
    }

    private void UpdateCustomField<T>(ref T field, T newValue, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (!SetProperty(ref field, newValue, propertyName))
        {
            return;
        }

        MarkCustomIfInteractive();
        OnPropertyChanged(nameof(LootSummaryText));
        RaiseChanged();
    }

    private void MarkCustomIfInteractive()
    {
        if (!IsLoading && _presetMode != LootPresetMode.Custom)
        {
            _presetMode = LootPresetMode.Custom;
            OnPropertyChanged(nameof(PresetMode));
            NotifyStatusBadgeChanged();
        }
    }
}
