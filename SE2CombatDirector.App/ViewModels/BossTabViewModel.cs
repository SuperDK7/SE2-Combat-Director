using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// ViewModel for the <c>Boss</c> tab configuring Protocol: RAMBO boss health, loadout (D4),
/// perception, speed, and escort guard squad.
/// </summary>
public sealed class BossTabViewModel : SettingsSectionViewModelBase
{
    private bool _enabled;
    private RamboWeaponMode _weaponMode = RamboWeaponMode.HeavyRifle;
    private bool _rocketsOnlyAgainstShipsAndBases = true;
    private bool _dropBonusWeaponAndSuppliesOnDeath = true;
    private bool _enableJetpackBoss;
    private double _jetpackEscortSharePercent = 50.0;
    private bool _scaleBossBackpackWeakSpot = true;
    private bool _disableBackpackInstantMalfunction = true;

    public BossTabViewModel()
    {
        var b = new BossSettings();

        BossHealth = RegisterStat(
            "Boss Virtual HP (Protocol: RAMBO)",
            "HP",
            "Dedicated boss effective HP independent of regular NPC health scaling (D7; default 3,300).",
            b.BossHealth,
            300.0, 10000.0, tickStep: 100.0, hardMin: 1.0, isInteger: true);

        BossSightRangeMeters = RegisterStat(
            "Boss Sight Range",
            "m",
            "Perception detection range for the Rambo boss unit.",
            b.BossSightRangeMeters,
            40.0, 400.0, tickStep: 5.0, hardMin: 0.0, decimalPlaces: 0);

        BossAccuracyMultiplier = RegisterStat(
            "Boss Accuracy Multiplier",
            "×",
            "Shooting accuracy multiplier applied to the Rambo boss.",
            b.BossAccuracyMultiplier,
            0.5, 3.0, tickStep: 0.05, hardMin: 0.0, decimalPlaces: 2);

        BossSpeedMultiplier = RegisterStat(
            "Boss Move Speed",
            "×",
            "Movement speed multiplier applied to the Rambo boss.",
            b.BossSpeedMultiplier,
            0.75, 2.5, tickStep: 0.05, hardMin: 0.1, decimalPlaces: 2);

        EscortGuardCount = RegisterStat(
            "Escort Guard Count",
            "guards",
            "Number of Boatman/Renegade bodyguards spawned alongside Rambo.",
            b.EscortGuardCount,
            0.0, 8.0, tickStep: 1.0, hardMin: 0.0, isInteger: true);

        RocketCooldownSeconds = RegisterStat(
            "Rocket Reload Cooldown",
            "s",
            "Minimum interval between single-shot Rambo rockets (prevents 800 RPM launcher spam).",
            b.RocketCooldownSeconds,
            1.5, 15.0, tickStep: 0.25, hardMin: 1.5, hardMax: 30.0, decimalPlaces: 1);

        _enableJetpackBoss = b.EnableJetpackBoss;
        _jetpackEscortSharePercent = b.JetpackEscortSharePercent;
        _scaleBossBackpackWeakSpot = b.ScaleBossBackpackWeakSpot;
        _disableBackpackInstantMalfunction = b.DisableBackpackInstantMalfunction;

        JetpackEscortSharePercentStat = RegisterFixedStat(
            "Jetpack Escort Guard Share",
            "%",
            "Percentage of Rambo escort guards deployed as SE2 4.1.1 Jetpack Troopers.",
            b.JetpackEscortSharePercent,
            0.0, 100.0, tickStep: 5.0, hardMin: 0.0, hardMax: 100.0, decimalPlaces: 0,
            onValueChanged: v =>
            {
                var clamped = Math.Clamp(Math.Round(v, 0), 0.0, 100.0);
                SetProperty(ref _jetpackEscortSharePercent, clamped, nameof(JetpackEscortSharePercent));
            });
    }

    public override string SectionKey => "boss";

    public override string NavigationTitle => "Boss";

    public override string PageSubtitle => "Configure Protocol: RAMBO weapon doctrine, virtual health pool, and escort guards.";

    public override string IconKey => "IconSkullBoss";

    public override string? StatusBadgeText => Enabled ? "ARMED" : null;

    public IReadOnlyList<EnumOption<RamboWeaponMode>> RamboWeaponModes { get; } =
    [
        new(RamboWeaponMode.HeavyRifle, "Heavy Rifle (Default — LMG Tuned)"),
        new(RamboWeaponMode.RocketAndRifleHybrid, "Rocket + Rifle Hybrid"),
        new(RamboWeaponMode.RocketBarrage, "Rocket Barrage")
    ];

