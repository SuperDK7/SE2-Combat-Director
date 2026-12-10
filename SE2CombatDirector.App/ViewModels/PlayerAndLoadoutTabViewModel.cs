using CommunityToolkit.Mvvm.Input;
using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// ViewModel for the <c>Player &amp; Loadout</c> tab covering player survivability, consumables,
/// regeneration, movement speed, Section 3.3 Long-Range Sniper Rifle settings, and Battle Loadout provisioning.
/// </summary>
public sealed class PlayerAndLoadoutTabViewModel : SettingsSectionViewModelBase
{
    private bool _sniperRifleEnabled;
    private bool _scaleAdsSensitivityWithZoom = true;
    private bool _matchHudHealthBarDistanceToRange = true;

    private bool _grantOnWingmanSpawn = true;
    private bool _autoGrantStartingGear;
    private bool _includeRifle = true;
    private int _rifleAmmoCount = 5;
    private bool _includePistol;
    private int _pistolAmmoCount;
    private bool _includeRocketLauncher;
    private int _rocketAmmoCount;
    private int _fragGrenadeCount;
    private int _flashbangCount;
    private bool _includeMedkits = true;
    private int _medkitCount = 1;
    private bool _includeSuitBatteries = true;
    private int _suitBatteryCount = 1;
    private bool _includeJetpackFuel = true;
    private int _jetpackFuelCount = 1;

