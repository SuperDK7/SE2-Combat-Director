using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// ViewModel for the <c>Squads &amp; Modes</c> tab covering Siege Waves, False-Safety Ambush,
/// Paratrooper orbital drops (D6), Complete Chaos doctrine, and Safety Guardrails (D5/D9).
/// </summary>
public sealed class SquadsAndModesTabViewModel : SettingsSectionViewModelBase
{
    private bool _wavesEnabled;
    private WaveFormationMode _waveFormation = WaveFormationMode.Approach;
    private WaveTargetMode _waveTarget = WaveTargetMode.Base;
    private double _waveSpawnMinRadiusMeters = 80.0;
    private double _waveSpawnMaxRadiusMeters = 130.0;
    private bool _waveEscalateOverTime = true;
    private double _waveEscalationPercentPerWave = 15.0;

    private bool _ambushEnabled;

    private bool _paratroopersEnabled;
    private ParatrooperDropTarget _paratrooperDropTarget = ParatrooperDropTarget.Player;
    private ParatrooperDropPattern _paratrooperDropPattern = ParatrooperDropPattern.Randomize;
    private bool _spawnArrivalSmokeAndFlare = true;
    private bool _useJetpackAirborneTroopers = true;
    private double _jetpackTrooperSharePercent = 35.0;

    private bool _chaosEnabled;
    private bool _randomizeDoctrinePerEncounter = true;

    private int _maxActivePluginNpcs = BridgeProtocolConstants.DefaultActiveNpcCap;
    private double _autoDespawnDistanceMeters = BridgeProtocolConstants.DefaultAutoDespawnDistanceMeters;
    private int _maxSpawnsPerFrame = BridgeProtocolConstants.MaxSpawnsPerFrame;
    private bool _despawnPluginNpcsOnSaveOrUnload = true;
    private double _baseDetectionRadiusMeters = BridgeProtocolConstants.DefaultBaseDetectionRadiusMeters;
    private DeadNpcCleanupMode _deadNpcCleanup = DeadNpcCleanupMode.Every30Seconds;
    private bool _allowInCreativeWorlds;

