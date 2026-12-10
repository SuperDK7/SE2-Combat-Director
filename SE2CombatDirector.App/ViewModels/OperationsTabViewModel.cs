using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// ViewModel for the <c>Operations</c> tab covering Phase 7 planetary operations:
/// Expedition Drops, Grid Capture &amp; Flag Defense, Convoys, Enemy Bunkers,
/// Emergency Evacuation, VIP / Downed Pilot Rescue, and Orbital Drop-Pods.
/// </summary>
public sealed class OperationsTabViewModel : SettingsSectionViewModelBase
{
    private bool _expeditionEnabled;
    private bool _includeDerelictSatellites = true;

    private bool _enableOffensiveGridCapture = true;
    private double _captureRadiusMeters = 6.5;
    private bool _enableDefendBaseAntennaFlag;

    private bool _convoysEnabled;
    private ConvoyMissionType _convoyMission = ConvoyMissionType.HostileAmbushTarget;

    private bool _bunkersEnabled;
    private int _maxActiveBunkers = 2;
    private bool _enableEmconRadioSilenceBonus = true;

    private bool _evacuationEnabled;
    private bool _hardcoreDestroyGridOnMeltdown;
    private double _meltdownBlastRadiusMeters = 45.0;
    private MeltdownDetonationPlacement _meltdownDetonationPlacement = MeltdownDetonationPlacement.BelowGround;
    private double _meltdownSubsurfaceDepthMeters = 4.0;
    private MeltdownCenterMode _meltdownCoreCenterMode = MeltdownCenterMode.PlayerActivationPosition;
    private bool _spawnFalloutWindstormOnDetonation = true;

    private bool _vipRescueEnabled;
    private bool _promoteRescuedVipToWingman = true;

    private bool _landingEnabled;
    private bool _enableExplosiveDropPodTouchdown = true;