    public PlayerAndLoadoutTabViewModel(BridgeConnectionViewModel? bridge = null)
    {
        Bridge = bridge;
        if (Bridge is not null)
        {
            Bridge.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(BridgeConnectionViewModel.GrantPlayerLoadoutToolTip)
                    or nameof(BridgeConnectionViewModel.IsConnected)
                    or nameof(BridgeConnectionViewModel.IsInWorld)
                    or nameof(BridgeConnectionViewModel.IsWorldLoading))
                {
                    OnPropertyChanged(nameof(GrantPlayerLoadoutToolTip));
                }
            };
        }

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

        SyncLoadoutToBridge();
    }

    public BridgeConnectionViewModel? Bridge { get; }

    public IAsyncRelayCommand? GrantPlayerLoadoutCommand => Bridge?.GrantPlayerLoadoutCommand;

    public string GrantPlayerLoadoutToolTip =>
        Bridge?.GrantPlayerLoadoutToolTip
        ?? "Immediately grant your configured Battle Loadout (top-up-to-minimum; drops a crate ahead if backpack is full).";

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

    public bool GrantOnWingmanSpawn
    {
        get => _grantOnWingmanSpawn;
        set
        {
            if (SetSectionProperty(ref _grantOnWingmanSpawn, value))
            {
                SyncLoadoutToBridge();
            }
        }
    }

    public bool AutoGrantStartingGear
    {
        get => _autoGrantStartingGear;
        set
        {
            if (SetSectionProperty(ref _autoGrantStartingGear, value))
            {
                SyncLoadoutToBridge();
            }
        }
    }

    public bool IncludeRifle
    {
        get => _includeRifle;
        set
        {
            if (SetSectionProperty(ref _includeRifle, value))
            {
                SyncLoadoutToBridge();
            }
        }
    }

    public int RifleAmmoCount
    {
        get => _rifleAmmoCount;
        set
        {
            if (SetSectionProperty(ref _rifleAmmoCount, Math.Clamp(value, 0, 30)))
            {
                SyncLoadoutToBridge();
            }
        }
    }

    public bool IncludePistol
    {
        get => _includePistol;
        set
        {
            if (SetSectionProperty(ref _includePistol, value))
            {
                SyncLoadoutToBridge();
            }
        }
    }

    public int PistolAmmoCount
    {
        get => _pistolAmmoCount;
        set
        {
            if (SetSectionProperty(ref _pistolAmmoCount, Math.Clamp(value, 0, 30)))
            {
                SyncLoadoutToBridge();
            }
        }
    }

    public bool IncludeRocketLauncher
    {
        get => _includeRocketLauncher;
        set
        {
            if (SetSectionProperty(ref _includeRocketLauncher, value))
            {
                SyncLoadoutToBridge();
            }
        }
    }

    public int RocketAmmoCount
    {
        get => _rocketAmmoCount;
        set
        {
            if (SetSectionProperty(ref _rocketAmmoCount, Math.Clamp(value, 0, 15)))
            {
                SyncLoadoutToBridge();
            }
        }
    }

    public int FragGrenadeCount
    {
        get => _fragGrenadeCount;
        set
        {
            if (SetSectionProperty(ref _fragGrenadeCount, Math.Clamp(value, 0, 10)))
            {
                SyncLoadoutToBridge();
            }
        }
    }

    public int FlashbangCount
    {
        get => _flashbangCount;
        set
        {
            if (SetSectionProperty(ref _flashbangCount, Math.Clamp(value, 0, 10)))
            {
                SyncLoadoutToBridge();
            }
        }
    }

    public bool IncludeMedkits
    {
        get => _includeMedkits;
        set
        {
            if (SetSectionProperty(ref _includeMedkits, value))
            {
                if (value && _medkitCount <= 0)
                {
                    SetSectionProperty(ref _medkitCount, 1, nameof(MedkitCount));
                }

                SyncLoadoutToBridge();
            }
        }
    }

    public int MedkitCount
    {
        get => _medkitCount;
        set
        {
            if (SetSectionProperty(ref _medkitCount, Math.Clamp(value, 0, 20)))
            {
                SyncLoadoutToBridge();
            }
        }
    }

    public bool IncludeSuitBatteries
    {
        get => _includeSuitBatteries;
        set
        {
            if (SetSectionProperty(ref _includeSuitBatteries, value))
            {
                if (value && _suitBatteryCount <= 0)
                {
                    SetSectionProperty(ref _suitBatteryCount, 1, nameof(SuitBatteryCount));
                }

                SyncLoadoutToBridge();
            }
        }
    }

    public int SuitBatteryCount
    {
        get => _suitBatteryCount;
        set
        {
            if (SetSectionProperty(ref _suitBatteryCount, Math.Clamp(value, 0, 20)))
            {
                SyncLoadoutToBridge();
            }
        }
    }

    public bool IncludeJetpackFuel
    {
        get => _includeJetpackFuel;
        set
        {
            if (SetSectionProperty(ref _includeJetpackFuel, value))
            {
                if (value && _jetpackFuelCount <= 0)
                {
                    SetSectionProperty(ref _jetpackFuelCount, 1, nameof(JetpackFuelCount));
                }

                SyncLoadoutToBridge();
            }
        }
    }

    public int JetpackFuelCount
    {
        get => _jetpackFuelCount;
        set
        {
            if (SetSectionProperty(ref _jetpackFuelCount, Math.Clamp(value, 0, 20)))
            {
                SyncLoadoutToBridge();
            }
        }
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

            var loadout = player.Loadout ?? new PlayerLoadoutSettings();
            GrantOnWingmanSpawn = loadout.GrantOnWingmanSpawn;
            AutoGrantStartingGear = loadout.AutoGrantStartingGear;
            IncludeRifle = loadout.IncludeRifle;
            RifleAmmoCount = loadout.RifleAmmoCount;
            IncludePistol = loadout.IncludePistol;
            PistolAmmoCount = loadout.PistolAmmoCount;
            IncludeRocketLauncher = loadout.IncludeRocketLauncher;
            RocketAmmoCount = loadout.RocketAmmoCount;
            FragGrenadeCount = loadout.FragGrenadeCount;
            FlashbangCount = loadout.FlashbangCount;
            IncludeMedkits = loadout.IncludeMedkits;
            MedkitCount = loadout.MedkitCount;
            IncludeSuitBatteries = loadout.IncludeSuitBatteries;
            SuitBatteryCount = loadout.SuitBatteryCount;
            IncludeJetpackFuel = loadout.IncludeJetpackFuel;
            JetpackFuelCount = loadout.JetpackFuelCount;
        });

        SyncLoadoutToBridge();
    }

    public PlayerLoadoutSettings BuildLoadoutSettings() => new()
    {
        GrantOnWingmanSpawn = GrantOnWingmanSpawn,
        AutoGrantStartingGear = AutoGrantStartingGear,
        IncludeRifle = IncludeRifle,
        RifleAmmoCount = Math.Clamp(RifleAmmoCount, 0, 30),
        IncludePistol = IncludePistol,
        PistolAmmoCount = Math.Clamp(PistolAmmoCount, 0, 30),
        IncludeRocketLauncher = IncludeRocketLauncher,
        RocketAmmoCount = Math.Clamp(RocketAmmoCount, 0, 15),
        FragGrenadeCount = Math.Clamp(FragGrenadeCount, 0, 10),
        FlashbangCount = Math.Clamp(FlashbangCount, 0, 10),
        IncludeMedkits = IncludeMedkits,
        MedkitCount = Math.Clamp(MedkitCount, 0, 20),
        IncludeSuitBatteries = IncludeSuitBatteries,
        SuitBatteryCount = Math.Clamp(SuitBatteryCount, 0, 20),
        IncludeJetpackFuel = IncludeJetpackFuel,
        JetpackFuelCount = Math.Clamp(JetpackFuelCount, 0, 20)
    };

    private void SyncLoadoutToBridge() => Bridge?.UpdatePlayerLoadout(BuildLoadoutSettings());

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
        MoveSpeedMultiplier = MoveSpeedMultiplier.ToStatSetting(),
        Loadout = BuildLoadoutSettings()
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