    public SquadsAndModesTabViewModel()
    {
        var defaults = new CombatModesSettings();

        WaveIntervalMinutes = RegisterStat(
            "Wave Interval",
            "min",
            "Time between automatic Siege Wave spawns.",
            defaults.Waves.IntervalMinutes,
            0.5, 30.0, tickStep: 0.5, hardMin: 0.25, decimalPlaces: 2);

        AmbushLingerMinutes = RegisterStat(
            "Cleared-Grid Linger Trigger",
            "min",
            "How long lingering near a cleared non-player grid triggers a False-Safety ambush.",
            defaults.Ambush.LingerMinutes,
            0.5, 20.0, tickStep: 0.5, hardMin: 0.25, decimalPlaces: 2);

        AmbushSquadSize = RegisterStat(
            "Ambush Squad Size",
            "NPCs",
            "Number of immediate-alert ambushers spawned outside the nearest door or grid face.",
            defaults.Ambush.SquadSize,
            1.0, 20.0, tickStep: 1.0, hardMin: 1.0, isInteger: true);

        ParatrooperDropHeightMeters = RegisterStat(
            "Drop Altitude",
            "m",
            "AGL altitude where airborne paratroopers deploy before 33 ms controlled descent.",
            defaults.Paratroopers.DropHeightMeters,
            15.0, 120.0, tickStep: 5.0, hardMin: 5.0, decimalPlaces: 0);

        ParatrooperSquadSize = RegisterStat(
            "Paratrooper Squad Size",
            "NPCs",
            "Number of airborne paratroopers per drop wave.",
            defaults.Paratroopers.SquadSize,
            1.0, 16.0, tickStep: 1.0, hardMin: 1.0, isInteger: true);

        _useJetpackAirborneTroopers = defaults.Paratroopers.UseJetpackAirborneTroopers;
        _jetpackTrooperSharePercent = defaults.Paratroopers.JetpackTrooperSharePercent;

        JetpackTrooperSharePercentStat = RegisterFixedStat(
            "Jetpack Trooper Share",
            "%",
            "Percentage of paratroopers deployed as native SE2 4.1.1 Jetpack Troopers.",
            defaults.Paratroopers.JetpackTrooperSharePercent,
            0.0, 100.0, tickStep: 5.0, hardMin: 0.0, hardMax: 100.0, decimalPlaces: 0,
            onValueChanged: v =>
            {
                var clamped = Math.Clamp(Math.Round(v, 0), 0.0, 100.0);
                SetProperty(ref _jetpackTrooperSharePercent, clamped, nameof(JetpackTrooperSharePercent));
            });

        MaxActivePluginNpcsStat = RegisterFixedStat(
            "Max Active Plugin NPCs",
            "NPCs",
            "Maximum concurrent plugin-spawned NPCs kept active to protect simulation performance (8–60).",
            _maxActivePluginNpcs,
            BridgeProtocolConstants.MinActiveNpcCap,
            BridgeProtocolConstants.MaxActiveNpcCap,
            tickStep: 1.0,
            hardMin: BridgeProtocolConstants.MinActiveNpcCap,
            hardMax: BridgeProtocolConstants.MaxActiveNpcCap,
            isInteger: true,
            onValueChanged: v =>
            {
                var clamped = Math.Clamp((int)Math.Round(v), BridgeProtocolConstants.MinActiveNpcCap, BridgeProtocolConstants.MaxActiveNpcCap);
                if (SetProperty(ref _maxActivePluginNpcs, clamped, nameof(MaxActivePluginNpcs)))
                {
                    NotifyStatusBadgeChanged();
                }
            });

        AutoDespawnDistanceStat = RegisterFixedStat(
            "Auto-Despawn Distance",
            "m",
            "Distance beyond which distant plugin-spawned NPCs despawn automatically (250–450 m).",
            _autoDespawnDistanceMeters,
            BridgeProtocolConstants.MinAutoDespawnDistanceMeters,
            BridgeProtocolConstants.MaxAutoDespawnDistanceMeters,
            tickStep: 10.0,
            hardMin: BridgeProtocolConstants.MinAutoDespawnDistanceMeters,
            hardMax: BridgeProtocolConstants.MaxAutoDespawnDistanceMeters,
            decimalPlaces: 0,
            onValueChanged: v =>
            {
                var clamped = Math.Clamp(Math.Round(v, 0), BridgeProtocolConstants.MinAutoDespawnDistanceMeters, BridgeProtocolConstants.MaxAutoDespawnDistanceMeters);
                SetProperty(ref _autoDespawnDistanceMeters, clamped, nameof(AutoDespawnDistanceMeters));
            });
    }

    public override string SectionKey => "squads";

    public override string NavigationTitle => "Squads & Modes";

    public override string PageSubtitle => "Orchestrate periodic siege waves, orbital paratrooper drops, ambushes, and safety guardrails.";

    public override string IconKey => "IconSquads";

    public override string? StatusBadgeText
    {
        get
        {
            var activeCount = (WavesEnabled ? 1 : 0)
                              + (ParatroopersEnabled ? 1 : 0)
                              + (AmbushEnabled ? 1 : 0)
                              + (ChaosEnabled ? 1 : 0);
            return activeCount > 0 ? $"{activeCount} Active" : null;
        }
    }

    public IReadOnlyList<EnumOption<WaveFormationMode>> WaveFormations { get; } =
    [
        new(WaveFormationMode.Approach, "Approach Arc"),
        new(WaveFormationMode.Pincer, "Pincer Flank"),
        new(WaveFormationMode.Surround360, "360° Surround"),
        new(WaveFormationMode.Random, "Randomize Formation")
    ];

    public IReadOnlyList<EnumOption<WaveTargetMode>> WaveTargets { get; } =
    [
        new(WaveTargetMode.Base, "Player Base"),
        new(WaveTargetMode.Player, "Player Location"),
        new(WaveTargetMode.Nearest, "Nearest (Base or Player)"),
        new(WaveTargetMode.Antenna, "Player Antenna"),
        new(WaveTargetMode.PlayerVehicle, "Player Vehicle / Ship"),
        new(WaveTargetMode.PriorityAuto, "Priority Auto (Target Priorities)")
    ];