    public OperationsTabViewModel(BridgeConnectionViewModel? bridge = null)
    {
        Bridge = bridge;
        var defaults = new WorldOperationsSettings();

        ExpeditionIntervalMinutes = RegisterStat(
            "Expedition Drop Interval",
            "min",
            "Minutes between long-range crashed cargo pod or derelict satellite dispatches.",
            defaults.ExpeditionDrops.IntervalMinutes,
            2.0, 60.0, tickStep: 1.0, hardMin: 1.0, decimalPlaces: 1);

        ExpeditionDistanceKm = RegisterStat(
            "Drop Distance",
            "km",
            "Distance from base/player where high-value expedition drops land.",
            defaults.ExpeditionDrops.DistanceKilometers,
            0.5, 10.0, tickStep: 0.25, hardMin: 0.25, decimalPlaces: 2);

        ExpeditionCountdownMinutes = RegisterStat(
            "Salvage Countdown",
            "min",
            "Time before an NPC salvage squad arrives to claim or extract the drop.",
            defaults.ExpeditionDrops.SalvageCountdownMinutes,
            1.0, 30.0, tickStep: 0.5, hardMin: 0.5, decimalPlaces: 1);

        ExpeditionSalvageSquadSize = RegisterStat(
            "Salvage Squad Size",
            "NPCs",
            "Hostile raiders dispatched when the salvage countdown nears expiration.",
            defaults.ExpeditionDrops.SalvageSquadSize,
            1.0, 10.0, tickStep: 1.0, hardMin: 1.0, isInteger: true);

        CaptureHoldSeconds = RegisterStat(
            "Grid Capture Hold Time",
            "s",
            "Seconds player must hold near a cleared enemy grid antenna to transfer full ownership.",
            defaults.GridCapture.CaptureHoldSeconds,
            5.0, 120.0, tickStep: 5.0, hardMin: 3.0, isInteger: true);

        EnemyAntennaHackSeconds = RegisterStat(
            "Enemy Antenna Hack Time",
            "s",
            "Countdown if a hostile reaches your base antenna unopposed before triggering brownout.",
            defaults.GridCapture.EnemyAntennaHackSeconds,
            10.0, 120.0, tickStep: 5.0, hardMin: 5.0, isInteger: true);

        ConvoyIntervalMinutes = RegisterStat(
            "Convoy Interval",
            "min",
            "Minutes between planetary surface convoy dispatches.",
            defaults.Convoys.IntervalMinutes,
            2.0, 60.0, tickStep: 1.0, hardMin: 1.0, decimalPlaces: 1);

        ConvoyRouteKm = RegisterStat(
            "Convoy Route Length",
            "km",
            "Surface travel distance between convoy spawn and extraction waypoints.",
            defaults.Convoys.RouteLengthKilometers,
            0.5, 10.0, tickStep: 0.25, hardMin: 0.4, decimalPlaces: 2);

        ConvoySpeedMps = RegisterStat(
            "Convoy Speed",
            "m/s",
            "Cruising speed of terrain-snapped armored transport convoys.",
            defaults.Convoys.ConvoySpeedMetersPerSecond,
            2.0, 30.0, tickStep: 1.0, hardMin: 1.5, decimalPlaces: 1);

        ConvoyGuardCount = RegisterStat(
            "Convoy Escort Guards",
            "NPCs",
            "Flanking guards deployed alongside hostile supply convoys.",
            defaults.Convoys.EscortGuardCount,
            0.0, 8.0, tickStep: 1.0, hardMin: 0.0, isInteger: true);

        BunkerDistanceMeters = RegisterStat(
            "Bunker Perimeter Distance",
            "m",
            "Distance from base/player where Renegade Command Bunkers fortify.",
            defaults.EnemyBunkers.SpawnDistanceMeters,
            250.0, 4000.0, tickStep: 100.0, hardMin: 150.0, decimalPlaces: 0);

        BunkerScoutIntervalMinutes = RegisterStat(
            "Bunker Scout Cadence",
            "min",
            "How often intact enemy bunkers dispatch scouting patrols (halved under night EMCON silence).",
            defaults.EnemyBunkers.ScoutIntervalMinutes,
            1.0, 30.0, tickStep: 0.5, hardMin: 0.5, decimalPlaces: 1);

        EvacuationCountdownMinutes = RegisterStat(
            "Meltdown Countdown",
            "min",
            "Countdown window to reach the extraction safe zone when Evacuation is active.",
            defaults.Evacuation.CountdownMinutes,
            1.0, 30.0, tickStep: 0.5, hardMin: 1.0, decimalPlaces: 1);

        EvacuationDistanceKm = RegisterStat(
            "Extraction Zone Distance",
            "km",
            "Distance from endangered sector to the Safe Extraction Beacon.",
            defaults.Evacuation.ExtractionDistanceKilometers,
            0.8, 8.0, tickStep: 0.25, hardMin: 0.5, decimalPlaces: 2);

        EvacuationCountdownMinutes.Changed += SyncEvacuationToBridge;
        EvacuationDistanceKm.Changed += SyncEvacuationToBridge;

        VipIntervalMinutes = RegisterStat(
            "VIP Mayday Interval",
            "min",
            "Minutes between crashed friendly SPERA pilot distress signals.",
            defaults.VipRescue.IntervalMinutes,
            3.0, 60.0, tickStep: 1.0, hardMin: 1.0, decimalPlaces: 1);

        VipCrashDistanceKm = RegisterStat(
            "Crash Site Distance",
            "km",
            "Distance to downed SPERA shuttle and surviving pilot holding off attackers.",
            defaults.VipRescue.CrashDistanceKilometers,
            0.5, 6.0, tickStep: 0.25, hardMin: 0.3, decimalPlaces: 2);

        LandingIntervalMinutes = RegisterStat(
            "Drop-Pod Interval",
            "min",
            "Minutes between atmospheric orbital drop-pod landings near your base.",
            defaults.LandingEncounters.IntervalMinutes,
            2.0, 45.0, tickStep: 1.0, hardMin: 1.0, decimalPlaces: 1);

        LandingSquadSize = RegisterStat(
            "Drop-Pod Raider Count",
            "NPCs",
            "Number of raiders disembarking from each orbital drop-pod touchdown.",
            defaults.LandingEncounters.SquadSize,
            1.0, 12.0, tickStep: 1.0, hardMin: 1.0, isInteger: true);

        SyncEvacuationToBridge();
    }

