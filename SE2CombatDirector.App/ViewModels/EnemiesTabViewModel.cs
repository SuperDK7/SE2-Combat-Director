using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// ViewModel for the <c>Enemies</c> tab covering NPC perception, engagement range, stats, tactics, and Ghost Snipers.
/// </summary>
public sealed class EnemiesTabViewModel : SettingsSectionViewModelBase
{
    private bool _enableExtraSpawns;
    private bool _useGridSizeScaling;
    private bool _smarterTactics;
    private bool _scaleBackpackWeakSpotWithNpcHealth = true;
    private bool _capEngagementToVisibleRange = true;
    private double _maxVisibleEngagementMeters = 165.0;
    private bool _targetPlayerAntennas;
    private bool _attackPlayerBuildings;
    private bool _attackPlayerVehicles;
    private bool _allowAntiGridSaboteurRockets;
    private bool _ghostSnipersEnabled;
    private bool _ghostSnipersPrioritizeCover = true;

    public EnemiesTabViewModel()
    {
        var defaults = new NpcCombatSettings();
        var sniperDefaults = defaults.GhostSnipers;

        SightRangeMeters = RegisterStat(
            "Sight Range",
            "m",
            "How far Renegades and Boatmen can spot you and alert their squad (vanilla: 60 m).",
            defaults.SightRangeMeters,
            10.0, 400.0, tickStep: 5.0, hardMin: 0.0, decimalPlaces: 0);

        EngagementRangeMeters = RegisterStat(
            "Engagement Range",
            "m",
            "Distance inside which regular NPCs open fire; beyond this they advance toward you first (D7).",
            defaults.EngagementRangeMeters,
            10.0, 400.0, tickStep: 5.0, hardMin: 0.0, decimalPlaces: 0);

        FieldOfViewDegrees = RegisterStat(
            "Field of View (Primary)",
            "°",
            "Primary visual cone angle (vanilla: 90°).",
            defaults.FieldOfViewDegrees,
            20.0, 360.0, tickStep: 5.0, hardMin: 0.0, hardMax: 360.0, decimalPlaces: 0);

        HearingRangeMeters = RegisterStat(
            "Hearing Range",
            "m",
            "Radius within which gunfire alerts nearby hostiles (vanilla: 100 m).",
            defaults.HearingRangeMeters,
            0.0, 300.0, tickStep: 5.0, hardMin: 0.0, decimalPlaces: 0);

        ReactionTimeSeconds = RegisterStat(
            "Reaction / Raycast Interval",
            "s",
            "Perception raycast cadence; lower values react faster (vanilla: 0.3 s).",
            defaults.ReactionTimeSeconds,
            0.05, 2.0, tickStep: 0.05, hardMin: 0.05, decimalPlaces: 2);

        AccuracyMultiplier = RegisterStat(
            "NPC Accuracy Multiplier",
            "×",
            "Scales Renegade/Boatman shooting accuracy and tightens aim error.",
            defaults.AccuracyMultiplier,
            0.25, 2.5, tickStep: 0.05, hardMin: 0.0, decimalPlaces: 2);

        HealthMultiplier = RegisterStat(
            "NPC Health Multiplier",
            "×",
            "Per-NPC effective HP multiplier driven by the Virtual Effective-HP controller (P0-3).",
            defaults.HealthMultiplier,
            0.25, 8.0, tickStep: 0.1, hardMin: 0.05, decimalPlaces: 2);

        MoveSpeedMultiplier = RegisterStat(
            "NPC Move Speed",
            "×",
            "Compensated NPC walk/sprint speed multiplier.",
            defaults.MoveSpeedMultiplier,
            0.5, 2.5, tickStep: 0.05, hardMin: 0.1, decimalPlaces: 2);

        SquadAlertRadiusMeters = RegisterStat(
            "Squad Alert Radius",
            "m",
            "Distance over which alerted NPCs share threat positions with allies (vanilla: 15 m).",
            defaults.SquadAlertRadiusMeters,
            0.0, 200.0, tickStep: 5.0, hardMin: 0.0, decimalPlaces: 0);

        SquadSize = RegisterStat(
            "Encounter Squad Size",
            "NPCs",
            "Target squad size when extra encounter spawns or directors summon hostiles.",
            defaults.SquadSize,
            1.0, 25.0, tickStep: 1.0, hardMin: 1.0, isInteger: true);

        BoatmanRatioPercent = RegisterStat(
            "Boatman Mix Ratio",
            "%",
            "Percentage of Boatman elite variants injected into Renegade/mixed spawn tables.",
            defaults.BoatmanRatioPercent,
            0.0, 100.0, tickStep: 5.0, hardMin: 0.0, hardMax: 100.0, decimalPlaces: 0);

        JetpackRatioPercent = RegisterStat(
            "Jetpack Trooper Mix Ratio",
            "%",
            "Percentage of SE2 4.1.1 Jetpack Troopers injected into hostile spawn tables and directed squads.",
            defaults.JetpackRatioPercent,
            0.0, 100.0, tickStep: 5.0, hardMin: 0.0, hardMax: 100.0, decimalPlaces: 0);

        JetpackThrustMultiplier = RegisterStat(
            "Jetpack Thrust Multiplier",
            "×",
            "Scales JetpackMovementComponentDefinition.MaxThrust for airborne troopers.",
            defaults.JetpackThrustMultiplier,
            0.25, 3.0, tickStep: 0.05, hardMin: 0.25, hardMax: 4.0, decimalPlaces: 2);

        BackpackWeakSpotHealthMultiplier = RegisterStat(
            "Backpack Weak-Spot HP",
            "×",
            "Scales BackpackMalfunctionComponentDefinition.DamageToMalfunction before instant explosion/flail.",
            defaults.BackpackWeakSpotHealthMultiplier,
            0.25, 6.0, tickStep: 0.1, hardMin: 0.25, hardMax: 50.0, decimalPlaces: 2);

        _scaleBackpackWeakSpotWithNpcHealth = defaults.ScaleBackpackWeakSpotWithNpcHealth;

        CoverWaitMultiplier = RegisterStat(
            "Cover Wait Multiplier",
            "×",
            "Scales behavior-tree cover/wait timers; lower values produce more aggressive flanking.",
            defaults.CoverWaitMultiplier,
            0.1, 2.0, tickStep: 0.05, hardMin: 0.05, decimalPlaces: 2);

        MaxVisibleEngagementMetersStat = RegisterFixedStat(
            "Visible Engagement Cap",
            "m",
            "Maximum distance at which NPCs open fire when visible-range clamping is enabled (sight range stays uncapped).",
            defaults.MaxVisibleEngagementMeters,
            40.0, 400.0,
            tickStep: 5.0,
            hardMin: 40.0,
            hardMax: 1000.0,
            decimalPlaces: 0,
            onValueChanged: v =>
            {
                var clamped = Math.Clamp(Math.Round(v, 0), 40.0, 1000.0);
                SetProperty(ref _maxVisibleEngagementMeters, clamped, nameof(MaxVisibleEngagementMeters));
            });

        GhostSniperSharePercent = RegisterStat(
            "Ghost Sniper Share",
            "%",
            "Percentage of spawned NPCs promoted to long-range Ghost Sniper perception/targeting.",
            sniperDefaults.SniperSharePercent,
            0.0, 100.0, tickStep: 5.0, hardMin: 0.0, hardMax: 100.0, decimalPlaces: 0);

        GhostSniperSightRangeMeters = RegisterStat(
            "Ghost Sniper Sight Range",
            "m",
            "Long-distance overwatch detection range for Ghost Sniper units.",
            sniperDefaults.SightRangeMeters,
            60.0, 500.0, tickStep: 10.0, hardMin: 0.0, decimalPlaces: 0);

        GhostSniperEngagementRangeMeters = RegisterStat(
            "Ghost Sniper Engagement Range",
            "m",
            "Long-range open-fire threshold solved onto Ghost Sniper targeting definitions.",
            sniperDefaults.EngagementRangeMeters,
            60.0, 450.0, tickStep: 10.0, hardMin: 0.0, decimalPlaces: 0);

        GhostSniperAccuracyMultiplier = RegisterStat(
            "Ghost Sniper Accuracy",
            "×",
            "Accuracy multiplier applied to Ghost Sniper units.",
            sniperDefaults.AccuracyMultiplier,
            0.5, 3.0, tickStep: 0.05, hardMin: 0.0, decimalPlaces: 2);
    }