    public IReadOnlyList<EnumOption<ParatrooperDropTarget>> DropTargets { get; } =
    [
        new(ParatrooperDropTarget.Player, "Player"),
        new(ParatrooperDropTarget.Base, "Player Base"),
        new(ParatrooperDropTarget.Random, "Random (Player / Base)"),
        new(ParatrooperDropTarget.Antenna, "Player Antenna"),
        new(ParatrooperDropTarget.PlayerVehicle, "Player Vehicle / Ship")
    ];

    public IReadOnlyList<EnumOption<ParatrooperDropPattern>> DropPatterns { get; } =
    [
        new(ParatrooperDropPattern.Randomize, "Randomize Doctrine"),
        new(ParatrooperDropPattern.TightCluster, "Closer Together (Tight Cluster)"),
        new(ParatrooperDropPattern.PerimeterCircle, "Spread Out Around Target (Perimeter Ring)"),
        new(ParatrooperDropPattern.ScatterRandom, "Completely Random Scatter"),
        new(ParatrooperDropPattern.BullseyeCenter, "Bullseye Center (0–18 m)"),
        new(ParatrooperDropPattern.HighGroundHilltop, "High-Ground Hilltop (50–140 m)")
    ];

    public IReadOnlyList<EnumOption<DeadNpcCleanupMode>> DeadNpcCleanupModes { get; } =
    [
        new(DeadNpcCleanupMode.Every30Seconds, "Every 30 Seconds (Default)"),
        new(DeadNpcCleanupMode.Immediate, "Immediate (~3 s After Death)"),
        new(DeadNpcCleanupMode.Off, "Off (Vanilla Corpse Timeout)")
    ];

    public StatSettingViewModel WaveIntervalMinutes { get; }
    public StatSettingViewModel AmbushLingerMinutes { get; }
    public StatSettingViewModel AmbushSquadSize { get; }
    public StatSettingViewModel ParatrooperDropHeightMeters { get; }
    public StatSettingViewModel ParatrooperSquadSize { get; }
    public StatSettingViewModel JetpackTrooperSharePercentStat { get; }
    public StatSettingViewModel MaxActivePluginNpcsStat { get; }
    public StatSettingViewModel AutoDespawnDistanceStat { get; }

    public bool WavesEnabled
    {
        get => _wavesEnabled;
        set => SetSectionProperty(ref _wavesEnabled, value);
    }

    public WaveFormationMode WaveFormation
    {
        get => _waveFormation;
        set => SetSectionProperty(ref _waveFormation, value);
    }

    public WaveTargetMode WaveTarget
    {
        get => _waveTarget;
        set => SetSectionProperty(ref _waveTarget, value);
    }

    public double WaveSpawnMinRadiusMeters
    {
        get => _waveSpawnMinRadiusMeters;
        set
        {
            var clamped = Math.Max(10.0, Math.Round(value, 1));
            if (SetSectionProperty(ref _waveSpawnMinRadiusMeters, clamped) && _waveSpawnMaxRadiusMeters < clamped)
            {
                _waveSpawnMaxRadiusMeters = clamped;
                OnPropertyChanged(nameof(WaveSpawnMaxRadiusMeters));
            }
        }
    }

    public double WaveSpawnMaxRadiusMeters
    {
        get => _waveSpawnMaxRadiusMeters;
        set
        {
            var clamped = Math.Max(10.0, Math.Round(value, 1));
            if (SetSectionProperty(ref _waveSpawnMaxRadiusMeters, clamped) && _waveSpawnMinRadiusMeters > clamped)
            {
                _waveSpawnMinRadiusMeters = clamped;
                OnPropertyChanged(nameof(WaveSpawnMinRadiusMeters));
            }
        }
    }

    public bool WaveEscalateOverTime
    {
        get => _waveEscalateOverTime;
        set => SetSectionProperty(ref _waveEscalateOverTime, value);
    }

    public double WaveEscalationPercentPerWave
    {
        get => _waveEscalationPercentPerWave;
        set => SetSectionProperty(ref _waveEscalationPercentPerWave, Math.Max(0.0, Math.Round(value, 1)));
    }

    public bool AmbushEnabled
    {
        get => _ambushEnabled;
        set => SetSectionProperty(ref _ambushEnabled, value);
    }

    public bool ParatroopersEnabled
    {
        get => _paratroopersEnabled;
        set => SetSectionProperty(ref _paratroopersEnabled, value);
    }