    public BridgeConnectionViewModel? Bridge { get; }

    public override string SectionKey => "operations";

    public override string NavigationTitle => "Operations";

    public override string PageSubtitle => "Configure long-range expeditions, grid capture, surface convoys, bunkers, evacuation, VIP rescues, and drop-pods.";

    public override string IconKey => "IconRadarOps";

    public override bool IsStatusBadgeActive =>
        ExpeditionEnabled || ConvoysEnabled || BunkersEnabled || EvacuationEnabled || VipRescueEnabled || LandingEnabled || EnableOffensiveGridCapture;

    public override string StatusBadgeText
    {
        get
        {
            var active = 0;
            if (ExpeditionEnabled) active++;
            if (EnableOffensiveGridCapture) active++;
            if (ConvoysEnabled) active++;
            if (BunkersEnabled) active++;
            if (EvacuationEnabled) active++;
            if (VipRescueEnabled) active++;
            if (LandingEnabled) active++;
            return $"{active} Ops";
        }
    }

    public bool ExpeditionEnabled
    {
        get => _expeditionEnabled;
        set => SetSectionProperty(ref _expeditionEnabled, value);
    }

    public bool IncludeDerelictSatellites
    {
        get => _includeDerelictSatellites;
        set => SetSectionProperty(ref _includeDerelictSatellites, value);
    }

    public bool EnableOffensiveGridCapture
    {
        get => _enableOffensiveGridCapture;
        set => SetSectionProperty(ref _enableOffensiveGridCapture, value);
    }

    public double CaptureRadiusMeters
    {
        get => _captureRadiusMeters;
        set => SetSectionProperty(ref _captureRadiusMeters, Math.Clamp(value, 3.0, 30.0));
    }

    public bool EnableDefendBaseAntennaFlag
    {
        get => _enableDefendBaseAntennaFlag;
        set => SetSectionProperty(ref _enableDefendBaseAntennaFlag, value);
    }

    public bool ConvoysEnabled
    {
        get => _convoysEnabled;
        set => SetSectionProperty(ref _convoysEnabled, value);
    }

    public ConvoyMissionType ConvoyMission
    {
        get => _convoyMission;
        set => SetSectionProperty(ref _convoyMission, value);
    }

    public bool BunkersEnabled
    {
        get => _bunkersEnabled;
        set => SetSectionProperty(ref _bunkersEnabled, value);
    }

    public int MaxActiveBunkers
    {
        get => _maxActiveBunkers;
        set => SetSectionProperty(ref _maxActiveBunkers, Math.Clamp(value, 1, 5));
    }

    public bool EnableEmconRadioSilenceBonus
    {
        get => _enableEmconRadioSilenceBonus;
        set => SetSectionProperty(ref _enableEmconRadioSilenceBonus, value);
    }

    public bool EvacuationEnabled
    {
        get => _evacuationEnabled;
        set
        {
            if (SetSectionProperty(ref _evacuationEnabled, value))
            {
                SyncEvacuationToBridge();
            }
        }
    }

    public bool HardcoreDestroyGridOnMeltdown
    {
        get => _hardcoreDestroyGridOnMeltdown;
        set
        {
            if (SetSectionProperty(ref _hardcoreDestroyGridOnMeltdown, value))
            {
                SyncEvacuationToBridge();
            }
        }
    }

    public double MeltdownBlastRadiusMeters
    {
        get => _meltdownBlastRadiusMeters;
        set
        {
            if (SetSectionProperty(ref _meltdownBlastRadiusMeters, Math.Round(Math.Clamp(value, 15.0, 80.0), 1)))
            {
                SyncEvacuationToBridge();
            }
        }
    }

    public MeltdownDetonationPlacement MeltdownDetonationPlacement
    {
        get => _meltdownDetonationPlacement;
        set
        {
            if (SetSectionProperty(ref _meltdownDetonationPlacement, value))
            {
                OnPropertyChanged(nameof(CanEditMeltdownSubsurfaceDepth));
                SyncEvacuationToBridge();
            }
        }
    }

