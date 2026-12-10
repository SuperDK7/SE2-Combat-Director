using CommunityToolkit.Mvvm.Input;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// ViewModel for the <c>Smoke, Weather &amp; Grenades</c> tab, including the Phase 0 <c>P0-15</c> NO-GO
/// disabled-with-tooltip frag substitute control, Phase 6 simulated downward-rocket ground explosions,
/// and live native Keen grenade detection indicator.
/// </summary>
public sealed class SmokeWeatherGrenadesTabViewModel : SettingsSectionViewModelBase
{
    private bool _enableNpcSmoke;
    private bool _smokeOnWaveArrival;
    private bool _smokeBlocksNpcSight = true;
    private WeatherDirectiveMode _weatherMode = WeatherDirectiveMode.Off;
    private bool _stormRollsInWithWave;
    private bool _weatherReducesNpcSight = true;

    private bool _enableNativeKeenGrenadesWhenDetected = true;
    private bool _enableNpcGrenades;
    private bool _enableNpcNativeFlashbangs;
    private double _npcNativeFlashbangSharePercent = 25.0;
    private bool _stripVanillaNpcGrenadesWhenDisabled;
    private bool _enableNpcFlashbangSubstitute;
    private bool _enableSimulatedGrenadeExplosions;
    private bool _protectPlayerGridsFromSimulatedGrenades = true;
    private int _maxGrenadesPerNpc = 5;
    private double _simulatedGrenadeExplosionRadiusMeters = 1.5;
    private bool _disableGrenadeVoxelDamage = true;
    private int _grenadeMaxVoxelHardness = 4;
    private bool _disableJetpackExplosionVoxelDamage = true;
    private double _explosionRadiusScale = 1.0;
    private bool _disableVoxelCraterDamage;
    private int _maxRocketVoxelHardness = 10;
    private bool _nativeKeenGrenadesDetected;

