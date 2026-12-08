using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// ViewModel for the <c>Player &amp; Loadout</c> tab covering player survivability, consumables,
/// regeneration, movement speed, and Section 3.3 Long-Range Sniper Rifle settings.
/// </summary>
public sealed class PlayerAndLoadoutTabViewModel : SettingsSectionViewModelBase
{
    private bool _sniperRifleEnabled;
    private bool _scaleAdsSensitivityWithZoom = true;
    private bool _matchHudHealthBarDistanceToRange = true;

    public PlayerAndLoadoutTabViewModel()
    {
        var p = new PlayerCombatSettings();
        var s = new SniperRifleSettings();

        MaxHealth = RegisterStat(
            "Player Max Health",
            "HP",
            "Player character maximum health capacity (vanilla: 100 HP).",
            p.MaxHealth,
            50.0, 500.0, tickStep: 10.0, hardMin: 1.0, decimalPlaces: 0);

        DamageTakenMultiplier = RegisterStat(
            "Damage Taken Multiplier",
            "×",
            "Scales NPC projectile damage against players (lower = tankier; vanilla: 1.0×).",
            p.DamageTakenMultiplier,
            0.1, 2.5, tickStep: 0.05, hardMin: 0.0, decimalPlaces: 2);

        BulletDamageVsNpcMultiplier = RegisterStat(
            "Bullet Damage vs NPCs",
            "×",
            "Scales rifle/pistol damage vs NPCs without affecting NPC damage against players.",
            p.BulletDamageVsNpcMultiplier,
            0.5, 5.0, tickStep: 0.1, hardMin: 0.0, decimalPlaces: 2);

        HealthRegenPerSecond = RegisterStat(
            "Out-of-Combat Regen (>8 s)",
            "HP/s",
            "Passive player health regeneration after 8 seconds out of combat (vanilla: 0 HP/s).",
            p.HealthRegenPerSecond,
            0.0, 10.0, tickStep: 0.25, hardMin: 0.0, decimalPlaces: 2);

        MoveSpeedMultiplier = RegisterStat(
            "Player Move Speed",
            "×",
            "Scales character movement speed (NPC speed compensates automatically).",
            p.MoveSpeedMultiplier,
            0.75, 2.0, tickStep: 0.05, hardMin: 0.1, decimalPlaces: 2);

        MedkitHealAmount = RegisterStat(
            "Medkit Heal Amount",
            "HP",
            "Total HP restored by a Medkit (vanilla: 100 HP).",
            p.MedkitHealAmount,
            25.0, 400.0, tickStep: 10.0, hardMin: 0.0, decimalPlaces: 0);

        MedkitCooldownSeconds = RegisterStat(
            "Medkit Cooldown",
            "s",
            "Cooldown between Medkit uses (vanilla: 10 s).",
            p.MedkitCooldownSeconds,
            0.0, 20.0, tickStep: 0.5, hardMin: 0.0, decimalPlaces: 1);

        MedkitDurationSeconds = RegisterStat(
            "Medkit Heal Duration",
            "s",
            "Time over which a Medkit applies its healing (vanilla: 5 s).",
            p.MedkitDurationSeconds,
            0.5, 15.0, tickStep: 0.5, hardMin: 0.1, decimalPlaces: 1);

        JetpackFuelCapacity = RegisterStat(
            "Jetpack Fuel Capacity",
            "H2",
            "Suit Hydrogen tank capacity (vanilla: 100).",
            p.JetpackFuelCapacity,
            50.0, 400.0, tickStep: 10.0, hardMin: 1.0, decimalPlaces: 0);

        JetpackFuelRestoreAmount = RegisterStat(
            "Fuel Tank Restore Amount",
            "H2",
            "Fuel restored by a Jetpack Fuel Tank consumable (vanilla: 100).",
            p.JetpackFuelRestoreAmount,
            25.0, 400.0, tickStep: 10.0, hardMin: 0.0, decimalPlaces: 0);

        OxygenCapacityMultiplier = RegisterStat(
            "Oxygen Capacity Multiplier",
            "×",
            "Scales suit Oxygen reserve capacity (vanilla: 1.0×).",
            p.OxygenCapacityMultiplier,
            0.5, 4.0, tickStep: 0.1, hardMin: 0.1, decimalPlaces: 2);

        SuitEnergyCapacityMultiplier = RegisterStat(
            "Suit Energy Capacity",
            "×",
            "Scales suit Energy reserve capacity (vanilla: 1.0×).",
            p.SuitEnergyCapacityMultiplier,
            0.5, 4.0, tickStep: 0.1, hardMin: 0.1, decimalPlaces: 2);

        SniperRangeMeters = RegisterStat(
            "Rifle Projectile Range",
            "m",
            "Overrides vanilla ProjectileRifle hitscan range (vanilla: 60 m; Sniper default: 250 m).",
            s.RangeMeters,
            60.0, 500.0, tickStep: 10.0, hardMin: 1.0, decimalPlaces: 0);

        AdsDeviationRadians = RegisterStat(
            "ADS Bullet Spread",
            "rad",
            "Aim-down-sights spread in radians (vanilla: 0.0232; Sniper: 0.0025).",
            s.AdsDeviationRadians,
            0.0005, 0.05, tickStep: 0.0005, hardMin: 0.0, decimalPlaces: 4);

        MinDeviationRadians = RegisterStat(
            "Hipfire Min Spread",
            "rad",
            "Minimum rifle bullet deviation in radians (vanilla: 0.0309; Sniper: 0.003).",
            s.MinDeviationRadians,
            0.0005, 0.06, tickStep: 0.0005, hardMin: 0.0, decimalPlaces: 4);

        RoundsPerMinute = RegisterStat(
            "Rifle Fire Rate",
            "RPM",
            "Rounds per minute cadence (vanilla: 600 RPM; semi-auto Sniper feel: 120 RPM).",
            s.RoundsPerMinute,
            30.0, 900.0, tickStep: 10.0, hardMin: 1.0, decimalPlaces: 0);

        ScopeZoomMultiplier = RegisterStat(
            "Scope ADS Zoom",
            "×",
            "GunToolCameraADSDefinition FieldOfViewMultiplier (vanilla: 1.5×; Sniper: 4.0×).",
            s.ScopeZoomMultiplier,
            1.0, 8.0, tickStep: 0.25, hardMin: 1.0, decimalPlaces: 2);
    }