    public bool CanEditMeltdownSubsurfaceDepth =>
        MeltdownDetonationPlacement == MeltdownDetonationPlacement.BelowGround;

    public double MeltdownSubsurfaceDepthMeters
    {
        get => _meltdownSubsurfaceDepthMeters;
        set
        {
            if (SetSectionProperty(ref _meltdownSubsurfaceDepthMeters, Math.Round(Math.Clamp(value, 1.0, 15.0), 1)))
            {
                SyncEvacuationToBridge();
            }
        }
    }

    public MeltdownCenterMode MeltdownCoreCenterMode
    {
        get => _meltdownCoreCenterMode;
        set
        {
            if (SetSectionProperty(ref _meltdownCoreCenterMode, value))
            {
                SyncEvacuationToBridge();
            }
        }
    }

    public bool SpawnFalloutWindstormOnDetonation
    {
        get => _spawnFalloutWindstormOnDetonation;
        set
        {
            if (SetSectionProperty(ref _spawnFalloutWindstormOnDetonation, value))
            {
                SyncEvacuationToBridge();
            }
        }
    }

    public bool VipRescueEnabled
    {
        get => _vipRescueEnabled;
        set => SetSectionProperty(ref _vipRescueEnabled, value);
    }

    public bool PromoteRescuedVipToWingman
    {
        get => _promoteRescuedVipToWingman;
        set => SetSectionProperty(ref _promoteRescuedVipToWingman, value);
    }

    public bool LandingEnabled
    {
        get => _landingEnabled;
        set => SetSectionProperty(ref _landingEnabled, value);
    }

    public bool EnableExplosiveDropPodTouchdown
    {
        get => _enableExplosiveDropPodTouchdown;
        set => SetSectionProperty(ref _enableExplosiveDropPodTouchdown, value);
    }

    public StatSettingViewModel ExpeditionIntervalMinutes { get; }
    public StatSettingViewModel ExpeditionDistanceKm { get; }
    public StatSettingViewModel ExpeditionCountdownMinutes { get; }
    public StatSettingViewModel ExpeditionSalvageSquadSize { get; }
    public StatSettingViewModel CaptureHoldSeconds { get; }
    public StatSettingViewModel EnemyAntennaHackSeconds { get; }
    public StatSettingViewModel ConvoyIntervalMinutes { get; }
    public StatSettingViewModel ConvoyRouteKm { get; }
    public StatSettingViewModel ConvoySpeedMps { get; }
    public StatSettingViewModel ConvoyGuardCount { get; }
    public StatSettingViewModel BunkerDistanceMeters { get; }
    public StatSettingViewModel BunkerScoutIntervalMinutes { get; }
    public StatSettingViewModel EvacuationCountdownMinutes { get; }
    public StatSettingViewModel EvacuationDistanceKm { get; }
    public StatSettingViewModel VipIntervalMinutes { get; }
    public StatSettingViewModel VipCrashDistanceKm { get; }
    public StatSettingViewModel LandingIntervalMinutes { get; }
    public StatSettingViewModel LandingSquadSize { get; }

    public IReadOnlyList<EnumOption<ConvoyMissionType>> ConvoyMissionTypes { get; } =
    [
        new(ConvoyMissionType.HostileAmbushTarget, "Hostile Supply Convoy (Ambush)"),
        new(ConvoyMissionType.FriendlyEscort, "Friendly SPERA Convoy (Escort)"),
        new(ConvoyMissionType.Random, "Mixed Random Assignment")
    ];

    public IReadOnlyList<EnumOption<MeltdownDetonationPlacement>> MeltdownDetonationPlacements { get; } =
    [
        new(MeltdownDetonationPlacement.BelowGround, "Below Ground (Deep Subsurface Crater)"),
        new(MeltdownDetonationPlacement.GroundLevel, "Ground Level (Surface Blast)")
    ];

    public IReadOnlyList<EnumOption<MeltdownCenterMode>> MeltdownCoreCenterModes { get; } =
    [
        new(MeltdownCenterMode.PlayerActivationPosition, "Player Activation Position (Here)"),
        new(MeltdownCenterMode.NearestPlayerBase, "Nearest Player Base Grid")
    ];