    public SmokeWeatherGrenadesTabViewModel(BridgeConnectionViewModel? bridge = null)
    {
        Bridge = bridge;
        if (Bridge is not null)
        {
            Bridge.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(BridgeConnectionViewModel.TriggerGrenadeExplosionToolTip)
                    or nameof(BridgeConnectionViewModel.TriggerSurroundExplosionTestToolTip)
                    or nameof(BridgeConnectionViewModel.SurroundExplosionTestButtonText)
                    or nameof(BridgeConnectionViewModel.IsSurroundExplosionTestActive)
                    or nameof(BridgeConnectionViewModel.SurroundExplosionTestRemainingSeconds)
                    or nameof(BridgeConnectionViewModel.IsConnected)
                    or nameof(BridgeConnectionViewModel.IsInWorld)
                    or nameof(BridgeConnectionViewModel.IsWorldLoading))
                {
                    OnPropertyChanged(nameof(TriggerGrenadeExplosionToolTip));
                    OnPropertyChanged(nameof(TriggerSurroundExplosionTestToolTip));
                    OnPropertyChanged(nameof(SurroundExplosionTestButtonText));
                }
            };
        }

        var sw = new SmokeAndWeatherSettings();
        var gr = new GrenadeSettings();

        SmokeDurationSeconds = RegisterStat(
            "Smoke Cloud Duration",
            "s",
            "Lifetime of spawned tactical smoke clouds.",
            sw.SmokeDurationSeconds,
            5.0, 60.0, tickStep: 1.0, hardMin: 1.0, decimalPlaces: 0);

        SmokeRadiusMeters = RegisterStat(
            "Smoke Cloud Radius",
            "m",
            "3D line-of-sight occlusion sphere radius around active smoke particles.",
            sw.SmokeRadiusMeters,
            2.0, 25.0, tickStep: 0.5, hardMin: 0.5, decimalPlaces: 1);

        SmokeParticleScale = RegisterStat(
            "Smoke Visual Scale",
            "×",
            "Particle scale multiplier for tactical smoke clouds.",
            sw.SmokeParticleScale,
            0.5, 6.0, tickStep: 0.25, hardMin: 0.1, decimalPlaces: 2);

        WeatherDurationMinutes = RegisterStat(
            "Storm Duration",
            "min",
            "Duration of spawned weather events before expiring or clearing.",
            sw.WeatherDurationMinutes,
            1.0, 30.0, tickStep: 0.5, hardMin: 0.25, decimalPlaces: 2);

        FogDensityMultiplier = RegisterStat(
            "Fog Thickness Multiplier",
            "×",
            "Scales vanilla weather FogModifier density in memory (vanilla: 1.0×).",
            sw.FogDensityMultiplier,
            0.2, 5.0, tickStep: 0.1, hardMin: 0.0, decimalPlaces: 2);

        GrenadeFrequencySeconds = RegisterStat(
            "Throw / Flashbang Cooldown",
            "s",
            "Minimum interval between tactical flashbang substitute or native grenade triggers.",
            gr.GrenadeFrequencySeconds,
            5.0, 90.0, tickStep: 1.0, hardMin: 1.0, decimalPlaces: 0);

        GrenadeFuseSeconds = RegisterStat(
            "Native Grenade Fuse",
            "s",
            "Fuse setting prepared for native Keen grenade support once detected.",
            gr.GrenadeFuseSeconds,
            0.5, 10.0, tickStep: 0.25, hardMin: 0.1, decimalPlaces: 2);

        GrenadeDamageMultiplier = RegisterStat(
            "Native Grenade Damage",
            "×",
            "Damage multiplier prepared for native Keen grenade support once detected.",
            gr.GrenadeDamageMultiplier,
            0.25, 4.0, tickStep: 0.1, hardMin: 0.0, decimalPlaces: 2);

        FlashbangDurationSeconds = RegisterStat(
            "Flashbang Disorient Duration",
            "s",
            "How long NPC perception drops to zero after a flashbang substitute.",
            gr.FlashbangDurationSeconds,
            1.0, 12.0, tickStep: 0.5, hardMin: 0.5, decimalPlaces: 1);

        FlashbangRadiusMeters = RegisterStat(
            "Flashbang Effect Radius",
            "m",
            "Radius around the flashbang burst where hostile NPCs lose sight/hearing temporarily.",
            gr.FlashbangRadiusMeters,
            2.0, 25.0, tickStep: 0.5, hardMin: 0.5, decimalPlaces: 1);

        SimulatedExplosionScatterMeters = RegisterStat(
            "Simulated Grenade Scatter",
            "m",
            "Horizontal landing scatter around the player for fuse-telegraphed downward rocket grenades.",
            gr.SimulatedExplosionScatterMeters,
            2.0, 20.0, tickStep: 0.5, hardMin: 1.5, hardMax: 40.0, decimalPlaces: 1);

        SurroundExplosionTestIntervalSeconds = RegisterStat(
            "360° Test Blast Interval",
            "s",
            "Randomized delay range between blasts during the 60-second 360° surround explosion test (default 0.5–3.0 s; raise up to 15 s for slower pacing).",
            gr.SurroundExplosionTestIntervalSeconds,
            0.5, 15.0, tickStep: 0.5, hardMin: 0.5, hardMax: 15.0, decimalPlaces: 1);
        SurroundExplosionTestIntervalSeconds.Changed += () =>
            Bridge?.UpdateSurroundExplosionTestInterval(SurroundExplosionTestIntervalSeconds.ToStatSetting());
        Bridge?.UpdateSurroundExplosionTestInterval(gr.SurroundExplosionTestIntervalSeconds);

        _enableNpcNativeFlashbangs = gr.EnableNpcNativeFlashbangs;
        _npcNativeFlashbangSharePercent = gr.NpcNativeFlashbangSharePercent;
        _stripVanillaNpcGrenadesWhenDisabled = gr.StripVanillaNpcGrenadesWhenDisabled;
        _disableJetpackExplosionVoxelDamage = gr.DisableJetpackExplosionVoxelDamage;

        NpcNativeFlashbangSharePercentStat = RegisterFixedStat(
            "Native Flashbang Share",
            "%",
            "Share of NPC native grenade throws using FlashGrenade instead of FragGrenade when SE2 4.1.1 throwables are active.",
            gr.NpcNativeFlashbangSharePercent,
            0.0, 100.0, tickStep: 5.0, hardMin: 0.0, hardMax: 100.0, decimalPlaces: 0,
            onValueChanged: v =>
            {
                var clamped = Math.Clamp(Math.Round(v, 0), 0.0, 100.0);
                SetProperty(ref _npcNativeFlashbangSharePercent, clamped, nameof(NpcNativeFlashbangSharePercent));
            });
    }

    public BridgeConnectionViewModel? Bridge { get; }

    public IRelayCommand? TriggerGrenadeExplosionCommand => Bridge?.TriggerGrenadeExplosionCommand;

    public string TriggerGrenadeExplosionToolTip =>
        Bridge?.TriggerGrenadeExplosionToolTip ?? "Trigger a simulated downward-rocket ground explosion ahead of the player when connected to SE2.";

    public IRelayCommand? TriggerSurroundExplosionTestCommand => Bridge?.TriggerSurroundExplosionTestCommand;

    public string SurroundExplosionTestButtonText =>
        Bridge?.SurroundExplosionTestButtonText ?? "Test 360° Surround Explosions (60s)";

    public string TriggerSurroundExplosionTestToolTip =>
        Bridge?.TriggerSurroundExplosionTestToolTip ?? "Start a 60-second 360° surround explosion audio test (10–40 m away every 0.5–3.0 s; zero craters & grid-safe) when connected to SE2.";

    public override string SectionKey => "smoke-weather";

    public override string NavigationTitle => "Smoke & Weather";

    public override string PageSubtitle => "Control tactical smoke line-of-sight occlusion, planetary storms, and flashbang substitutes.";

    public override string IconKey => "IconCloudStorm";

    public override string? StatusBadgeText => WeatherMode switch
    {
        WeatherDirectiveMode.Off => EnableNpcSmoke || EnableNpcGrenades || EnableNpcFlashbangSubstitute || EnableSimulatedGrenadeExplosions ? "Tactical" : null,
        WeatherDirectiveMode.Rain => "Rain",
        WeatherDirectiveMode.DenseRain => "Dense Rain",
        WeatherDirectiveMode.AcidRain => "Acid Rain",
        WeatherDirectiveMode.Snow => "Snow",
        WeatherDirectiveMode.Snowstorm => "Snowstorm",
        WeatherDirectiveMode.Sandstorm => "Sandstorm",
        WeatherDirectiveMode.MeteorShower => "Meteors",
        WeatherDirectiveMode.Random => "Random",
        _ => null
    };

    public IReadOnlyList<EnumOption<WeatherDirectiveMode>> WeatherModes { get; } =
    [
        new(WeatherDirectiveMode.Off, "Off (Natural Weather)"),
        new(WeatherDirectiveMode.Rain, "Rain"),
        new(WeatherDirectiveMode.DenseRain, "Dense Rain"),
        new(WeatherDirectiveMode.AcidRain, "Acid Rain (Visual)"),
        new(WeatherDirectiveMode.Snow, "Snow"),
        new(WeatherDirectiveMode.Snowstorm, "Snowstorm"),
        new(WeatherDirectiveMode.Sandstorm, "Sandstorm"),
        new(WeatherDirectiveMode.MeteorShower, "Meteor Shower"),
        new(WeatherDirectiveMode.Random, "Random Weather")
    ];

    public StatSettingViewModel SmokeDurationSeconds { get; }
    public StatSettingViewModel SmokeRadiusMeters { get; }
    public StatSettingViewModel SmokeParticleScale { get; }
    public StatSettingViewModel WeatherDurationMinutes { get; }
    public StatSettingViewModel FogDensityMultiplier { get; }

    public StatSettingViewModel GrenadeFrequencySeconds { get; }
    public StatSettingViewModel GrenadeFuseSeconds { get; }
    public StatSettingViewModel GrenadeDamageMultiplier { get; }
    public StatSettingViewModel FlashbangDurationSeconds { get; }
    public StatSettingViewModel FlashbangRadiusMeters { get; }
    public StatSettingViewModel SimulatedExplosionScatterMeters { get; }
    public StatSettingViewModel SurroundExplosionTestIntervalSeconds { get; }
    public StatSettingViewModel NpcNativeFlashbangSharePercentStat { get; }

    public bool EnableNpcSmoke
    {
        get => _enableNpcSmoke;
        set => SetSectionProperty(ref _enableNpcSmoke, value);
    }

    public bool SmokeOnWaveArrival
    {
        get => _smokeOnWaveArrival;
        set => SetSectionProperty(ref _smokeOnWaveArrival, value);
    }

    public bool SmokeBlocksNpcSight
    {
        get => _smokeBlocksNpcSight;
        set => SetSectionProperty(ref _smokeBlocksNpcSight, value);
    }

    public WeatherDirectiveMode WeatherMode
    {
        get => _weatherMode;
        set => SetSectionProperty(ref _weatherMode, value);
    }

    public bool StormRollsInWithWave
    {
        get => _stormRollsInWithWave;
        set => SetSectionProperty(ref _stormRollsInWithWave, value);
    }

    public bool WeatherReducesNpcSight
    {
        get => _weatherReducesNpcSight;
        set => SetSectionProperty(ref _weatherReducesNpcSight, value);
    }

    public bool EnableNativeKeenGrenadesWhenDetected
    {
        get => _enableNativeKeenGrenadesWhenDetected;
        set => SetSectionProperty(ref _enableNativeKeenGrenadesWhenDetected, value);
    }

    public bool EnableNpcGrenades
    {
        get => _enableNpcGrenades;
        set => SetSectionProperty(ref _enableNpcGrenades, value);
    }

    public bool EnableNpcNativeFlashbangs
    {
        get => _enableNpcNativeFlashbangs;
        set => SetSectionProperty(ref _enableNpcNativeFlashbangs, value);
    }

    public double NpcNativeFlashbangSharePercent
    {
        get => _npcNativeFlashbangSharePercent;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 0), 0.0, 100.0);
            if (SetSectionProperty(ref _npcNativeFlashbangSharePercent, clamped))
            {
                NpcNativeFlashbangSharePercentStat.Load(StatSetting.Fixed(clamped));
            }
        }
    }

    public bool StripVanillaNpcGrenadesWhenDisabled
    {
        get => _stripVanillaNpcGrenadesWhenDisabled;
        set => SetSectionProperty(ref _stripVanillaNpcGrenadesWhenDisabled, value);
    }

    public bool DisableJetpackExplosionVoxelDamage
    {
        get => _disableJetpackExplosionVoxelDamage;
        set => SetSectionProperty(ref _disableJetpackExplosionVoxelDamage, value);
    }

    /// <summary>
    /// Permanently false per Phase 0 <c>P0-15</c> NO-GO.
    /// </summary>
    public bool EnableNpcFragSubstitute
    {
        get => false;
        set => OnPropertyChanged();
    }

    public bool IsNpcFragSubstituteSupported => BridgeProtocolConstants.IsNpcFragSubstituteSupported;

    public string NpcFragSubstituteDisabledReason => BridgeProtocolConstants.NpcFragSubstituteDisabledReason;

    public bool EnableNpcFlashbangSubstitute
    {
        get => _enableNpcFlashbangSubstitute;
        set => SetSectionProperty(ref _enableNpcFlashbangSubstitute, value);
    }

    public bool EnableSimulatedGrenadeExplosions
    {
        get => _enableSimulatedGrenadeExplosions;
        set => SetSectionProperty(ref _enableSimulatedGrenadeExplosions, value);
    }

    public bool ProtectPlayerGridsFromSimulatedGrenades
    {
        get => _protectPlayerGridsFromSimulatedGrenades;
        set => SetSectionProperty(ref _protectPlayerGridsFromSimulatedGrenades, value);
    }

    public int MaxGrenadesPerNpc
    {
        get => _maxGrenadesPerNpc;
        set => SetSectionProperty(ref _maxGrenadesPerNpc, Math.Clamp(value, 1, 20));
    }

    public double SimulatedGrenadeExplosionRadiusMeters
    {
        get => _simulatedGrenadeExplosionRadiusMeters;
        set => SetSectionProperty(ref _simulatedGrenadeExplosionRadiusMeters, Math.Round(Math.Clamp(value, 0.5, 4.0), 2));
    }

    public bool DisableGrenadeVoxelDamage
    {
        get => _disableGrenadeVoxelDamage;
        set
        {
            if (SetSectionProperty(ref _disableGrenadeVoxelDamage, value))
            {
                OnPropertyChanged(nameof(CanEditGrenadeVoxelHardness));
            }
        }
    }

    public int GrenadeMaxVoxelHardness
    {
        get => _grenadeMaxVoxelHardness;
        set => SetSectionProperty(ref _grenadeMaxVoxelHardness, Math.Clamp(value, 0, 10));
    }

    public double ExplosionRadiusScale
    {
        get => _explosionRadiusScale;
        set => SetSectionProperty(ref _explosionRadiusScale, Math.Round(Math.Clamp(value, 0.10, 1.50), 2));
    }

    public bool DisableVoxelCraterDamage
    {
        get => _disableVoxelCraterDamage;
        set
        {
            if (SetSectionProperty(ref _disableVoxelCraterDamage, value))
            {
                OnPropertyChanged(nameof(CanEditGrenadeVoxelHardness));
                OnPropertyChanged(nameof(CanEditRocketVoxelHardness));
            }
        }
    }

    public int MaxRocketVoxelHardness
    {
        get => _maxRocketVoxelHardness;
        set => SetSectionProperty(ref _maxRocketVoxelHardness, Math.Clamp(value, 0, 10));
    }

    public bool CanEditGrenadeVoxelHardness => !DisableGrenadeVoxelDamage && !DisableVoxelCraterDamage;

    public bool CanEditRocketVoxelHardness => !DisableVoxelCraterDamage;

    public string VoxelHardnessScaleHint => "Hardness guide: 0 = No terrain craters, 2 = Snow, 3 = Sand, 4 = Soil (Soft Ground), 6 = Ice, 8 = Stone, 10 = Vanilla Max.";

    public bool NativeKeenGrenadesDetected
    {
        get => _nativeKeenGrenadesDetected;
        set
        {
            if (SetProperty(ref _nativeKeenGrenadesDetected, value))
            {
                OnPropertyChanged(nameof(NativeKeenGrenadesStatusText));
            }
        }
    }

    public string NativeKeenGrenadesStatusText => NativeKeenGrenadesDetected
        ? "Native SE2 4.1.1+ Frag & Flashbang throwables detected in DefinitionManager (downward-rocket strikes mix in automatically when Simulated Explosions are enabled)."
        : "Not present in current SE2 install (auto-scanner checks DefinitionManager on world load).";

    public void LoadFrom(SmokeAndWeatherSettings smokeAndWeather, GrenadeSettings grenades)
    {
        ArgumentNullException.ThrowIfNull(smokeAndWeather);
        ArgumentNullException.ThrowIfNull(grenades);

        RunWhileLoading(() =>
        {
            EnableNpcSmoke = smokeAndWeather.EnableNpcSmoke;
            SmokeOnWaveArrival = smokeAndWeather.SmokeOnWaveArrival;
            SmokeBlocksNpcSight = smokeAndWeather.SmokeBlocksNpcSight;
            SmokeDurationSeconds.Load(smokeAndWeather.SmokeDurationSeconds);
            SmokeRadiusMeters.Load(smokeAndWeather.SmokeRadiusMeters);
            SmokeParticleScale.Load(smokeAndWeather.SmokeParticleScale);

            WeatherMode = smokeAndWeather.WeatherMode;
            StormRollsInWithWave = smokeAndWeather.StormRollsInWithWave;
            WeatherReducesNpcSight = smokeAndWeather.WeatherReducesNpcSight;
            WeatherDurationMinutes.Load(smokeAndWeather.WeatherDurationMinutes);
            FogDensityMultiplier.Load(smokeAndWeather.FogDensityMultiplier);

            EnableNativeKeenGrenadesWhenDetected = grenades.EnableNativeKeenGrenadesWhenDetected;
            EnableNpcGrenades = grenades.EnableNpcGrenades;
            EnableNpcNativeFlashbangs = grenades.EnableNpcNativeFlashbangs;
            NpcNativeFlashbangSharePercent = grenades.NpcNativeFlashbangSharePercent;
            StripVanillaNpcGrenadesWhenDisabled = grenades.StripVanillaNpcGrenadesWhenDisabled;
            GrenadeFrequencySeconds.Load(grenades.GrenadeFrequencySeconds);
            GrenadeFuseSeconds.Load(grenades.GrenadeFuseSeconds);
            GrenadeDamageMultiplier.Load(grenades.GrenadeDamageMultiplier);
            EnableNpcFlashbangSubstitute = grenades.EnableNpcFlashbangSubstitute;
            FlashbangDurationSeconds.Load(grenades.FlashbangDurationSeconds);
            FlashbangRadiusMeters.Load(grenades.FlashbangRadiusMeters);
            EnableSimulatedGrenadeExplosions = grenades.EnableSimulatedGrenadeExplosions;
            ProtectPlayerGridsFromSimulatedGrenades = grenades.ProtectPlayerGridsFromSimulatedGrenades;
            SimulatedExplosionScatterMeters.Load(grenades.SimulatedExplosionScatterMeters);
            MaxGrenadesPerNpc = grenades.MaxGrenadesPerNpc;
            SimulatedGrenadeExplosionRadiusMeters = grenades.SimulatedGrenadeExplosionRadiusMeters;
            DisableGrenadeVoxelDamage = grenades.DisableGrenadeVoxelDamage;
            GrenadeMaxVoxelHardness = grenades.GrenadeMaxVoxelHardness;
            DisableJetpackExplosionVoxelDamage = grenades.DisableJetpackExplosionVoxelDamage;
            ExplosionRadiusScale = grenades.ExplosionRadiusScale;
            DisableVoxelCraterDamage = grenades.DisableVoxelCraterDamage;
            MaxRocketVoxelHardness = grenades.MaxRocketVoxelHardness;
            SurroundExplosionTestIntervalSeconds.Load(grenades.SurroundExplosionTestIntervalSeconds);
            Bridge?.UpdateSurroundExplosionTestInterval(SurroundExplosionTestIntervalSeconds.ToStatSetting());
            OnPropertyChanged(nameof(EnableNpcFragSubstitute));
            OnPropertyChanged(nameof(CanEditGrenadeVoxelHardness));
            OnPropertyChanged(nameof(CanEditRocketVoxelHardness));
        });
    }

    public SmokeAndWeatherSettings BuildSmokeAndWeatherSettings() => new()
    {
        EnableNpcSmoke = EnableNpcSmoke,
        SmokeOnWaveArrival = SmokeOnWaveArrival,
        SmokeDurationSeconds = SmokeDurationSeconds.ToStatSetting(),
        SmokeRadiusMeters = SmokeRadiusMeters.ToStatSetting(),
        SmokeParticleScale = SmokeParticleScale.ToStatSetting(),
        SmokeBlocksNpcSight = SmokeBlocksNpcSight,
        WeatherMode = WeatherMode,
        StormRollsInWithWave = StormRollsInWithWave,
        WeatherDurationMinutes = WeatherDurationMinutes.ToStatSetting(),
        FogDensityMultiplier = FogDensityMultiplier.ToStatSetting(),
        WeatherReducesNpcSight = WeatherReducesNpcSight
    };

    public GrenadeSettings BuildGrenadeSettings() => new()
    {
        EnableNativeKeenGrenadesWhenDetected = EnableNativeKeenGrenadesWhenDetected,
        EnableNpcGrenades = EnableNpcGrenades,
        EnableNpcNativeFlashbangs = EnableNpcNativeFlashbangs,
        NpcNativeFlashbangSharePercent = NpcNativeFlashbangSharePercent,
        StripVanillaNpcGrenadesWhenDisabled = StripVanillaNpcGrenadesWhenDisabled,
        GrenadeFrequencySeconds = GrenadeFrequencySeconds.ToStatSetting(),
        GrenadeFuseSeconds = GrenadeFuseSeconds.ToStatSetting(),
        GrenadeDamageMultiplier = GrenadeDamageMultiplier.ToStatSetting(),
        EnableNpcFragSubstitute = false,
        EnableNpcFlashbangSubstitute = EnableNpcFlashbangSubstitute,
        FlashbangDurationSeconds = FlashbangDurationSeconds.ToStatSetting(),
        FlashbangRadiusMeters = FlashbangRadiusMeters.ToStatSetting(),
        EnableSimulatedGrenadeExplosions = EnableSimulatedGrenadeExplosions,
        ProtectPlayerGridsFromSimulatedGrenades = ProtectPlayerGridsFromSimulatedGrenades,
        SimulatedExplosionScatterMeters = SimulatedExplosionScatterMeters.ToStatSetting(),
        MaxGrenadesPerNpc = MaxGrenadesPerNpc,
        SimulatedGrenadeExplosionRadiusMeters = SimulatedGrenadeExplosionRadiusMeters,
        DisableGrenadeVoxelDamage = DisableGrenadeVoxelDamage,
        GrenadeMaxVoxelHardness = GrenadeMaxVoxelHardness,
        DisableJetpackExplosionVoxelDamage = DisableJetpackExplosionVoxelDamage,
        ExplosionRadiusScale = ExplosionRadiusScale,
        DisableVoxelCraterDamage = DisableVoxelCraterDamage,
        MaxRocketVoxelHardness = MaxRocketVoxelHardness,
        SurroundExplosionTestIntervalSeconds = SurroundExplosionTestIntervalSeconds.ToStatSetting()
    };
}