    public override string SectionKey => "enemies";

    public override string NavigationTitle => "Enemies";

    public override string PageSubtitle => "Configure hostile perception, engagement thresholds, combat multipliers, and overwatch snipers.";

    public override string IconKey => "IconCrosshair";

    public override string? StatusBadgeText =>
        GhostSnipersEnabled
            ? "Snipers ON"
            : EnableExtraSpawns || SmarterTactics
                ? "Enhanced"
                : null;

    public StatSettingViewModel SightRangeMeters { get; }
    public StatSettingViewModel EngagementRangeMeters { get; }
    public StatSettingViewModel FieldOfViewDegrees { get; }
    public StatSettingViewModel HearingRangeMeters { get; }
    public StatSettingViewModel ReactionTimeSeconds { get; }
    public StatSettingViewModel AccuracyMultiplier { get; }
    public StatSettingViewModel HealthMultiplier { get; }
    public StatSettingViewModel MoveSpeedMultiplier { get; }
    public StatSettingViewModel SquadAlertRadiusMeters { get; }
    public StatSettingViewModel SquadSize { get; }
    public StatSettingViewModel BoatmanRatioPercent { get; }
    public StatSettingViewModel JetpackRatioPercent { get; }
    public StatSettingViewModel JetpackThrustMultiplier { get; }
    public StatSettingViewModel BackpackWeakSpotHealthMultiplier { get; }
    public StatSettingViewModel CoverWaitMultiplier { get; }
    public StatSettingViewModel MaxVisibleEngagementMetersStat { get; }