    public void LoadFrom(WorldOperationsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        RunWhileLoading(() =>
        {
            ExpeditionEnabled = settings.ExpeditionDrops.Enabled;
            ExpeditionIntervalMinutes.Load(settings.ExpeditionDrops.IntervalMinutes);
            ExpeditionDistanceKm.Load(settings.ExpeditionDrops.DistanceKilometers);
            ExpeditionCountdownMinutes.Load(settings.ExpeditionDrops.SalvageCountdownMinutes);
            IncludeDerelictSatellites = settings.ExpeditionDrops.IncludeDerelictSatellites;
            ExpeditionSalvageSquadSize.Load(settings.ExpeditionDrops.SalvageSquadSize);

            EnableOffensiveGridCapture = settings.GridCapture.EnableOffensiveGridCapture;
            CaptureHoldSeconds.Load(settings.GridCapture.CaptureHoldSeconds);
            CaptureRadiusMeters = settings.GridCapture.CaptureRadiusMeters;
            EnableDefendBaseAntennaFlag = settings.GridCapture.EnableDefendBaseAntennaFlag;
            EnemyAntennaHackSeconds.Load(settings.GridCapture.EnemyAntennaHackSeconds);

            ConvoysEnabled = settings.Convoys.Enabled;
            ConvoyIntervalMinutes.Load(settings.Convoys.IntervalMinutes);
            ConvoyMission = settings.Convoys.MissionType;
            ConvoyRouteKm.Load(settings.Convoys.RouteLengthKilometers);
            ConvoySpeedMps.Load(settings.Convoys.ConvoySpeedMetersPerSecond);
            ConvoyGuardCount.Load(settings.Convoys.EscortGuardCount);

            BunkersEnabled = settings.EnemyBunkers.Enabled;
            MaxActiveBunkers = settings.EnemyBunkers.MaxActiveBunkers;
            BunkerDistanceMeters.Load(settings.EnemyBunkers.SpawnDistanceMeters);
            BunkerScoutIntervalMinutes.Load(settings.EnemyBunkers.ScoutIntervalMinutes);
            EnableEmconRadioSilenceBonus = settings.EnemyBunkers.EnableEmconRadioSilenceBonus;

            EvacuationEnabled = settings.Evacuation.Enabled;
            EvacuationCountdownMinutes.Load(settings.Evacuation.CountdownMinutes);
            EvacuationDistanceKm.Load(settings.Evacuation.ExtractionDistanceKilometers);
            HardcoreDestroyGridOnMeltdown = settings.Evacuation.HardcoreDestroyGridOnMeltdown;
            MeltdownBlastRadiusMeters = settings.Evacuation.MeltdownBlastRadiusMeters;
            MeltdownDetonationPlacement = settings.Evacuation.DetonationPlacement;
            MeltdownSubsurfaceDepthMeters = settings.Evacuation.SubsurfaceDepthMeters;
            MeltdownCoreCenterMode = settings.Evacuation.CoreCenterMode;
            SpawnFalloutWindstormOnDetonation = settings.Evacuation.SpawnFalloutWindstormOnDetonation;

            VipRescueEnabled = settings.VipRescue.Enabled;
            VipIntervalMinutes.Load(settings.VipRescue.IntervalMinutes);
            VipCrashDistanceKm.Load(settings.VipRescue.CrashDistanceKilometers);
            PromoteRescuedVipToWingman = settings.VipRescue.PromoteRescuedVipToWingman;

            LandingEnabled = settings.LandingEncounters.Enabled;
            LandingIntervalMinutes.Load(settings.LandingEncounters.IntervalMinutes);
            EnableExplosiveDropPodTouchdown = settings.LandingEncounters.EnableExplosiveDropPodTouchdown;
            LandingSquadSize.Load(settings.LandingEncounters.SquadSize);
        });

        SyncEvacuationToBridge();
    }