    public ParatrooperDropTarget ParatrooperDropTarget
    {
        get => _paratrooperDropTarget;
        set => SetSectionProperty(ref _paratrooperDropTarget, value);
    }

    public ParatrooperDropPattern ParatrooperDropPattern
    {
        get => _paratrooperDropPattern;
        set => SetSectionProperty(ref _paratrooperDropPattern, value);
    }

    public bool SpawnArrivalSmokeAndFlare
    {
        get => _spawnArrivalSmokeAndFlare;
        set => SetSectionProperty(ref _spawnArrivalSmokeAndFlare, value);
    }

    public bool UseJetpackAirborneTroopers
    {
        get => _useJetpackAirborneTroopers;
        set => SetSectionProperty(ref _useJetpackAirborneTroopers, value);
    }

    public double JetpackTrooperSharePercent
    {
        get => _jetpackTrooperSharePercent;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 0), 0.0, 100.0);
            if (SetSectionProperty(ref _jetpackTrooperSharePercent, clamped))
            {
                JetpackTrooperSharePercentStat.Load(StatSetting.Fixed(clamped));
            }
        }
    }

    public bool ChaosEnabled
    {
        get => _chaosEnabled;
        set => SetSectionProperty(ref _chaosEnabled, value);
    }

    public bool RandomizeDoctrinePerEncounter
    {
        get => _randomizeDoctrinePerEncounter;
        set => SetSectionProperty(ref _randomizeDoctrinePerEncounter, value);
    }

    public int MaxActivePluginNpcs
    {
        get => _maxActivePluginNpcs;
        set
        {
            var clamped = Math.Clamp(value, BridgeProtocolConstants.MinActiveNpcCap, BridgeProtocolConstants.MaxActiveNpcCap);
            if (SetSectionProperty(ref _maxActivePluginNpcs, clamped))
            {
                MaxActivePluginNpcsStat.Load(StatSetting.Fixed(clamped));
            }
        }
    }

    public double AutoDespawnDistanceMeters
    {
        get => _autoDespawnDistanceMeters;
        set
        {
            var clamped = Math.Clamp(
                Math.Round(value, 0),
                BridgeProtocolConstants.MinAutoDespawnDistanceMeters,
                BridgeProtocolConstants.MaxAutoDespawnDistanceMeters);
            if (SetSectionProperty(ref _autoDespawnDistanceMeters, clamped))
            {
                AutoDespawnDistanceStat.Load(StatSetting.Fixed(clamped));
            }
        }
    }

    public int MaxSpawnsPerFrame
    {
        get => _maxSpawnsPerFrame;
        set => SetSectionProperty(
            ref _maxSpawnsPerFrame,
            Math.Clamp(value, 1, BridgeProtocolConstants.MaxSpawnsPerFrame));
    }

    public bool DespawnPluginNpcsOnSaveOrUnload
    {
        get => _despawnPluginNpcsOnSaveOrUnload;
        set => SetSectionProperty(ref _despawnPluginNpcsOnSaveOrUnload, value);
    }

    public double BaseDetectionRadiusMeters
    {
        get => _baseDetectionRadiusMeters;
        set => SetSectionProperty(ref _baseDetectionRadiusMeters, Math.Max(50.0, Math.Round(value, 0)));
    }

    public DeadNpcCleanupMode DeadNpcCleanup
    {
        get => _deadNpcCleanup;
        set => SetSectionProperty(ref _deadNpcCleanup, value);
    }

    public bool AllowInCreativeWorlds
    {
        get => _allowInCreativeWorlds;
        set => SetSectionProperty(ref _allowInCreativeWorlds, value);
    }

    public void LoadFrom(CombatModesSettings modes, SafetyGuardSettings safety)
    {
        ArgumentNullException.ThrowIfNull(modes);
        ArgumentNullException.ThrowIfNull(safety);

        RunWhileLoading(() =>
        {
            var waves = modes.Waves ?? new WaveDirectorSettings();
            WavesEnabled = waves.Enabled;
            WaveIntervalMinutes.Load(waves.IntervalMinutes);
            WaveFormation = waves.Formation;
            WaveTarget = waves.Target;
            WaveSpawnMinRadiusMeters = waves.SpawnMinRadiusMeters;
            WaveSpawnMaxRadiusMeters = waves.SpawnMaxRadiusMeters;
            WaveEscalateOverTime = waves.EscalateOverTime;
            WaveEscalationPercentPerWave = waves.EscalationPercentPerWave;

            var ambush = modes.Ambush ?? new AmbushSettings();
            AmbushEnabled = ambush.Enabled;
            AmbushLingerMinutes.Load(ambush.LingerMinutes);
            AmbushSquadSize.Load(ambush.SquadSize);

            var para = modes.Paratroopers ?? new ParatrooperSettings();
            ParatroopersEnabled = para.Enabled;
            ParatrooperDropTarget = para.DropTarget;
            ParatrooperDropPattern = para.DropPattern;
            ParatrooperDropHeightMeters.Load(para.DropHeightMeters);
            ParatrooperSquadSize.Load(para.SquadSize);
            SpawnArrivalSmokeAndFlare = para.SpawnArrivalSmokeAndFlare;
            UseJetpackAirborneTroopers = para.UseJetpackAirborneTroopers;
            JetpackTrooperSharePercent = para.JetpackTrooperSharePercent;

            var chaos = modes.Chaos ?? new ChaosSettings();
            ChaosEnabled = chaos.Enabled;
            RandomizeDoctrinePerEncounter = chaos.RandomizeDoctrinePerEncounter;

            MaxActivePluginNpcs = safety.MaxActivePluginNpcs;
            AutoDespawnDistanceMeters = safety.AutoDespawnDistanceMeters;
            MaxSpawnsPerFrame = safety.MaxSpawnsPerFrame;
            DespawnPluginNpcsOnSaveOrUnload = safety.DespawnPluginNpcsOnSaveOrUnload;
            BaseDetectionRadiusMeters = safety.BaseDetectionRadiusMeters;
            DeadNpcCleanup = safety.DeadNpcCleanup;
            AllowInCreativeWorlds = safety.AllowInCreativeWorlds;
        });
    }

    public CombatModesSettings BuildModesSettings() => new()
    {
        Waves = new WaveDirectorSettings
        {
            Enabled = WavesEnabled,
            IntervalMinutes = WaveIntervalMinutes.ToStatSetting(),
            Formation = WaveFormation,
            Target = WaveTarget,
            SpawnMinRadiusMeters = WaveSpawnMinRadiusMeters,
            SpawnMaxRadiusMeters = WaveSpawnMaxRadiusMeters,
            EscalateOverTime = WaveEscalateOverTime,
            EscalationPercentPerWave = WaveEscalationPercentPerWave
        },
        Ambush = new AmbushSettings
        {
            Enabled = AmbushEnabled,
            LingerMinutes = AmbushLingerMinutes.ToStatSetting(),
            SquadSize = AmbushSquadSize.ToStatSetting()
        },
        Paratroopers = new ParatrooperSettings
        {
            Enabled = ParatroopersEnabled,
            DropTarget = ParatrooperDropTarget,
            DropPattern = ParatrooperDropPattern,
            DropHeightMeters = ParatrooperDropHeightMeters.ToStatSetting(),
            SquadSize = ParatrooperSquadSize.ToStatSetting(),
            SpawnArrivalSmokeAndFlare = SpawnArrivalSmokeAndFlare,
            UseJetpackAirborneTroopers = UseJetpackAirborneTroopers,
            JetpackTrooperSharePercent = JetpackTrooperSharePercent
        },
        Chaos = new ChaosSettings
        {
            Enabled = ChaosEnabled,
            RandomizeDoctrinePerEncounter = RandomizeDoctrinePerEncounter
        }
    };

    public SafetyGuardSettings BuildSafetySettings() => new()
    {
        MaxActivePluginNpcs = MaxActivePluginNpcs,
        AutoDespawnDistanceMeters = AutoDespawnDistanceMeters,
        MaxSpawnsPerFrame = MaxSpawnsPerFrame,
        DespawnPluginNpcsOnSaveOrUnload = DespawnPluginNpcsOnSaveOrUnload,
        BaseDetectionRadiusMeters = BaseDetectionRadiusMeters,
        DeadNpcCleanup = DeadNpcCleanup,
        AllowInCreativeWorlds = AllowInCreativeWorlds
    };
}