    public override string SectionKey => "player";

    public override string NavigationTitle => "Player & Loadout";

    public override string PageSubtitle => "Tune engineer survivability, suit reserves, medkits, and long-range rifle optics.";

    public override string IconKey => "IconShieldUser";

    public override string? StatusBadgeText => SniperRifleEnabled ? "Sniper" : null;

    public StatSettingViewModel MaxHealth { get; }
    public StatSettingViewModel DamageTakenMultiplier { get; }
    public StatSettingViewModel BulletDamageVsNpcMultiplier { get; }
    public StatSettingViewModel HealthRegenPerSecond { get; }
    public StatSettingViewModel MoveSpeedMultiplier { get; }
    public StatSettingViewModel MedkitHealAmount { get; }
    public StatSettingViewModel MedkitCooldownSeconds { get; }
    public StatSettingViewModel MedkitDurationSeconds { get; }
    public StatSettingViewModel JetpackFuelCapacity { get; }
    public StatSettingViewModel JetpackFuelRestoreAmount { get; }
    public StatSettingViewModel OxygenCapacityMultiplier { get; }
    public StatSettingViewModel SuitEnergyCapacityMultiplier { get; }

    public StatSettingViewModel SniperRangeMeters { get; }
    public StatSettingViewModel AdsDeviationRadians { get; }
    public StatSettingViewModel MinDeviationRadians { get; }
    public StatSettingViewModel RoundsPerMinute { get; }
    public StatSettingViewModel ScopeZoomMultiplier { get; }

    public bool SniperRifleEnabled
    {
        get => _sniperRifleEnabled;
        set => SetSectionProperty(ref _sniperRifleEnabled, value);
    }