    public EmergencyEvacuationSettings BuildEvacuationSettings() => new()
    {
        Enabled = EvacuationEnabled,
        CountdownMinutes = EvacuationCountdownMinutes.ToStatSetting(),
        ExtractionDistanceKilometers = EvacuationDistanceKm.ToStatSetting(),
        HardcoreDestroyGridOnMeltdown = HardcoreDestroyGridOnMeltdown,
        MeltdownBlastRadiusMeters = Math.Round(Math.Clamp(MeltdownBlastRadiusMeters, 15.0, 80.0), 1),
        DetonationPlacement = MeltdownDetonationPlacement,
        SubsurfaceDepthMeters = Math.Round(Math.Clamp(MeltdownSubsurfaceDepthMeters, 1.0, 15.0), 1),
        CoreCenterMode = MeltdownCoreCenterMode,
        SpawnFalloutWindstormOnDetonation = SpawnFalloutWindstormOnDetonation
    };

    private void SyncEvacuationToBridge() => Bridge?.UpdateEvacuationSettings(BuildEvacuationSettings());

    public WorldOperationsSettings BuildSettings(BaseSiegeEscalationSettings baseEscalation, NightStealthSettings nightStealth)
    {
        ArgumentNullException.ThrowIfNull(baseEscalation);
        ArgumentNullException.ThrowIfNull(nightStealth);

        return new WorldOperationsSettings
        {
            ExpeditionDrops = new ExpeditionSupplyDropSettings
            {
                Enabled = ExpeditionEnabled,
                IntervalMinutes = ExpeditionIntervalMinutes.ToStatSetting(),
                DistanceKilometers = ExpeditionDistanceKm.ToStatSetting(),
                SalvageCountdownMinutes = ExpeditionCountdownMinutes.ToStatSetting(),
                IncludeDerelictSatellites = IncludeDerelictSatellites,
                SalvageSquadSize = ExpeditionSalvageSquadSize.ToStatSetting()
            },
            GridCapture = new GridCaptureSettings
            {
                EnableOffensiveGridCapture = EnableOffensiveGridCapture,
                CaptureHoldSeconds = CaptureHoldSeconds.ToStatSetting(),
                CaptureRadiusMeters = Math.Clamp(CaptureRadiusMeters, 3.0, 30.0),
                EnableDefendBaseAntennaFlag = EnableDefendBaseAntennaFlag,
                EnemyAntennaHackSeconds = EnemyAntennaHackSeconds.ToStatSetting()
            },
            Convoys = new ConvoySettings
            {
                Enabled = ConvoysEnabled,
                IntervalMinutes = ConvoyIntervalMinutes.ToStatSetting(),
                MissionType = ConvoyMission,
                RouteLengthKilometers = ConvoyRouteKm.ToStatSetting(),
                ConvoySpeedMetersPerSecond = ConvoySpeedMps.ToStatSetting(),
                EscortGuardCount = ConvoyGuardCount.ToStatSetting()
            },
            EnemyBunkers = new EnemyBunkerSettings
            {
                Enabled = BunkersEnabled,
                MaxActiveBunkers = Math.Clamp(MaxActiveBunkers, 1, 5),
                SpawnDistanceMeters = BunkerDistanceMeters.ToStatSetting(),
                ScoutIntervalMinutes = BunkerScoutIntervalMinutes.ToStatSetting(),
                EnableEmconRadioSilenceBonus = EnableEmconRadioSilenceBonus
            },
            Evacuation = BuildEvacuationSettings(),
            VipRescue = new VipRescueSettings
            {
                Enabled = VipRescueEnabled,
                IntervalMinutes = VipIntervalMinutes.ToStatSetting(),
                CrashDistanceKilometers = VipCrashDistanceKm.ToStatSetting(),
                PromoteRescuedVipToWingman = PromoteRescuedVipToWingman
            },
            LandingEncounters = new LandingEncounterSettings
            {
                Enabled = LandingEnabled,
                IntervalMinutes = LandingIntervalMinutes.ToStatSetting(),
                EnableExplosiveDropPodTouchdown = EnableExplosiveDropPodTouchdown,
                SquadSize = LandingSquadSize.ToStatSetting()
            },
            BaseEscalation = baseEscalation,
            NightStealth = nightStealth
        };
    }
}