    public StatSettingViewModel BossHealth { get; }
    public StatSettingViewModel BossSightRangeMeters { get; }
    public StatSettingViewModel BossAccuracyMultiplier { get; }
    public StatSettingViewModel BossSpeedMultiplier { get; }
    public StatSettingViewModel EscortGuardCount { get; }
    public StatSettingViewModel RocketCooldownSeconds { get; }
    public StatSettingViewModel JetpackEscortSharePercentStat { get; }

    public bool Enabled
    {
        get => _enabled;
        set => SetSectionProperty(ref _enabled, value);
    }

    public RamboWeaponMode WeaponMode
    {
        get => _weaponMode;
        set => SetSectionProperty(ref _weaponMode, value);
    }

    public bool RocketsOnlyAgainstShipsAndBases
    {
        get => _rocketsOnlyAgainstShipsAndBases;
        set => SetSectionProperty(ref _rocketsOnlyAgainstShipsAndBases, value);
    }

    public bool DropBonusWeaponAndSuppliesOnDeath
    {
        get => _dropBonusWeaponAndSuppliesOnDeath;
        set => SetSectionProperty(ref _dropBonusWeaponAndSuppliesOnDeath, value);
    }

    public bool EnableJetpackBoss
    {
        get => _enableJetpackBoss;
        set => SetSectionProperty(ref _enableJetpackBoss, value);
    }

    public double JetpackEscortSharePercent
    {
        get => _jetpackEscortSharePercent;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 0), 0.0, 100.0);
            if (SetSectionProperty(ref _jetpackEscortSharePercent, clamped))
            {
                JetpackEscortSharePercentStat.Load(StatSetting.Fixed(clamped));
            }
        }
    }

    public bool ScaleBossBackpackWeakSpot
    {
        get => _scaleBossBackpackWeakSpot;
        set => SetSectionProperty(ref _scaleBossBackpackWeakSpot, value);
    }

    public bool DisableBackpackInstantMalfunction
    {
        get => _disableBackpackInstantMalfunction;
        set => SetSectionProperty(ref _disableBackpackInstantMalfunction, value);
    }

    public void LoadFrom(BossSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        RunWhileLoading(() =>
        {
            Enabled = settings.Enabled;
            WeaponMode = settings.WeaponMode;
            RocketsOnlyAgainstShipsAndBases = settings.RocketsOnlyAgainstShipsAndBases;
            DropBonusWeaponAndSuppliesOnDeath = settings.DropBonusWeaponAndSuppliesOnDeath;
            EnableJetpackBoss = settings.EnableJetpackBoss;
            JetpackEscortSharePercent = settings.JetpackEscortSharePercent;
            ScaleBossBackpackWeakSpot = settings.ScaleBossBackpackWeakSpot;
            DisableBackpackInstantMalfunction = settings.DisableBackpackInstantMalfunction;
            BossHealth.Load(settings.BossHealth);
            BossSightRangeMeters.Load(settings.BossSightRangeMeters);
            BossAccuracyMultiplier.Load(settings.BossAccuracyMultiplier);
            BossSpeedMultiplier.Load(settings.BossSpeedMultiplier);
            EscortGuardCount.Load(settings.EscortGuardCount);
            RocketCooldownSeconds.Load(settings.RocketCooldownSeconds);
        });
    }

    public BossSettings BuildSettings() => new()
    {
        Enabled = Enabled,
        WeaponMode = WeaponMode,
        BossHealth = BossHealth.ToStatSetting(),
        BossSightRangeMeters = BossSightRangeMeters.ToStatSetting(),
        BossAccuracyMultiplier = BossAccuracyMultiplier.ToStatSetting(),
        BossSpeedMultiplier = BossSpeedMultiplier.ToStatSetting(),
        EscortGuardCount = EscortGuardCount.ToStatSetting(),
        RocketsOnlyAgainstShipsAndBases = RocketsOnlyAgainstShipsAndBases,
        RocketCooldownSeconds = RocketCooldownSeconds.ToStatSetting(),
        DropBonusWeaponAndSuppliesOnDeath = DropBonusWeaponAndSuppliesOnDeath,
        EnableJetpackBoss = EnableJetpackBoss,
        JetpackEscortSharePercent = JetpackEscortSharePercent,
        ScaleBossBackpackWeakSpot = ScaleBossBackpackWeakSpot,
        DisableBackpackInstantMalfunction = DisableBackpackInstantMalfunction
    };
}