    public bool ScaleAdsSensitivityWithZoom
    {
        get => _scaleAdsSensitivityWithZoom;
        set => SetSectionProperty(ref _scaleAdsSensitivityWithZoom, value);
    }

    public bool MatchHudHealthBarDistanceToRange
    {
        get => _matchHudHealthBarDistanceToRange;
        set => SetSectionProperty(ref _matchHudHealthBarDistanceToRange, value);
    }

    public void LoadFrom(PlayerCombatSettings player, SniperRifleSettings sniper)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(sniper);

        RunWhileLoading(() =>
        {
            MaxHealth.Load(player.MaxHealth);
            DamageTakenMultiplier.Load(player.DamageTakenMultiplier);
            BulletDamageVsNpcMultiplier.Load(player.BulletDamageVsNpcMultiplier);
            HealthRegenPerSecond.Load(player.HealthRegenPerSecond);
            MoveSpeedMultiplier.Load(player.MoveSpeedMultiplier);
            MedkitHealAmount.Load(player.MedkitHealAmount);
            MedkitCooldownSeconds.Load(player.MedkitCooldownSeconds);
            MedkitDurationSeconds.Load(player.MedkitDurationSeconds);
            JetpackFuelCapacity.Load(player.JetpackFuelCapacity);
            JetpackFuelRestoreAmount.Load(player.JetpackFuelRestoreAmount);
            OxygenCapacityMultiplier.Load(player.OxygenCapacityMultiplier);
            SuitEnergyCapacityMultiplier.Load(player.SuitEnergyCapacityMultiplier);

            SniperRifleEnabled = sniper.Enabled;
            SniperRangeMeters.Load(sniper.RangeMeters);
            AdsDeviationRadians.Load(sniper.AdsDeviationRadians);
            MinDeviationRadians.Load(sniper.MinDeviationRadians);
            RoundsPerMinute.Load(sniper.RoundsPerMinute);
            ScopeZoomMultiplier.Load(sniper.ScopeZoomMultiplier);
            ScaleAdsSensitivityWithZoom = sniper.ScaleAdsSensitivityWithZoom;
            MatchHudHealthBarDistanceToRange = sniper.MatchHudHealthBarDistanceToRange;
        });
    }

    public PlayerCombatSettings BuildPlayerSettings() => new()
    {
        MaxHealth = MaxHealth.ToStatSetting(),
        DamageTakenMultiplier = DamageTakenMultiplier.ToStatSetting(),
        BulletDamageVsNpcMultiplier = BulletDamageVsNpcMultiplier.ToStatSetting(),
        MedkitHealAmount = MedkitHealAmount.ToStatSetting(),
        MedkitCooldownSeconds = MedkitCooldownSeconds.ToStatSetting(),
        MedkitDurationSeconds = MedkitDurationSeconds.ToStatSetting(),
        JetpackFuelRestoreAmount = JetpackFuelRestoreAmount.ToStatSetting(),
        JetpackFuelCapacity = JetpackFuelCapacity.ToStatSetting(),
        OxygenCapacityMultiplier = OxygenCapacityMultiplier.ToStatSetting(),
        SuitEnergyCapacityMultiplier = SuitEnergyCapacityMultiplier.ToStatSetting(),
        HealthRegenPerSecond = HealthRegenPerSecond.ToStatSetting(),
        MoveSpeedMultiplier = MoveSpeedMultiplier.ToStatSetting()
    };

    public SniperRifleSettings BuildSniperSettings() => new()
    {
        Enabled = SniperRifleEnabled,
        RangeMeters = SniperRangeMeters.ToStatSetting(),
        AdsDeviationRadians = AdsDeviationRadians.ToStatSetting(),
        MinDeviationRadians = MinDeviationRadians.ToStatSetting(),
        RoundsPerMinute = RoundsPerMinute.ToStatSetting(),
        ScopeZoomMultiplier = ScopeZoomMultiplier.ToStatSetting(),
        ScaleAdsSensitivityWithZoom = ScaleAdsSensitivityWithZoom,
        MatchHudHealthBarDistanceToRange = MatchHudHealthBarDistanceToRange
    };
}
