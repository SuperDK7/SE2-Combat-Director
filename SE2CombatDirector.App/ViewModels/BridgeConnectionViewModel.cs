using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Contracts.Serialization;
using SE2CombatDirector.Core.Bridge;
using SE2CombatDirector.Core.Launch;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// Manages loopback bridge health/telemetry polling, Space Engineers 2 launch with
/// <c>-plugins:SE2CombatDirectorBridge.dll</c> + per-launch random Bearer token (Decision D3),
/// and manual director trigger actions.
/// </summary>
public sealed partial class BridgeConnectionViewModel : ObservableObject, IDisposable
{
    private const int PostLaunchMaxPollAttempts = 30;
    private static readonly TimeSpan PostLaunchPollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LiveTelemetryPollInterval = TimeSpan.FromSeconds(2.5);

    private readonly ICombatBridgeClient _bridgeClient;
    private readonly ISe2LauncherService _launcherService;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IErrorDialogService _errorDialogService;
    private readonly IShellService _shellService;
    private readonly IFileDialogService _fileDialogService;
    private readonly ITacticalAudioService _tacticalAudioService;
    private readonly TimeProvider _timeProvider;
    private bool _suppressSettingsChanged;

    private CancellationTokenSource? _pollingCts;
    private int _disposed;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ProbeHealthCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshTelemetryCommand))]
    [NotifyCanExecuteChangedFor(nameof(LaunchSe2Command))]
    [NotifyCanExecuteChangedFor(nameof(SpawnWaveNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnParatroopersNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(UnleashRamboNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearPluginNpcsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearWeatherCommand))]
    [NotifyCanExecuteChangedFor(nameof(TriggerFlashbangCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnSupplyDropNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(TriggerGrenadeExplosionCommand))]
    [NotifyCanExecuteChangedFor(nameof(TriggerSurroundExplosionTestCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnExpeditionDropCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnConvoyNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnEnemyBunkerCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartEvacuationCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelEvacuationCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnVipRescueCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnLandingPodCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnWingmanCommand))]
    [NotifyCanExecuteChangedFor(nameof(CycleWingmanOrderCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnNemesisCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReloadSurvivingBossCommand))]
    [NotifyCanExecuteChangedFor(nameof(CallRequisitionSupportCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearEncountersCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleNightVisionCommand))]
    [NotifyCanExecuteChangedFor(nameof(GrantPlayerLoadoutCommand))]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SpawnWaveNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnParatroopersNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(UnleashRamboNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearPluginNpcsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearWeatherCommand))]
    [NotifyCanExecuteChangedFor(nameof(TriggerFlashbangCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnSupplyDropNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(TriggerGrenadeExplosionCommand))]
    [NotifyCanExecuteChangedFor(nameof(TriggerSurroundExplosionTestCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnExpeditionDropCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnConvoyNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnEnemyBunkerCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartEvacuationCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelEvacuationCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnVipRescueCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnLandingPodCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnWingmanCommand))]
    [NotifyCanExecuteChangedFor(nameof(CycleWingmanOrderCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnNemesisCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReloadSurvivingBossCommand))]
    [NotifyCanExecuteChangedFor(nameof(CallRequisitionSupportCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearEncountersCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleNightVisionCommand))]
    [NotifyCanExecuteChangedFor(nameof(GrantPlayerLoadoutCommand))]
    [NotifyPropertyChangedFor(nameof(CanRunWorldDirectorActions))]
    [NotifyPropertyChangedFor(nameof(CanResetOrClearBridge))]
    [NotifyPropertyChangedFor(nameof(SpawnWaveToolTip))]
    [NotifyPropertyChangedFor(nameof(SpawnParatroopersToolTip))]
    [NotifyPropertyChangedFor(nameof(UnleashRamboToolTip))]
    [NotifyPropertyChangedFor(nameof(ClearPluginNpcsToolTip))]
    [NotifyPropertyChangedFor(nameof(ClearWeatherToolTip))]
    [NotifyPropertyChangedFor(nameof(TriggerFlashbangToolTip))]
    [NotifyPropertyChangedFor(nameof(SpawnSupplyDropToolTip))]
    [NotifyPropertyChangedFor(nameof(TriggerGrenadeExplosionToolTip))]
    [NotifyPropertyChangedFor(nameof(TriggerSurroundExplosionTestToolTip))]
    [NotifyPropertyChangedFor(nameof(ToggleNightVisionToolTip))]
    [NotifyPropertyChangedFor(nameof(GrantPlayerLoadoutToolTip))]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isGameReady;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SpawnWaveNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnParatroopersNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(UnleashRamboNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearPluginNpcsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearWeatherCommand))]
    [NotifyCanExecuteChangedFor(nameof(TriggerFlashbangCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnSupplyDropNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(TriggerGrenadeExplosionCommand))]
    [NotifyCanExecuteChangedFor(nameof(TriggerSurroundExplosionTestCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnExpeditionDropCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnConvoyNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnEnemyBunkerCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartEvacuationCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelEvacuationCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnVipRescueCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnLandingPodCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnWingmanCommand))]
    [NotifyCanExecuteChangedFor(nameof(CycleWingmanOrderCommand))]
    [NotifyCanExecuteChangedFor(nameof(SpawnNemesisCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReloadSurvivingBossCommand))]
    [NotifyCanExecuteChangedFor(nameof(CallRequisitionSupportCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearEncountersCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleNightVisionCommand))]
    [NotifyCanExecuteChangedFor(nameof(GrantPlayerLoadoutCommand))]
    [NotifyPropertyChangedFor(nameof(CanRunWorldDirectorActions))]
    [NotifyPropertyChangedFor(nameof(SpawnWaveToolTip))]
    [NotifyPropertyChangedFor(nameof(SpawnParatroopersToolTip))]
    [NotifyPropertyChangedFor(nameof(UnleashRamboToolTip))]
    [NotifyPropertyChangedFor(nameof(ClearPluginNpcsToolTip))]
    [NotifyPropertyChangedFor(nameof(ClearWeatherToolTip))]
    [NotifyPropertyChangedFor(nameof(TriggerFlashbangToolTip))]
    [NotifyPropertyChangedFor(nameof(SpawnSupplyDropToolTip))]
    [NotifyPropertyChangedFor(nameof(TriggerGrenadeExplosionToolTip))]
    [NotifyPropertyChangedFor(nameof(TriggerSurroundExplosionTestToolTip))]
    [NotifyPropertyChangedFor(nameof(ToggleNightVisionToolTip))]
    [NotifyPropertyChangedFor(nameof(GrantPlayerLoadoutToolTip))]
    private bool _isInWorld;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpawnWaveToolTip))]
    [NotifyPropertyChangedFor(nameof(SpawnParatroopersToolTip))]
    [NotifyPropertyChangedFor(nameof(UnleashRamboToolTip))]
    [NotifyPropertyChangedFor(nameof(ClearPluginNpcsToolTip))]
    [NotifyPropertyChangedFor(nameof(ClearWeatherToolTip))]
    [NotifyPropertyChangedFor(nameof(TriggerFlashbangToolTip))]
    [NotifyPropertyChangedFor(nameof(SpawnSupplyDropToolTip))]
    [NotifyPropertyChangedFor(nameof(TriggerGrenadeExplosionToolTip))]
    [NotifyPropertyChangedFor(nameof(TriggerSurroundExplosionTestToolTip))]
    [NotifyPropertyChangedFor(nameof(ToggleNightVisionToolTip))]
    [NotifyPropertyChangedFor(nameof(GrantPlayerLoadoutToolTip))]
    private bool _isWorldLoading;

    [ObservableProperty]
    private string _worldReadinessStatus = string.Empty;

    [ObservableProperty]
    private bool _isConnectionSettingsExpanded;

    [ObservableProperty]
    private bool _autoPollTelemetry = true;

    [ObservableProperty]
    private int _port = BridgeProtocolConstants.DefaultPort;

    [ObservableProperty]
    private string _bearerToken = string.Empty;

    [ObservableProperty]
    private string _se2InstallDirOverride = string.Empty;

    [ObservableProperty]
    private string _pluginDllPathOverride = string.Empty;

    [ObservableProperty]
    private string _connectionBadgeText = "Offline";

    [ObservableProperty]
    private string _connectionStateKind = "Offline";

    [ObservableProperty]
    private string _lastCheckedText = "Not checked yet";

    [ObservableProperty]
    private string _bridgeSummaryText = $"Loopback 127.0.0.1:{BridgeProtocolConstants.DefaultPort} — launch SE2 or probe health.";

    [ObservableProperty]
    private string _coLaunchPluginsSummaryText = "ProtoBridge co-launch: checking registered companion plugins...";

    [ObservableProperty]
    private bool _coLaunchWithOtherAppsEnabled = true;

    [ObservableProperty]
    private bool _isDirectorActive;

    [ObservableProperty]
    private bool _isCreativeMode;

    [ObservableProperty]
    private bool _isBlockedByCreativeMode;

    [ObservableProperty]
    private bool _isSe2RunningWithoutBridge;

    [ObservableProperty]
    private string? _bridgeLogPath;

    [ObservableProperty]
    private string? _appDataPath;

    // Live Telemetry Strip fields
    [ObservableProperty]
    private int _hostilesAlive;

    [ObservableProperty]
    private int _boatmenAlive;

    [ObservableProperty]
    private int _jetpackHostilesAlive;

    [ObservableProperty]
    private int _trackedPluginNpcs;

    [ObservableProperty]
    private int _maxActivePluginNpcs = BridgeProtocolConstants.DefaultActiveNpcCap;

    [ObservableProperty]
    private int _currentWaveNumber;

    [ObservableProperty]
    private string _nextWaveCountdownText = "--";

    [ObservableProperty]
    private string _nearestGridSummaryText = "--";

    [ObservableProperty]
    private int _activeSmokeEffects;

    [ObservableProperty]
    private int _activeParatroopers;

    [ObservableProperty]
    private int _activeSupplyDrops;

    [ObservableProperty]
    private int _detectedPlayerAntennas;

    [ObservableProperty]
    private int _mutatedFieldsSnapshotted;

    [ObservableProperty]
    private string _liveDefinitionsSummaryText = "Waiting for live SE2 telemetry...";

    // Phase 7 Live Director Telemetry fields
    [ObservableProperty]
    private bool _isNighttime;

    [ObservableProperty]
    private string _dayNightDisplayText = "Daylight";

    [ObservableProperty]
    private string _baseThreatTierText = "Tier 1.0×";

    [ObservableProperty]
    private string _activeObjectiveSummary = "None";

    [ObservableProperty]
    private string _wingmanStatusText = "Standby";

    [ObservableProperty]
    private string _activeNemesisName = "None";

    [ObservableProperty]
    private int _requisitionPoints;

    [ObservableProperty]
    private string _evacuationCountdownText = "--";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NightVisionStatusText))]
    private bool _isNightVisionActive;

    [ObservableProperty]
    private string _inCombatMusicState = "Ambient";

    [ObservableProperty]
    private bool _isWarDemoActive;

    [ObservableProperty]
    private string _warDemoBadgeText = string.Empty;

    [ObservableProperty]
    private string _warDemoStatusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SurroundExplosionTestButtonText))]
    [NotifyPropertyChangedFor(nameof(SurroundExplosionTestShortButtonText))]
    [NotifyPropertyChangedFor(nameof(TriggerSurroundExplosionTestToolTip))]
    private bool _isSurroundExplosionTestActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SurroundExplosionTestButtonText))]
    [NotifyPropertyChangedFor(nameof(SurroundExplosionTestShortButtonText))]
    private int? _surroundExplosionTestRemainingSeconds;

    private StatSetting _surroundExplosionTestInterval = StatSetting.Random(0.5, 3.0);
    private PlayerLoadoutSettings _playerLoadout = new();
    private EmergencyEvacuationSettings _evacuationSettings = new();

    public BridgeConnectionViewModel(
        ICombatBridgeClient bridgeClient,
        ISe2LauncherService launcherService,
        IUiDispatcher uiDispatcher,
        IErrorDialogService errorDialogService,
        IShellService shellService,
        TimeProvider? timeProvider = null,
        ITacticalAudioService? tacticalAudioService = null,
        IFileDialogService? fileDialogService = null)
    {
        _bridgeClient = bridgeClient ?? throw new ArgumentNullException(nameof(bridgeClient));
        _launcherService = launcherService ?? throw new ArgumentNullException(nameof(launcherService));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        _errorDialogService = errorDialogService ?? throw new ArgumentNullException(nameof(errorDialogService));
        _shellService = shellService ?? throw new ArgumentNullException(nameof(shellService));
        _fileDialogService = fileDialogService ?? NullFileDialogService.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _tacticalAudioService = tacticalAudioService ?? NullTacticalAudioService.Instance;

        var opts = _bridgeClient.CurrentOptions;
        if (Uri.TryCreate(opts.BaseUrl, UriKind.Absolute, out var uri) && uri.Port > 0)
        {
            _port = uri.Port;
        }

        _bearerToken = _bridgeClient.HasExplicitBearerTokenOverride
            ? (opts.BearerToken?.Trim() ?? string.Empty)
            : string.Empty;

        _coLaunchWithOtherAppsEnabled = _launcherService.IsCompanionPluginCoLaunchEnabled();
        RefreshCoLaunchPluginsSummary();
    }

    public event Action<string>? StatusPublished;

    public event Action<bool>? NativeGrenadesDetectedChanged;

    public event Action? ClearPluginNpcsRequested;

    public event Action<CombatTelemetrySnapshot>? TelemetrySnapshotUpdated;

    public event Action? UserSettingsChanged;

    public ObservableCollection<ActiveNpcTelemetryDto> ActiveNpcs { get; } = [];

    public bool HasActiveNpcs => ActiveNpcs.Count > 0;

    public bool IsNotBusy => !IsBusy;

    public bool CanRunWorldDirectorActions => IsNotBusy && IsConnected && IsInWorld;

    public bool CanResetOrClearBridge => IsNotBusy && IsConnected;

    public string SpawnWaveToolTip => BuildDirectorActionToolTip("Immediately summon an escalating Siege Wave around your Base/Player.");

    public string SpawnParatroopersToolTip => BuildDirectorActionToolTip("Deploy an airborne Paratrooper drop squad right now.");

    public string UnleashRamboToolTip => BuildDirectorActionToolTip("Spawn Protocol: RAMBO boss and configured escort guards immediately.");

    public string ClearPluginNpcsToolTip => BuildDirectorActionToolTip("Despawn all plugin-spawned hostiles/bosses without reverting definition sliders.");

    public string ClearWeatherToolTip => BuildDirectorActionToolTip("Clear active weather events spawned on planets.");

    public string TriggerFlashbangToolTip => BuildDirectorActionToolTip("Trigger a tactical flashbang substitute near the player (disorients nearby NPCs).");

    public string SpawnSupplyDropToolTip => BuildDirectorActionToolTip("Deploy a contested Supply Drop crate with a hovering beacon near the player.");

    public string TriggerGrenadeExplosionToolTip => BuildDirectorActionToolTip("Trigger a downward-rocket ground explosion ahead of the player (works independently of native 4.1.1 grenades).");

    public string SurroundExplosionTestButtonText =>
        IsSurroundExplosionTestActive
            ? (SurroundExplosionTestRemainingSeconds is > 0
                ? $"Stop 360° Surround Test ({SurroundExplosionTestRemainingSeconds}s)"
                : "Stop 360° Surround Test")
            : "Test 360° Surround Explosions (60s)";

    public string SurroundExplosionTestShortButtonText =>
        IsSurroundExplosionTestActive
            ? (SurroundExplosionTestRemainingSeconds is > 0
                ? $"Stop 360° ({SurroundExplosionTestRemainingSeconds}s)"
                : "Stop 360°")
            : "360° Boom (60s)";

    public string TriggerSurroundExplosionTestToolTip => BuildDirectorActionToolTip(
        IsSurroundExplosionTestActive
            ? "Click to stop the active 60-second 360° surround explosion audio test early."
            : $"Start a 60-second 360° surround explosion audio test (10–40 m away at random angles {FormatSurroundIntervalLabel()}; zero craters & grid-safe).");

    public string ToggleNightVisionToolTip => BuildDirectorActionToolTip("Toggle SE2 4.1.1 Tactical Suit Night Vision via NightVisionSessionComponent.");

    public string GrantPlayerLoadoutToolTip => BuildDirectorActionToolTip(
        "Immediately grant your configured Battle Loadout (top-up-to-minimum; drops a Battle Loadout Crate 2.5 m ahead if backpack is full).");

    public string NightVisionStatusText => IsNightVisionActive ? "NV ON" : "NV OFF";

    public void UpdateSurroundExplosionTestInterval(StatSetting? interval)
    {
        _surroundExplosionTestInterval = interval ?? StatSetting.Random(0.5, 3.0);
        OnPropertyChanged(nameof(TriggerSurroundExplosionTestToolTip));
    }

    public void UpdatePlayerLoadout(PlayerLoadoutSettings? loadout)
    {
        _playerLoadout = loadout ?? new PlayerLoadoutSettings();
    }

    public void UpdateEvacuationSettings(EmergencyEvacuationSettings? evacuation)
    {
        _evacuationSettings = evacuation ?? new EmergencyEvacuationSettings();
    }

    private (double MinSeconds, double MaxSeconds) ResolveSurroundIntervalBounds()
    {
        var setting = _surroundExplosionTestInterval;
        if (setting.Mode == StatSettingMode.Random)
        {
            var min = Math.Clamp(setting.Min, 0.5, 15.0);
            var max = Math.Clamp(setting.Max, 0.5, 15.0);
            return min <= max ? (min, max) : (max, min);
        }

        var fixedVal = Math.Clamp(setting.Value, 0.5, 15.0);
        return (fixedVal, fixedVal);
    }

    private string FormatSurroundIntervalLabel()
    {
        var (min, max) = ResolveSurroundIntervalBounds();
        return Math.Abs(max - min) <= 0.01
            ? $"every {min:0.0} s"
            : $"every {min:0.0}–{max:0.0} s";
    }

    public void UpdateMaxNpcCapDisplay(int maxCap) =>
        MaxActivePluginNpcs = Math.Clamp(maxCap, BridgeProtocolConstants.MinActiveNpcCap, BridgeProtocolConstants.MaxActiveNpcCap);

    public void ApplyPersistedUiSettings(int port, string? se2InstallDirOverride, string? pluginDllPathOverride, bool autoPollTelemetry)
    {
        _suppressSettingsChanged = true;
        try
        {
            if (port is > 0 and <= 65535)
            {
                Port = port;
            }

            Se2InstallDirOverride = se2InstallDirOverride ?? string.Empty;
            PluginDllPathOverride = pluginDllPathOverride ?? string.Empty;
            AutoPollTelemetry = autoPollTelemetry;
        }
        finally
        {
            _suppressSettingsChanged = false;
        }
    }

    partial void OnPortChanged(int value)
    {
        if (!_suppressSettingsChanged)
        {
            UserSettingsChanged?.Invoke();
            EnsureCompanionPluginRegistered();
        }
    }

    partial void OnSe2InstallDirOverrideChanged(string value)
    {
        if (!_suppressSettingsChanged) UserSettingsChanged?.Invoke();
    }

    partial void OnPluginDllPathOverrideChanged(string value)
    {
        if (!_suppressSettingsChanged)
        {
            UserSettingsChanged?.Invoke();
            EnsureCompanionPluginRegistered();
        }
    }

    partial void OnAutoPollTelemetryChanged(bool value)
    {
        if (!_suppressSettingsChanged) UserSettingsChanged?.Invoke();

        if (value && IsConnected)
        {
            StartLiveTelemetryLoop();
        }
        else if (!value)
        {
            CancelPolling();
        }
    }

    partial void OnCoLaunchWithOtherAppsEnabledChanged(bool value)
    {
        if (_suppressSettingsChanged)
        {
            return;
        }

        var dllOverride = string.IsNullOrWhiteSpace(PluginDllPathOverride) ? null : PluginDllPathOverride;
        _launcherService.TrySetCompanionPluginCoLaunchEnabled(value, dllOverride, Port);
        RefreshCoLaunchPluginsSummary();
    }

    public void EnsureCompanionPluginRegistered()
    {
        var dllOverride = string.IsNullOrWhiteSpace(PluginDllPathOverride) ? null : PluginDllPathOverride;
        _launcherService.TryRegisterCompanionPlugin(dllOverride, Port);
        RefreshCoLaunchPluginsSummary();
    }

    public void RefreshCoLaunchPluginsSummary()
    {
        var prevSuppress = _suppressSettingsChanged;
        _suppressSettingsChanged = true;
        try
        {
            CoLaunchWithOtherAppsEnabled = _launcherService.IsCompanionPluginCoLaunchEnabled();
        }
        finally
        {
            _suppressSettingsChanged = prevSuppress;
        }

        if (!CoLaunchWithOtherAppsEnabled)
        {
            CoLaunchPluginsSummaryText =
                "ProtoBridge co-launch disabled: other apps (e.g. Grid Designer) will NOT load Combat Director. Launching from Combat Director still loads it.";
            return;
        }

        var registered = _launcherService.GetRegisteredCompanionPlugins();
        if (registered.Count == 0)
        {
            CoLaunchPluginsSummaryText =
                "ProtoBridge co-launch enabled (Standby-safe): auto-registers on launch (%LocalAppData%\\SE2-ProtoBridge\\plugins.json) and stays Vanilla until you click Apply Live.";
            return;
        }

        var enabledPeers = registered
            .Where(p => p.Enabled && p.DllExists && !string.Equals(p.PluginId, Se2LauncherService.PluginRegistryId, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.AppName)
            .ToList();

        CoLaunchPluginsSummaryText = enabledPeers.Count > 0
            ? $"ProtoBridge co-launch enabled (Standby-safe): Combat Director + {enabledPeers.Count} peer app(s) ({string.Join(", ", enabledPeers)}). Starts in Vanilla Standby until activated."
            : "ProtoBridge co-launch enabled (Standby-safe): Combat Director registered (starts in Vanilla Standby until activated).";
    }

    public async Task ProbeHealthSilentAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || IsBusy)
        {
            return;
        }

        EnsureCompanionPluginRegistered();

        if (!TryApplyEndpointConfig(out _))
        {
            return;
        }

        try
        {
            var health = await _bridgeClient.ProbeHealthAsync(cancellationToken);
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            BridgeTelemetryResult? telemetry = health.IsReachable
                ? await _bridgeClient.GetTelemetryAsync(cancellationToken)
                : null;
            var se2Running = !health.IsReachable && health.StatusCode != 401 && _launcherService.IsSe2ProcessRunning();

            await _uiDispatcher.InvokeAsync(() =>
            {
                ApplyHealthAndTelemetry(health, telemetry, se2Running);
                if ((health.IsReachable || se2Running) && AutoPollTelemetry)
                {
                    StartLiveTelemetryLoop();
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task ProbeHealthAsync(CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return;
        }

        EnsureCompanionPluginRegistered();

        if (!TryApplyEndpointConfig(out var configError))
        {
            _uiDispatcher.InvokeOrPost(() => PublishStatus(configError));
            return;
        }

        await _uiDispatcher.InvokeAsync(() =>
        {
            IsBusy = true;
            ConnectionBadgeText = "Checking...";
            ConnectionStateKind = "Checking";
        });
        try
        {
            var health = await _bridgeClient.ProbeHealthAsync(cancellationToken);
            BridgeTelemetryResult? telemetry = health.IsReachable
                ? await _bridgeClient.GetTelemetryAsync(cancellationToken)
                : null;
            var se2Running = !health.IsReachable && health.StatusCode != 401 && _launcherService.IsSe2ProcessRunning();

            await _uiDispatcher.InvokeAsync(() =>
            {
                ApplyHealthAndTelemetry(health, telemetry, se2Running);
                PublishStatus(BridgeSummaryText);
                if ((health.IsReachable || se2Running) && AutoPollTelemetry)
                {
                    StartLiveTelemetryLoop();
                }
            });
        }
        catch (OperationCanceledException)
        {
            _uiDispatcher.InvokeOrPost(() => PublishStatus("Bridge health check cancelled."));
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() =>
            {
                MarkOffline($"Health check failed: {ex.Message}");
                PublishStatus(BridgeSummaryText);
            });
        }
        finally
        {
            _uiDispatcher.InvokeOrPost(() => IsBusy = false);
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task RefreshTelemetryAsync(CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return;
        }

        if (!TryApplyEndpointConfig(out var configError))
        {
            _uiDispatcher.InvokeOrPost(() => PublishStatus(configError));
            return;
        }

        await _uiDispatcher.InvokeAsync(() => IsBusy = true);
        try
        {
            var health = await _bridgeClient.ProbeHealthAsync(cancellationToken);
            var telemetry = health.IsReachable
                ? await _bridgeClient.GetTelemetryAsync(cancellationToken)
                : null;

            await _uiDispatcher.InvokeAsync(() =>
            {
                ApplyHealthAndTelemetry(health, telemetry);
                PublishStatus(health.IsReachable
                    ? $"Telemetry refreshed: {HostilesAlive} hostile(s), Wave #{CurrentWaveNumber}."
                    : BridgeSummaryText);
            });
        }
        finally
        {
            _uiDispatcher.InvokeOrPost(() => IsBusy = false);
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task LaunchSe2Async(CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return;
        }

        if (!TryApplyEndpointConfig(out var configError))
        {
            _uiDispatcher.InvokeOrPost(() => PublishStatus(configError));
            return;
        }

        CancelPolling();
        await _uiDispatcher.InvokeAsync(() =>
        {
            IsBusy = true;
            ConnectionBadgeText = "Checking...";
            ConnectionStateKind = "Checking";
        });

        try
        {
            var existing = await _bridgeClient.ProbeHealthAsync(cancellationToken);
            if (existing.IsReachable)
            {
                var telemetry = await _bridgeClient.GetTelemetryAsync(cancellationToken);
                await _uiDispatcher.InvokeAsync(() =>
                {
                    ApplyHealthAndTelemetry(existing, telemetry);
                    PublishStatus($"Space Engineers 2 is already running and connected on 127.0.0.1:{Port}.");
                });
                return;
            }

            if (existing.StatusCode == 401)
            {
                await _uiDispatcher.InvokeAsync(() =>
                {
                    ConnectionBadgeText = "Auth Required";
                    ConnectionStateKind = "Warning";
                    BridgeSummaryText = $"SE2 Bridge is running on 127.0.0.1:{Port} and rejected the current Bearer token (HTTP 401).";
                    PublishStatus(BridgeSummaryText);
                });
                return;
            }

            var requestedToken = string.IsNullOrWhiteSpace(BearerToken) ? null : BearerToken.Trim();
            var launchResult = await _launcherService.LaunchAsync(
                new Se2LaunchRequest(
                    Port: Port,
                    BearerToken: requestedToken,
                    Se2InstallDirOverride: string.IsNullOrWhiteSpace(Se2InstallDirOverride) ? null : Se2InstallDirOverride,
                    PluginDllPathOverride: string.IsNullOrWhiteSpace(PluginDllPathOverride) ? null : PluginDllPathOverride),
                cancellationToken);

            // R-01: Auto-open Folder Picker when Space Engineers 2 is installed in a non-standard folder.
            if (!launchResult.Launched && launchResult.FailureKind == Se2LaunchFailureKind.Se2NotFound)
            {
                string? pickedFolder = null;
                await _uiDispatcher.InvokeAsync(() =>
                {
                    pickedFolder = _fileDialogService.PickFolder(
                        "Locate your Space Engineers 2 Install Folder (contains Game2\\SpaceEngineers2.exe)",
                        string.IsNullOrWhiteSpace(Se2InstallDirOverride) ? null : Se2InstallDirOverride);
                });

                if (!string.IsNullOrWhiteSpace(pickedFolder))
                {
                    await _uiDispatcher.InvokeAsync(() => Se2InstallDirOverride = pickedFolder);
                    launchResult = await _launcherService.LaunchAsync(
                        new Se2LaunchRequest(
                            Port: Port,
                            BearerToken: requestedToken,
                            Se2InstallDirOverride: pickedFolder,
                            PluginDllPathOverride: string.IsNullOrWhiteSpace(PluginDllPathOverride) ? null : PluginDllPathOverride),
                        cancellationToken);
                }
            }

            if (!launchResult.Launched)
            {
                await _uiDispatcher.InvokeAsync(() =>
                {
                    RefreshCoLaunchPluginsSummary();
                    if (launchResult.FailureKind == Se2LaunchFailureKind.Se2AlreadyRunningWithoutPlugin)
                    {
                        MarkSe2RunningWithoutBridge(launchResult.StatusMessage);
                        PublishStatus(BridgeSummaryText);
                        _errorDialogService.ShowWarning("Restart Space Engineers 2 Required", launchResult.StatusMessage);
                        if (AutoPollTelemetry)
                        {
                            StartLiveTelemetryLoop();
                        }

                        return;
                    }

                    MarkOffline(launchResult.ErrorMessage ?? launchResult.StatusMessage);
                    PublishStatus(BridgeSummaryText);
                    var dialogTitle = launchResult.FailureKind == Se2LaunchFailureKind.PluginMissingUnextractedZip
                        ? "Extract ZIP First"
                        : "Launch Proto SE2 Failed";
                    _errorDialogService.ShowWarning(dialogTitle, launchResult.StatusMessage);
                });
                return;
            }

            await _uiDispatcher.InvokeAsync(() =>
            {
                RefreshCoLaunchPluginsSummary();
                _bridgeClient.Configure(new CombatBridgeClientOptions(
                    BaseUrl: $"http://{BridgeProtocolConstants.LoopbackHost}:{launchResult.Port}",
                    BearerToken: requestedToken));
                _bridgeClient.SetLaunchSessionToken(requestedToken is null ? launchResult.BearerToken : null);

                ConnectionBadgeText = "Launching Proto SE2...";
                ConnectionStateKind = "Checking";
                BridgeSummaryText = launchResult.StatusMessage;
                PublishStatus($"{launchResult.StatusMessage} Click Allow/OK if Steam prompts for -plugins:. Waiting for handshake...");
                StartPostLaunchPolling();
            });
        }
        catch (OperationCanceledException)
        {
            _uiDispatcher.InvokeOrPost(() => PublishStatus("Proto SE2 launch cancelled."));
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() =>
            {
                MarkOffline($"Launch failed: {ex.Message}");
                PublishStatus(BridgeSummaryText);
                _errorDialogService.ShowError("Launch Proto SE2 Error", ex.Message);
            });
        }
        finally
        {
            _uiDispatcher.InvokeOrPost(() => IsBusy = false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task SpawnWaveNowAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.SpawnWave, "Summoning Siege Wave...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task SpawnParatroopersNowAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.SpawnParatroopers, "Deploying Paratroopers...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task UnleashRamboNowAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.UnleashRambo, "Unleashing Protocol: RAMBO...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task ClearPluginNpcsAsync(CancellationToken cancellationToken)
    {
        ClearPluginNpcsRequested?.Invoke();
        return RunBridgeActionAsync(BridgeProtocolConstants.Actions.ClearPluginNpcs, "Clearing plugin-spawned NPCs...", cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task ClearWeatherAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.ClearWeather, "Clearing weather events...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task TriggerFlashbangAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.Flashbang, "Triggering flashbang substitute...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task SpawnSupplyDropNowAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.SpawnSupplyDrop, "Deploying contested Supply Drop...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task TriggerGrenadeExplosionAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.TriggerGrenadeExplosion, "Triggering simulated ground grenade explosion...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task TriggerSurroundExplosionTestAsync(CancellationToken cancellationToken)
    {
        if (IsSurroundExplosionTestActive)
        {
            return RunBridgeActionAsync(
                BridgeProtocolConstants.Actions.SurroundExplosionTest,
                "Stopping 360° surround explosion test...",
                cancellationToken);
        }

        var (minSec, maxSec) = ResolveSurroundIntervalBounds();
        var parameters = JsonSerializer.SerializeToElement(new
        {
            minIntervalSeconds = Math.Round(minSec, 2),
            maxIntervalSeconds = Math.Round(maxSec, 2)
        });
        return RunBridgeActionAsync(
            BridgeProtocolConstants.Actions.SurroundExplosionTest,
            $"Starting 60s 360° surround explosion test (10–40 m, {FormatSurroundIntervalLabel()})...",
            cancellationToken,
            parameters);
    }

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task SpawnExpeditionDropAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.SpawnExpeditionDrop, "Deploying long-range Expedition Drop / Satellite...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task SpawnConvoyNowAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.SpawnConvoy, "Dispatching Planetary Transport Convoy...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task SpawnEnemyBunkerAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.SpawnEnemyBunker, "Constructing Enemy Command Bunker...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task StartEvacuationAsync(CancellationToken cancellationToken)
    {
        var parameters = JsonSerializer.SerializeToElement(
            new { evacuation = _evacuationSettings },
            CombatJsonOptions.Compact);
        return RunBridgeActionAsync(
            BridgeProtocolConstants.Actions.StartEvacuation,
            "Initiating Emergency Evacuation countdown...",
            cancellationToken,
            parameters);
    }

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task CancelEvacuationAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.CancelEvacuation, "Aborting Evacuation sequence...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task SpawnVipRescueAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.SpawnVipRescue, "Transmitting VIP / Downed Pilot Mayday encounter...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task SpawnLandingPodAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.SpawnLandingPod, "Launching Orbital Drop-Pod encounter...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task SpawnWingmanAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.SpawnWingman, "Deploying Allied SPERA Wingman...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task DespawnWingmanAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.DespawnWingman, "Dismissing Allied SPERA Wingman...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task CycleWingmanOrderAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.IssueWingmanOrder, "Cycling Wingman Tactical Order...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task SpawnNemesisAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.SpawnNemesis, "Summoning Planetary Nemesis Rival...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task ReloadSurvivingBossAsync(string? rivalId, CancellationToken cancellationToken)
    {
        JsonElement? parameters = string.IsNullOrWhiteSpace(rivalId)
            ? null
            : JsonSerializer.SerializeToElement(new { rivalId });
        return RunBridgeActionAsync(BridgeProtocolConstants.Actions.ReloadSurvivingBoss, "Reloading surviving Nemesis Boss...", cancellationToken, parameters);
    }

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task CallRequisitionSupportAsync(RequisitionSupportKind? supportKind, CancellationToken cancellationToken)
    {
        var resolvedKind = supportKind ?? RequisitionSupportKind.AlliedSupplyDrop;
        var parameters = JsonSerializer.SerializeToElement(new { supportKind = resolvedKind.ToString() });
        return RunBridgeActionAsync(BridgeProtocolConstants.Actions.CallRequisitionSupport, $"Calling Requisition Support ({resolvedKind})...", cancellationToken, parameters);
    }

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task ClearEncountersAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.ClearEncounters, "Clearing unclaimed encounter grids and objectives...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task ToggleNightVisionAsync(CancellationToken cancellationToken) =>
        RunBridgeActionAsync(BridgeProtocolConstants.Actions.ToggleNightVision, "Toggling SE2 4.1.1 Tactical Suit Night Vision...", cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRunWorldDirectorActions))]
    private Task GrantPlayerLoadoutAsync(CancellationToken cancellationToken)
    {
        var parameters = JsonSerializer.SerializeToElement(
            new { loadout = _playerLoadout },
            CombatJsonOptions.Compact);
        return RunBridgeActionAsync(
            BridgeProtocolConstants.Actions.GrantPlayerLoadout,
            "Granting configured Battle Loadout...",
            cancellationToken,
            parameters);
    }

    [RelayCommand]
    private void BrowseSe2InstallDir()
    {
        var picked = _fileDialogService.PickFolder(
            "Select Space Engineers 2 Install Folder",
            string.IsNullOrWhiteSpace(Se2InstallDirOverride) ? null : Se2InstallDirOverride);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            Se2InstallDirOverride = picked;
            PublishStatus($"Set Space Engineers 2 install folder to '{picked}'.");
        }
    }

    [RelayCommand]
    private void BrowsePluginDll()
    {
        var initialDir = string.IsNullOrWhiteSpace(PluginDllPathOverride)
            ? AppContext.BaseDirectory
            : Path.GetDirectoryName(PluginDllPathOverride);
        var picked = _fileDialogService.PickFile(
            "Select SE2CombatDirectorBridge.dll",
            "SE2 Plugin DLL (*.dll)|*.dll|All files (*.*)|*.*",
            initialDir);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            PluginDllPathOverride = picked;
            PublishStatus($"Set plugin DLL path to '{picked}'.");
        }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        var folder = !string.IsNullOrWhiteSpace(BridgeLogPath)
            ? Path.GetDirectoryName(BridgeLogPath)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                BridgeProtocolConstants.AppDataFolderName,
                BridgeProtocolConstants.LogsFolderName);

        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        if (!_shellService.TryOpenFolder(folder, out var errorMessage))
        {
            PublishStatus($"Unable to open logs folder: {errorMessage}");
        }
    }

    public async Task RefreshTelemetryAfterBridgeMutationAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var health = await _bridgeClient.ProbeHealthAsync(cancellationToken);
        var telemetry = health.IsReachable
            ? await _bridgeClient.GetTelemetryAsync(cancellationToken)
            : null;

        await _uiDispatcher.InvokeAsync(() =>
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            ApplyHealthAndTelemetry(health, telemetry);
            if (health.IsReachable && AutoPollTelemetry)
            {
                StartLiveTelemetryLoop();
            }
        });
    }

    public bool TryApplyEndpointConfig(out string errorMessage)
    {
        if (Port is <= 0 or > 65535)
        {
            errorMessage = "Bridge port must be between 1 and 65535.";
            return false;
        }

        try
        {
            _bridgeClient.Configure(new CombatBridgeClientOptions(
                BaseUrl: $"http://{BridgeProtocolConstants.LoopbackHost}:{Port}",
                BearerToken: string.IsNullOrWhiteSpace(BearerToken) ? null : BearerToken.Trim()));
            errorMessage = string.Empty;
            return true;
        }
        catch (ArgumentException ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public Task InvokeParameterizedActionAsync(
        string actionName,
        string progressStatus,
        JsonElement? parameters = null,
        CancellationToken cancellationToken = default) =>
        RunBridgeActionAsync(actionName, progressStatus, cancellationToken, parameters);

    private async Task RunBridgeActionAsync(
        string actionName,
        string progressStatus,
        CancellationToken cancellationToken,
        JsonElement? parameters = null)
    {
        if (IsBusy)
        {
            return;
        }

        await _uiDispatcher.InvokeAsync(() =>
        {
            IsBusy = true;
            PublishStatus(progressStatus);
        });
        try
        {
            var response = await _bridgeClient.InvokeActionAsync(actionName, parameters, cancellationToken);
            var telemetry = await _bridgeClient.GetTelemetryAsync(cancellationToken);

            await _uiDispatcher.InvokeAsync(() =>
            {
                if (telemetry.Snapshot is not null)
                {
                    ApplyTelemetrySnapshot(telemetry.Snapshot);
                }

                if (response.Ok)
                {
                    PublishStatus(response.Message ?? $"Executed '{actionName}'.");
                }
                else
                {
                    var err = response.Error ?? $"Bridge action '{actionName}' failed.";
                    PublishStatus(err);
                }
            });
        }
        catch (OperationCanceledException)
        {
            _uiDispatcher.InvokeOrPost(() => PublishStatus($"Action '{actionName}' cancelled."));
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() => PublishStatus($"Action '{actionName}' failed: {ex.Message}"));
        }
        finally
        {
            _uiDispatcher.InvokeOrPost(() => IsBusy = false);
        }
    }

    private void ApplyHealthAndTelemetry(
        BridgeHealthCheckResult health,
        BridgeTelemetryResult? telemetry,
        bool isSe2ProcessRunning = false)
    {
        StampLastChecked();

        if (!health.IsReachable)
        {
            if (health.StatusCode == 401)
            {
                IsSe2RunningWithoutBridge = false;
                IsConnected = false;
                IsGameReady = false;
                IsInWorld = false;
                IsWorldLoading = false;
                WorldReadinessStatus = string.Empty;
                ConnectionBadgeText = "Auth Required";
                ConnectionStateKind = "Warning";
                BridgeSummaryText = $"SE2 Bridge at 127.0.0.1:{Port} rejected Bearer token (HTTP 401).";
                return;
            }

            if (isSe2ProcessRunning)
            {
                MarkSe2RunningWithoutBridge(
                    $"Space Engineers 2 is already running without SE2CombatDirectorBridge loaded on 127.0.0.1:{Port}. " +
                    "Combat Director is registered in ProtoBridge — restart Space Engineers 2 once (from here or any companion app) so all plugins load together.");
                return;
            }

            MarkOffline($"Offline — {health.ErrorMessage ?? $"No bridge listening on 127.0.0.1:{Port}."}");
            return;
        }

        IsSe2RunningWithoutBridge = false;
        IsConnected = true;
        IsGameReady = health.GameReady;
        BridgeLogPath = health.LogPath;
        AppDataPath = health.AppDataPath;
        NativeGrenadesDetectedChanged?.Invoke(health.Capabilities?.NativeKeenGrenadesDetected ?? false);

        if (telemetry is { Succeeded: true, Snapshot: not null })
        {
            ApplyTelemetrySnapshot(telemetry.Snapshot);
        }
        else
        {
            IsInWorld = false;
            IsWorldLoading = false;
            IsDirectorActive = false;
            IsCreativeMode = false;
            IsBlockedByCreativeMode = false;
            WorldReadinessStatus = string.Empty;
        }

        var isStandbyInWorld = IsInWorld &&
                               !IsBlockedByCreativeMode &&
                               telemetry is { Succeeded: true, Snapshot.IsDirectorActive: false };

        ConnectionBadgeText = IsInWorld
            ? IsBlockedByCreativeMode
                ? "Connected · Creative (Paused)"
                : isStandbyInWorld
                    ? "Connected · Standby"
                    : "Connected · In World"
            : IsWorldLoading
                ? "Connected · Loading World…"
                : IsGameReady
                    ? "Connected · Menu"
                    : "Connected · Booting";
        ConnectionStateKind = IsInWorld && !IsBlockedByCreativeMode ? "Connected" : "Warning";
        BridgeSummaryText = IsInWorld
            ? IsBlockedByCreativeMode
                ? $"Creative world detected on 127.0.0.1:{Port} — Combat Director is paused in Vanilla Standby. Enable 'Allow Combat Director in Creative worlds' under Squads & Modes -> Safety Guardrails to activate here."
                : isStandbyInWorld
                    ? $"Connected to SE2CombatDirectorBridge {health.PluginVersion ?? string.Empty} on 127.0.0.1:{Port} in Vanilla Standby. Click 'Apply Live' or run an action to activate."
                    : $"Connected to SE2CombatDirectorBridge {health.PluginVersion ?? string.Empty} ({health.Phase ?? "Live"}) on 127.0.0.1:{Port}."
            : IsWorldLoading
                ? $"Connected to SE2CombatDirectorBridge on 127.0.0.1:{Port}. {(string.IsNullOrWhiteSpace(WorldReadinessStatus) ? "Waiting for world and player spawn to finish stabilizing..." : WorldReadinessStatus)}"
                : $"Connected to SE2CombatDirectorBridge on 127.0.0.1:{Port}. Load into a Survival world (or enable Creative worlds) and click Apply Live to activate.";
    }

    private void ApplyTelemetrySnapshot(CombatTelemetrySnapshot snapshot)
    {
        IsInWorld = snapshot.InWorld;
        IsWorldLoading = !snapshot.InWorld && snapshot.IsWorldLoading;
        IsDirectorActive = snapshot.IsDirectorActive ?? snapshot.InWorld;
        IsCreativeMode = snapshot.IsCreativeMode;
        IsBlockedByCreativeMode = snapshot.IsBlockedByCreativeMode;
        WorldReadinessStatus = snapshot.WorldReadinessStatus ?? string.Empty;
        HostilesAlive = snapshot.HostilesAlive;
        BoatmenAlive = snapshot.BoatmenAlive;
        JetpackHostilesAlive = snapshot.JetpackHostilesAlive;
        TrackedPluginNpcs = snapshot.EffectiveTrackedPluginNpcs;
        CurrentWaveNumber = snapshot.CurrentWaveNumber;
        ActiveSmokeEffects = snapshot.ActiveSmokeEffects;
        ActiveParatroopers = snapshot.ActiveParatroopers;
        ActiveSupplyDrops = snapshot.ActiveSupplyDrops;
        DetectedPlayerAntennas = snapshot.DetectedPlayerAntennas;
        MutatedFieldsSnapshotted = snapshot.MutatedFieldsSnapshotted;

        NextWaveCountdownText = snapshot.NextWaveCountdownSeconds is { } cd
            ? FormatCountdown(cd)
            : "--";

        if (snapshot.NearestGridBlockCount is { } blocks)
        {
            var label = string.IsNullOrWhiteSpace(snapshot.ResolvedBaseName) ? "Base" : snapshot.ResolvedBaseName;
            NearestGridSummaryText = $"{label} ({blocks:N0} blk · {snapshot.NearestGridMultiplier:0.##}×)";
        }
        else if (!string.IsNullOrWhiteSpace(snapshot.ResolvedBaseName))
        {
            NearestGridSummaryText = $"{snapshot.ResolvedBaseName} ({snapshot.NearestGridMultiplier:0.##}×)";
        }
        else
        {
            NearestGridSummaryText = snapshot.InWorld ? "Player Anchor (1×)" : "--";
        }

        if (snapshot.Services is { } svc)
        {
            NativeGrenadesDetectedChanged?.Invoke(svc.NativeGrenadesDetected);
        }

        if (snapshot.CurrentDefs is { } defs)
        {
            var vision = defs.VisionMaxDistance?.ToString("0.#", CultureInfo.CurrentCulture) ?? "?";
            var rifle = defs.RifleProjectileRange?.ToString("0.#", CultureInfo.CurrentCulture) ?? "?";
            var prefHit = defs.RenegadePreferredHitChance?.ToString("0.###", CultureInfo.CurrentCulture) ?? "?";
            LiveDefinitionsSummaryText = $"Live Defs — Vision: {vision} m | Rifle Range: {rifle} m | Renegade PreferredHitChance: {prefHit} | Snapshots: {MutatedFieldsSnapshotted}";
        }

        ActiveNpcs.Clear();
        foreach (var npc in snapshot.ActiveNpcs)
        {
            ActiveNpcs.Add(npc);
        }

        IsNighttime = snapshot.IsNighttime;
        IsNightVisionActive = snapshot.IsNightVisionActive;
        DayNightDisplayText = snapshot.IsNighttime ? "Night (Stealth)" : "Daylight";
        BaseThreatTierText = $"Tier {snapshot.BaseThreatTierMultiplier:0.##}× ({snapshot.BasePowerBlocksCount} pwr · {snapshot.BaseActiveTurretsCount} tur)";
        ActiveObjectiveSummary = string.IsNullOrWhiteSpace(snapshot.ActiveObjectiveSummary)
            ? (snapshot.ActiveObjectivesCount > 0 ? $"{snapshot.ActiveObjectivesCount} Active Objective(s)" : "None")
            : snapshot.ActiveObjectiveSummary;
        WingmanStatusText = string.IsNullOrWhiteSpace(snapshot.WingmanStatusText)
            ? (snapshot.ActiveWingmenCount > 0 ? $"{snapshot.ActiveWingmenCount} Active" : "Standby")
            : snapshot.WingmanStatusText;
        ActiveNemesisName = string.IsNullOrWhiteSpace(snapshot.ActiveNemesisName) ? "None" : snapshot.ActiveNemesisName;
        RequisitionPoints = snapshot.RequisitionPoints;
        EvacuationCountdownText = snapshot.EvacuationCountdownSeconds is { } evacSec
            ? FormatCountdown(evacSec)
            : "--";
        IsWarDemoActive = snapshot.IsWarDemoActive;
        WarDemoStatusText = snapshot.WarDemoStatusText ?? string.Empty;
        IsSurroundExplosionTestActive = snapshot.IsSurroundExplosionTestActive;
        SurroundExplosionTestRemainingSeconds = snapshot.SurroundExplosionTestRemainingSeconds;
        WarDemoBadgeText = !snapshot.IsWarDemoActive
            ? string.Empty
            : snapshot.WarDemoStage <= 0 && snapshot.WarDemoCountdownSeconds is > 0
                ? $"WAR DEMO T-{snapshot.WarDemoCountdownSeconds}s"
                : snapshot.WarDemoCountdownSeconds is > 0
                    ? $"WAR DEMO {snapshot.WarDemoStage}/{Math.Max(1, snapshot.WarDemoTotalStages)} · CD {snapshot.WarDemoCountdownSeconds}s"
                    : $"WAR DEMO {snapshot.WarDemoStage}/{Math.Max(1, snapshot.WarDemoTotalStages)}";
        InCombatMusicState = string.IsNullOrWhiteSpace(snapshot.InCombatMusicState) ? "Ambient" : snapshot.InCombatMusicState;

        _tacticalAudioService.UpdateFromTelemetry(
            InCombatMusicState,
            snapshot.LatestTacticalEventCue,
            snapshot.RecentTacticalCues,
            isWarDemoActive: snapshot.IsWarDemoActive);
        TelemetrySnapshotUpdated?.Invoke(snapshot);

        OnPropertyChanged(nameof(HasActiveNpcs));
    }

    private void MarkSe2RunningWithoutBridge(string reason)
    {
        MarkOffline(reason);
        IsSe2RunningWithoutBridge = true;
        ConnectionBadgeText = "Restart SE2 Needed";
        ConnectionStateKind = "Warning";
        BridgeSummaryText = reason;
    }

    private void MarkOffline(string reason)
    {
        IsSe2RunningWithoutBridge = false;
        IsConnected = false;
        IsGameReady = false;
        IsInWorld = false;
        IsWorldLoading = false;
        IsDirectorActive = false;
        IsCreativeMode = false;
        IsBlockedByCreativeMode = false;
        WorldReadinessStatus = string.Empty;
        ConnectionBadgeText = "Offline";
        ConnectionStateKind = "Offline";
        BridgeSummaryText = reason;
        HostilesAlive = 0;
        BoatmenAlive = 0;
        JetpackHostilesAlive = 0;
        TrackedPluginNpcs = 0;
        CurrentWaveNumber = 0;
        NextWaveCountdownText = "--";
        NearestGridSummaryText = "--";
        ActiveSmokeEffects = 0;
        ActiveParatroopers = 0;
        ActiveSupplyDrops = 0;
        DetectedPlayerAntennas = 0;
        MutatedFieldsSnapshotted = 0;
        IsNighttime = false;
        IsNightVisionActive = false;
        DayNightDisplayText = "Daylight";
        BaseThreatTierText = "Tier 1.0×";
        ActiveObjectiveSummary = "None";
        WingmanStatusText = "Standby";
        ActiveNemesisName = "None";
        RequisitionPoints = 0;
        EvacuationCountdownText = "--";
        IsWarDemoActive = false;
        WarDemoBadgeText = string.Empty;
        WarDemoStatusText = string.Empty;
        IsSurroundExplosionTestActive = false;
        SurroundExplosionTestRemainingSeconds = null;
        InCombatMusicState = "Ambient";
        _tacticalAudioService.UpdateFromTelemetry("Ambient", null);
        LiveDefinitionsSummaryText = "SE2 is offline. SE2 starts in Vanilla Standby — click Apply Live once in-world to activate.";
        ActiveNpcs.Clear();
        OnPropertyChanged(nameof(HasActiveNpcs));
    }

    private void StartPostLaunchPolling()
    {
        var cts = ReplacePollingCts();
        _ = RunPostLaunchPollLoopAsync(cts.Token);
    }

    private void StartLiveTelemetryLoop()
    {
        if (!AutoPollTelemetry || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var cts = ReplacePollingCts();
        _ = RunLiveTelemetryLoopAsync(cts.Token);
    }

    private async Task RunPostLaunchPollLoopAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(PostLaunchPollInterval, _timeProvider);
            for (var attempt = 0; attempt < PostLaunchMaxPollAttempts && !ct.IsCancellationRequested; attempt++)
            {
                if (!await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    break;
                }

                var health = await _bridgeClient.ProbeHealthAsync(ct).ConfigureAwait(false);
                if (health.IsReachable)
                {
                    var telemetry = await _bridgeClient.GetTelemetryAsync(ct).ConfigureAwait(false);
                    _uiDispatcher.InvokeOrPost(() =>
                    {
                        if (Volatile.Read(ref _disposed) != 0 || ct.IsCancellationRequested)
                        {
                            return;
                        }

                        ApplyHealthAndTelemetry(health, telemetry);
                        PublishStatus(BridgeSummaryText);
                        if (AutoPollTelemetry)
                        {
                            StartLiveTelemetryLoop();
                        }
                    });
                    return;
                }
            }

            _uiDispatcher.InvokeOrPost(() =>
            {
                if (Volatile.Read(ref _disposed) != 0 || ct.IsCancellationRequested)
                {
                    return;
                }

                if (!IsConnected)
                {
                    ConnectionBadgeText = "Offline";
                    ConnectionStateKind = "Offline";
                    PublishStatus($"Timed out waiting for SE2CombatDirectorBridge on 127.0.0.1:{Port}. Click Probe Health once SE2 finishes booting.");
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task RunLiveTelemetryLoopAsync(CancellationToken ct)
    {
        try
        {
            var consecutiveFailures = 0;
            using var timer = new PeriodicTimer(LiveTelemetryPollInterval, _timeProvider);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (!AutoPollTelemetry)
                {
                    return;
                }

                if (IsBusy)
                {
                    continue;
                }

                var health = await _bridgeClient.ProbeHealthAsync(ct).ConfigureAwait(false);
                if (!health.IsReachable)
                {
                    consecutiveFailures++;
                    if (consecutiveFailures >= 2)
                    {
                        var se2StillRunning = health.StatusCode != 401 && _launcherService.IsSe2ProcessRunning();
                        _uiDispatcher.InvokeOrPost(() =>
                        {
                            if (Volatile.Read(ref _disposed) != 0 || ct.IsCancellationRequested)
                            {
                                return;
                            }

                            if (IsConnected)
                            {
                                MarkOffline($"SE2 bridge disconnected (127.0.0.1:{Port}) — awaiting reconnect...");
                                PublishStatus(BridgeSummaryText);
                            }
                            else if (IsSe2RunningWithoutBridge && !se2StillRunning)
                            {
                                MarkOffline($"Offline — Space Engineers 2 closed. Click Launch Proto SE2 to start with all registered plugins.");
                                PublishStatus(BridgeSummaryText);
                            }
                        });
                    }

                    // Keep polling while AutoPollTelemetry is enabled so Steam automatic relaunches reconnect seamlessly.
                    continue;
                }

                consecutiveFailures = 0;
                var telemetry = await _bridgeClient.GetTelemetryAsync(ct).ConfigureAwait(false);
                _uiDispatcher.InvokeOrPost(() =>
                {
                    if (Volatile.Read(ref _disposed) != 0 || ct.IsCancellationRequested)
                    {
                        return;
                    }

                    ApplyHealthAndTelemetry(health, telemetry);
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private CancellationTokenSource ReplacePollingCts()
    {
        var next = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _pollingCts, next);
        try { previous?.Cancel(); } catch { }
        try { previous?.Dispose(); } catch { }
        return next;
    }

    private void CancelPolling()
    {
        var previous = Interlocked.Exchange(ref _pollingCts, null);
        try { previous?.Cancel(); } catch { }
        try { previous?.Dispose(); } catch { }
    }

    private void StampLastChecked()
    {
        LastCheckedText = $"Checked {_timeProvider.GetLocalNow():HH:mm:ss}";
    }

    private string BuildDirectorActionToolTip(string readyDescription)
    {
        if (!IsConnected)
        {
            return "Unavailable while Offline — click 'Launch SE2' or 'Probe Health' first.";
        }

        if (!IsInWorld)
        {
            return IsWorldLoading
                ? "Unavailable while SE2 is still loading and stabilizing the world — wait until 'Connected · In World' turns green."
                : "Unavailable on the SE2 main menu — load into a world first.";
        }

        return readyDescription;
    }

    private static string FormatCountdown(double seconds)
    {
        if (seconds < 0)
        {
            return "--";
        }

        var ts = TimeSpan.FromSeconds(Math.Ceiling(seconds));
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}h {ts.Minutes:D2}m {ts.Seconds:D2}s"
            : $"{ts.Minutes}m {ts.Seconds:D2}s";
    }

    private void PublishStatus(string message) => StatusPublished?.Invoke(message);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CancelPolling();
    }
}