    public StatSettingViewModel GhostSniperSharePercent { get; }
    public StatSettingViewModel GhostSniperSightRangeMeters { get; }
    public StatSettingViewModel GhostSniperEngagementRangeMeters { get; }
    public StatSettingViewModel GhostSniperAccuracyMultiplier { get; }

    public bool EnableExtraSpawns
    {
        get => _enableExtraSpawns;
        set => SetSectionProperty(ref _enableExtraSpawns, value);
    }

    public bool UseGridSizeScaling
    {
        get => _useGridSizeScaling;
        set => SetSectionProperty(ref _useGridSizeScaling, value);
    }

    public bool SmarterTactics
    {
        get => _smarterTactics;
        set => SetSectionProperty(ref _smarterTactics, value);
    }

    public bool ScaleBackpackWeakSpotWithNpcHealth
    {
        get => _scaleBackpackWeakSpotWithNpcHealth;
        set => SetSectionProperty(ref _scaleBackpackWeakSpotWithNpcHealth, value);
    }

    public bool CapEngagementToVisibleRange
    {
        get => _capEngagementToVisibleRange;
        set => SetSectionProperty(ref _capEngagementToVisibleRange, value);
    }

    public double MaxVisibleEngagementMeters
    {
        get => _maxVisibleEngagementMeters;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 0), 40.0, 1000.0);
            if (SetSectionProperty(ref _maxVisibleEngagementMeters, clamped))
            {
                MaxVisibleEngagementMetersStat.Load(StatSetting.Fixed(clamped));
            }
        }
    }

    public bool TargetPlayerAntennas
    {
        get => _targetPlayerAntennas;
        set => SetSectionProperty(ref _targetPlayerAntennas, value);
    }

    public bool AttackPlayerBuildings
    {
        get => _attackPlayerBuildings;
        set => SetSectionProperty(ref _attackPlayerBuildings, value);
    }

    public bool AttackPlayerVehicles
    {
        get => _attackPlayerVehicles;
        set => SetSectionProperty(ref _attackPlayerVehicles, value);
    }

    public bool AllowAntiGridSaboteurRockets
    {
        get => _allowAntiGridSaboteurRockets;
        set => SetSectionProperty(ref _allowAntiGridSaboteurRockets, value);
    }

    public bool GhostSnipersEnabled
    {
        get => _ghostSnipersEnabled;
        set => SetSectionProperty(ref _ghostSnipersEnabled, value);
    }

    public bool GhostSnipersPrioritizeCover
    {
        get => _ghostSnipersPrioritizeCover;
        set => SetSectionProperty(ref _ghostSnipersPrioritizeCover, value);
    }

    public void LoadFrom(NpcCombatSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        RunWhileLoading(() =>
        {
            SightRangeMeters.Load(settings.SightRangeMeters);
            EngagementRangeMeters.Load(settings.EngagementRangeMeters);
            FieldOfViewDegrees.Load(settings.FieldOfViewDegrees);
            HearingRangeMeters.Load(settings.HearingRangeMeters);
            ReactionTimeSeconds.Load(settings.ReactionTimeSeconds);
            AccuracyMultiplier.Load(settings.AccuracyMultiplier);
            HealthMultiplier.Load(settings.HealthMultiplier);
            MoveSpeedMultiplier.Load(settings.MoveSpeedMultiplier);
            SquadAlertRadiusMeters.Load(settings.SquadAlertRadiusMeters);
            SquadSize.Load(settings.SquadSize);
            BoatmanRatioPercent.Load(settings.BoatmanRatioPercent);
            JetpackRatioPercent.Load(settings.JetpackRatioPercent);
            JetpackThrustMultiplier.Load(settings.JetpackThrustMultiplier);
            BackpackWeakSpotHealthMultiplier.Load(settings.BackpackWeakSpotHealthMultiplier);
            ScaleBackpackWeakSpotWithNpcHealth = settings.ScaleBackpackWeakSpotWithNpcHealth;
            CoverWaitMultiplier.Load(settings.CoverWaitMultiplier);

            EnableExtraSpawns = settings.EnableExtraSpawns;
            UseGridSizeScaling = settings.UseGridSizeScaling;
            SmarterTactics = settings.SmarterTactics;
            CapEngagementToVisibleRange = settings.CapEngagementToVisibleRange;
            MaxVisibleEngagementMeters = settings.MaxVisibleEngagementMeters;

            var priorities = settings.TargetPriorities ?? new NpcTargetPrioritySettings();
            TargetPlayerAntennas = priorities.TargetPlayerAntennas;
            AttackPlayerBuildings = priorities.AttackPlayerBuildings;
            AttackPlayerVehicles = priorities.AttackPlayerVehicles;
            AllowAntiGridSaboteurRockets = priorities.AllowAntiGridSaboteurRockets;

            var snipers = settings.GhostSnipers ?? new GhostSniperSettings();
            GhostSnipersEnabled = snipers.Enabled;
            GhostSnipersPrioritizeCover = snipers.PrioritizeCover;
            GhostSniperSharePercent.Load(snipers.SniperSharePercent);
            GhostSniperSightRangeMeters.Load(snipers.SightRangeMeters);
            GhostSniperEngagementRangeMeters.Load(snipers.EngagementRangeMeters);
            GhostSniperAccuracyMultiplier.Load(snipers.AccuracyMultiplier);
        });
    }

    public NpcCombatSettings BuildSettings() => new()
    {
        SightRangeMeters = SightRangeMeters.ToStatSetting(),
        EngagementRangeMeters = EngagementRangeMeters.ToStatSetting(),
        FieldOfViewDegrees = FieldOfViewDegrees.ToStatSetting(),
        HearingRangeMeters = HearingRangeMeters.ToStatSetting(),
        ReactionTimeSeconds = ReactionTimeSeconds.ToStatSetting(),
        AccuracyMultiplier = AccuracyMultiplier.ToStatSetting(),
        HealthMultiplier = HealthMultiplier.ToStatSetting(),
        MoveSpeedMultiplier = MoveSpeedMultiplier.ToStatSetting(),
        SquadAlertRadiusMeters = SquadAlertRadiusMeters.ToStatSetting(),
        SquadSize = SquadSize.ToStatSetting(),
        BoatmanRatioPercent = BoatmanRatioPercent.ToStatSetting(),
        JetpackRatioPercent = JetpackRatioPercent.ToStatSetting(),
        JetpackThrustMultiplier = JetpackThrustMultiplier.ToStatSetting(),
        BackpackWeakSpotHealthMultiplier = BackpackWeakSpotHealthMultiplier.ToStatSetting(),
        ScaleBackpackWeakSpotWithNpcHealth = ScaleBackpackWeakSpotWithNpcHealth,
        EnableExtraSpawns = EnableExtraSpawns,
        UseGridSizeScaling = UseGridSizeScaling,
        SmarterTactics = SmarterTactics,
        CoverWaitMultiplier = CoverWaitMultiplier.ToStatSetting(),
        CapEngagementToVisibleRange = CapEngagementToVisibleRange,
        MaxVisibleEngagementMeters = MaxVisibleEngagementMeters,
        TargetPriorities = new NpcTargetPrioritySettings
        {
            TargetPlayerAntennas = TargetPlayerAntennas,
            AttackPlayerBuildings = AttackPlayerBuildings,
            AttackPlayerVehicles = AttackPlayerVehicles,
            AllowAntiGridSaboteurRockets = AllowAntiGridSaboteurRockets
        },
        GhostSnipers = new GhostSniperSettings
        {
            Enabled = GhostSnipersEnabled,
            SniperSharePercent = GhostSniperSharePercent.ToStatSetting(),
            SightRangeMeters = GhostSniperSightRangeMeters.ToStatSetting(),
            EngagementRangeMeters = GhostSniperEngagementRangeMeters.ToStatSetting(),
            AccuracyMultiplier = GhostSniperAccuracyMultiplier.ToStatSetting(),
            PrioritizeCover = GhostSnipersPrioritizeCover
        }
    };
}
