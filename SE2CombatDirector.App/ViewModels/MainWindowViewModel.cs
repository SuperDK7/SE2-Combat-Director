using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Contracts.Serialization;
using SE2CombatDirector.Contracts.Threat;
using SE2CombatDirector.Contracts.Validation;
using SE2CombatDirector.Core.Bridge;
using SE2CombatDirector.Core.Storage;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// Root ViewModel for the SE2 Combat Director desktop control panel.
/// Coordinates preset management, all 6 configuration tab ViewModels, live Threat Score / Codename
/// assessment, <see cref="IProfileStore"/> atomic persistence, and <see cref="BridgeConnectionViewModel"/>.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly ICombatBridgeClient _bridgeClient;
    private readonly IProfileStore _profileStore;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IErrorDialogService _errorDialogService;
    private readonly IAppUserSettingsStore? _userSettingsStore;
    private readonly IFileDialogService _fileDialogService;
    private readonly IShellService _shellService;
    private readonly TimeProvider _timeProvider;

    private CombatDirectorProfile _lastPersistedOrAppliedProfile = BuiltInCombatPresets.VanillaStandard;
    private bool _suppressUiSettingsPersistence;

    private CancellationTokenSource? _applyCountdownCts;
    private Task? _activeApplyTask;
    private bool _forceApplyImmediately;
    private bool _isLoadingProfile;
    private bool _isSyncingSelection;
    private bool _initialized;
    private bool _wasBridgeConnected;
    private bool _pendingAutoSyncOnConnect;
    private int _disposed;
    private string _activePresetId = BuiltInCombatPresets.VanillaStandardId;
    private string _activeProfileName = BuiltInCombatPresets.VanillaStandard.ProfileName;
    private string? _activeProfileDescription = BuiltInCombatPresets.VanillaStandard.Description;

    [ObservableProperty]
    private string _title = "SE2 Combat Director";

    [ObservableProperty]
    private string _statusMessage;

    [ObservableProperty]
    private PresetItemViewModel? _selectedPreset;

    [ObservableProperty]
    private string _customPresetNameInput = string.Empty;

    [ObservableProperty]
    private bool _hasUnsavedEdits;

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    private ISectionPageViewModel _selectedSection;

    [ObservableProperty]
    private bool _isSavePresetFlyoutOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApplyTimerBadgeText))]
    private bool _isApplyCountdownEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApplyTimerBadgeText))]
    private int _applyCountdownSeconds = 30;

    [ObservableProperty]
    private bool _isApplyTimerFlyoutOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApplyLiveButtonText))]
    [NotifyCanExecuteChangedFor(nameof(ApplyLiveCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyImmediatelyCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelApplyCountdownCommand))]
    private bool _isApplyCountdownRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApplyLiveButtonText))]
    private int _remainingApplySeconds;

    [ObservableProperty]
    private bool _isLiveDrawerOpen;

    [ObservableProperty]
    private bool _isQuickGuideOpen;

    [ObservableProperty]
    private string _currentDpiScaleText = "100% DPI";

    // Live Threat Rating & Codename Badge properties
    [ObservableProperty]
    private int _threatScore;

    [ObservableProperty]
    private string _threatCodename = "Sector Cadets";

    [ObservableProperty]
    private string _threatTierRangeLabel = "0-15";

    [ObservableProperty]
    private string _threatSeverityKind = "Low";

    [ObservableProperty]
    private string? _chaosArchetypeLabel;

    [ObservableProperty]
    private bool _hasChaosArchetype;

    [ObservableProperty]
    private string _threatBreakdownText = string.Empty;

    [ObservableProperty]
    private string _activeProfileSummaryText = "Vanilla Standard";

    public MainWindowViewModel(
        ICombatBridgeClient bridgeClient,
        IProfileStore profileStore,
        IUiDispatcher uiDispatcher,
        IErrorDialogService errorDialogService,
        BridgeConnectionViewModel bridge,
        EnemiesTabViewModel enemies,
        SquadsAndModesTabViewModel squadsAndModes,
        PlayerAndLoadoutTabViewModel playerAndLoadout,
        LootTabViewModel loot,
        SmokeWeatherGrenadesTabViewModel smokeWeatherGrenades,
        BossTabViewModel boss,
        OperationsTabViewModel operations,
        CampaignAndAlliesTabViewModel campaignAndAllies,
        TimeProvider? timeProvider = null,
        IAppUserSettingsStore? userSettingsStore = null,
        IFileDialogService? fileDialogService = null,
        IShellService? shellService = null)
    {
        _bridgeClient = bridgeClient ?? throw new ArgumentNullException(nameof(bridgeClient));
        _profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        _errorDialogService = errorDialogService ?? throw new ArgumentNullException(nameof(errorDialogService));
        _userSettingsStore = userSettingsStore;
        _fileDialogService = fileDialogService ?? NullFileDialogService.Instance;
        _shellService = shellService ?? NullShellService.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _statusMessage = $"Bridge target: {bridgeClient.CurrentOptions.BaseUrl}";

        Bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _wasBridgeConnected = Bridge.IsConnected;
        Bridge.StatusPublished += OnBridgeStatusPublished;
        Bridge.NativeGrenadesDetectedChanged += OnNativeGrenadesDetectedChanged;
        Bridge.ClearPluginNpcsRequested += OnClearPluginNpcsRequested;
        Bridge.UserSettingsChanged += PersistUiSettings;
        Bridge.PropertyChanged += OnBridgePropertyChanged;

        Enemies = enemies ?? throw new ArgumentNullException(nameof(enemies));
        SquadsAndModes = squadsAndModes ?? throw new ArgumentNullException(nameof(squadsAndModes));
        PlayerAndLoadout = playerAndLoadout ?? throw new ArgumentNullException(nameof(playerAndLoadout));
        Loot = loot ?? throw new ArgumentNullException(nameof(loot));
        SmokeWeatherGrenades = smokeWeatherGrenades ?? throw new ArgumentNullException(nameof(smokeWeatherGrenades));
        Boss = boss ?? throw new ArgumentNullException(nameof(boss));
        Operations = operations ?? throw new ArgumentNullException(nameof(operations));
        CampaignAndAllies = campaignAndAllies ?? throw new ArgumentNullException(nameof(campaignAndAllies));

        LoadPersistedUiSettings();

        Sections =
        [
            Enemies,
            SquadsAndModes,
            PlayerAndLoadout,
            Loot,
            SmokeWeatherGrenades,
            Boss,
            Operations,
            CampaignAndAllies
        ];
        _selectedSection = Enemies;

        Enemies.Changed += OnAnySectionChanged;
        SquadsAndModes.Changed += OnAnySectionChanged;
        PlayerAndLoadout.Changed += OnAnySectionChanged;
        Loot.Changed += OnAnySectionChanged;
        SmokeWeatherGrenades.Changed += OnAnySectionChanged;
        Boss.Changed += OnAnySectionChanged;
        Operations.Changed += OnAnySectionChanged;
        CampaignAndAllies.Changed += OnAnySectionChanged;
        CampaignAndAllies.WingmanDeploymentToggled += OnWingmanDeploymentToggled;
        CampaignAndAllies.WingmanOrderChanged += OnWingmanOrderChanged;

        PopulatePresets(customPresets: []);
        LoadProfileIntoViewModels(BuiltInCombatPresets.VanillaStandard, syncPresetSelection: true, markUnsaved: false);
    }

    public BridgeConnectionViewModel Bridge { get; }

    public IReadOnlyList<ISectionPageViewModel> Sections { get; }

    public EnemiesTabViewModel Enemies { get; }

    public SquadsAndModesTabViewModel SquadsAndModes { get; }

    public PlayerAndLoadoutTabViewModel PlayerAndLoadout { get; }

    public LootTabViewModel Loot { get; }

    public SmokeWeatherGrenadesTabViewModel SmokeWeatherGrenades { get; }

    public BossTabViewModel Boss { get; }

    public OperationsTabViewModel Operations { get; }

    public CampaignAndAlliesTabViewModel CampaignAndAllies { get; }

    public ObservableCollection<PresetItemViewModel> Presets { get; } = [];

    public bool CanDeleteSelectedPreset => SelectedPreset is { IsBuiltIn: false } && Bridge.IsNotBusy;

    public bool CanRunProfileMutation => Bridge.IsNotBusy;

    public bool CanApplyImmediately => IsApplyCountdownRunning || CanRunProfileMutation;

    public bool CanCancelApplyCountdown => IsApplyCountdownRunning;

    public string ApplyLiveButtonText =>
        IsApplyCountdownRunning ? $"Applying in {RemainingApplySeconds}s" : "Apply Live";

    public string ApplyTimerBadgeText =>
        IsApplyCountdownEnabled && ApplyCountdownSeconds > 0 ? $"{ApplyCountdownSeconds}s" : "0s";

    partial void OnApplyCountdownSecondsChanged(int value)
    {
        var clamped = Math.Clamp(value, 0, 120);
        if (clamped != value)
        {
            ApplyCountdownSeconds = clamped;
            return;
        }

        PersistUiSettings();
    }

    public bool ConfirmCloseIfUnsaved()
    {
        if (!HasUnsavedEdits)
        {
            return true;
        }

        return _errorDialogService.Confirm(
            "Unsaved Changes",
            "You have unsaved Combat Director edits that have not been applied.\n\nClose without applying?");
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        if (_isSyncingSelection || Sections.Count == 0)
        {
            return;
        }

        var clamped = Math.Clamp(value, 0, Sections.Count - 1);
        _isSyncingSelection = true;
        try
        {
            if (clamped != value)
            {
                SelectedTabIndex = clamped;
            }

            SelectedSection = Sections[clamped];
        }
        finally
        {
            _isSyncingSelection = false;
        }
    }

    partial void OnSelectedSectionChanged(ISectionPageViewModel value)
    {
        if (_isSyncingSelection || value is null)
        {
            return;
        }

        for (var i = 0; i < Sections.Count; i++)
        {
            if (ReferenceEquals(Sections[i], value))
            {
                _isSyncingSelection = true;
                try
                {
                    SelectedTabIndex = i;
                }
                finally
                {
                    _isSyncingSelection = false;
                }

                break;
            }
        }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _initialized = true;

        try
        {
            var customPresets = await _profileStore.ListCustomPresetsAsync(cancellationToken);
            var loadOutcome = await _profileStore.TryLoadActiveProfileAsync(cancellationToken);

            await _uiDispatcher.InvokeAsync(() =>
            {
                PopulatePresets(customPresets);
                _lastPersistedOrAppliedProfile = CombatProfileSanitizer.Sanitize(loadOutcome.Profile);
                LoadProfileIntoViewModels(loadOutcome.Profile, syncPresetSelection: true, markUnsaved: false);

                if (loadOutcome.UsedFallback && !string.IsNullOrWhiteSpace(loadOutcome.WarningMessage))
                {
                    StatusMessage = loadOutcome.WarningMessage;
                }
                else if (loadOutcome.FileExisted)
                {
                    StatusMessage = $"Loaded saved profile '{loadOutcome.Profile.ProfileName}' (Threat {ThreatScore}/100 - {ThreatCodename}).";
                }
                else
                {
                    StatusMessage = $"Ready (Vanilla Standard). Bridge target: {_bridgeClient.CurrentOptions.BaseUrl}";
                }
            });

            await Bridge.ProbeHealthSilentAsync(cancellationToken);
            if (Bridge.IsSe2RunningWithoutBridge)
            {
                await _uiDispatcher.InvokeAsync(() => StatusMessage = Bridge.BridgeSummaryText);
            }

            Task? refreshRosterTask = null;
            await _uiDispatcher.InvokeAsync(() =>
            {
                refreshRosterTask = CampaignAndAllies.RefreshRosterCommand.ExecuteAsync(null);
            });
            if (refreshRosterTask is not null)
            {
                await refreshRosterTask;
            }
        }
        catch (OperationCanceledException)
        {
            _uiDispatcher.InvokeOrPost(() => StatusMessage = "Startup initialization cancelled.");
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() => StatusMessage = $"Could not load saved profiles: {ex.Message}");
        }
    }

    partial void OnSelectedPresetChanged(PresetItemViewModel? value)
    {
        DeleteSelectedCustomPresetCommand.NotifyCanExecuteChanged();
        if (_isLoadingProfile || value is null)
        {
            return;
        }

        LoadProfileIntoViewModels(value.Profile, syncPresetSelection: false, markUnsaved: true);
        StatusMessage = $"Loaded preset '{value.DisplayName}' in editor. Click 'Apply Live' to save & sync to SE2.";
    }

    public CombatDirectorProfile BuildCurrentProfile()
    {
        var raw = new CombatDirectorProfile
        {
            SchemaVersion = CombatDirectorProfile.CurrentSchemaVersion,
            PresetId = _activePresetId,
            ProfileName = _activeProfileName,
            Description = _activeProfileDescription,
            Npc = Enemies.BuildSettings(),
            Player = PlayerAndLoadout.BuildPlayerSettings(),
            SniperRifle = PlayerAndLoadout.BuildSniperSettings(),
            Loot = Loot.BuildSettings(),
            SmokeAndWeather = SmokeWeatherGrenades.BuildSmokeAndWeatherSettings(),
            Grenades = SmokeWeatherGrenades.BuildGrenadeSettings(),
            Modes = SquadsAndModes.BuildModesSettings() with
            {
                Boss = Boss.BuildSettings(),
                SupplyDrops = Loot.BuildSupplyDropSettings()
            },
            Safety = SquadsAndModes.BuildSafetySettings(),
            Operations = Operations.BuildSettings() with
            {
                BaseEscalation = CampaignAndAllies.BuildBaseEscalationSettings(),
                NightStealth = CampaignAndAllies.BuildNightStealthSettings()
            },
            Campaign = CampaignAndAllies.BuildCampaignSettings(),
            Audio = CampaignAndAllies.BuildAudioSettings()
        };

        return CombatProfileSanitizer.Sanitize(raw);
    }

    [RelayCommand(CanExecute = nameof(CanRunProfileMutation))]
    private Task ApplyLiveAsync(CancellationToken cancellationToken)
    {
        var task = ExecuteApplyLiveInternalAsync(skipCountdown: false, cancellationToken);
        _activeApplyTask = task;
        return task;
    }

    [RelayCommand(CanExecute = nameof(CanApplyImmediately))]
    private async Task ApplyImmediatelyAsync(CancellationToken cancellationToken)
    {
        if (IsApplyCountdownRunning)
        {
            _forceApplyImmediately = true;
            var cts = Interlocked.Exchange(ref _applyCountdownCts, null);
            try { cts?.Cancel(); } catch { }
            try { cts?.Dispose(); } catch { }

            var pending = _activeApplyTask;
            if (pending is not null)
            {
                await pending;
            }

            return;
        }

        await ExecuteApplyLiveInternalAsync(skipCountdown: true, cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanCancelApplyCountdown))]
    private void CancelApplyCountdown() => CancelPendingApplyCountdown(updateStatus: true);

    private void CancelPendingApplyCountdown(bool updateStatus)
    {
        _forceApplyImmediately = false;
        var cts = Interlocked.Exchange(ref _applyCountdownCts, null);
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }

        if (IsApplyCountdownRunning || updateStatus)
        {
            _uiDispatcher.InvokeOrPost(() =>
            {
                IsApplyCountdownRunning = false;
                RemainingApplySeconds = 0;
                if (updateStatus)
                {
                    StatusMessage = "Apply Live countdown cancelled.";
                }
            });
        }
    }

    private async Task ExecuteApplyLiveInternalAsync(bool skipCountdown, CancellationToken cancellationToken)
    {
        if (Bridge.IsBusy || IsApplyCountdownRunning)
        {
            return;
        }

        CombatDirectorProfile sanitized = null!;
        var endpointValid = false;
        var configError = string.Empty;

        await _uiDispatcher.InvokeAsync(() =>
        {
            var report = CombatProfileSanitizer.SanitizeWithReport(BuildCurrentProfile());
            sanitized = report.Profile;
            LoadProfileIntoViewModels(sanitized, syncPresetSelection: false, markUnsaved: HasUnsavedEdits);

            endpointValid = Bridge.TryApplyEndpointConfig(out configError);
            Bridge.IsBusy = true;
        });

        var reportWarnings = CombatProfileSanitizer.SanitizeWithReport(sanitized).Warnings;

        if (!endpointValid)
        {
            try
            {
                await _profileStore.SaveActiveProfileAsync(sanitized, cancellationToken);
                await _uiDispatcher.InvokeAsync(() =>
                    StatusMessage = $"Saved active-profile.json locally, but bridge config is invalid: {configError}");
            }
            catch (Exception ex)
            {
                await _uiDispatcher.InvokeAsync(() =>
                {
                    StatusMessage = $"Apply Live failed: {ex.Message}";
                    _errorDialogService.ShowError("Apply Live Error", ex.Message);
                });
            }
            finally
            {
                _uiDispatcher.InvokeOrPost(() => Bridge.IsBusy = false);
            }

            return;
        }

        BridgeHealthCheckResult health;
        var isInWorld = false;
        try
        {
            health = await _bridgeClient.ProbeHealthAsync(cancellationToken);
            if (!health.IsReachable)
            {
                var savedOffline = await _profileStore.SaveActiveProfileAsync(sanitized, cancellationToken);
                _lastPersistedOrAppliedProfile = savedOffline;
                await _uiDispatcher.InvokeAsync(() =>
                {
                    HasUnsavedEdits = false;
                    var warn = reportWarnings.Count > 0 ? $" ({reportWarnings[0]})" : string.Empty;
                    StatusMessage = $"Saved '{savedOffline.ProfileName}' to active-profile.json (SE2 offline — plugin loads it automatically on launch).{warn}";
                });
                return;
            }

            var preApplyTelemetry = await _bridgeClient.GetTelemetryAsync(cancellationToken);
            isInWorld = preApplyTelemetry.Snapshot?.InWorld == true;
        }
        catch (OperationCanceledException)
        {
            _uiDispatcher.InvokeOrPost(() => StatusMessage = "Apply Live cancelled.");
            return;
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() =>
            {
                StatusMessage = $"Apply Live failed: {ex.Message}";
                _errorDialogService.ShowError("Apply Live Error", ex.Message);
            });
            return;
        }
        finally
        {
            _uiDispatcher.InvokeOrPost(() => Bridge.IsBusy = false);
        }

        var delaySeconds = isInWorld && !skipCountdown && IsApplyCountdownEnabled
            ? Math.Clamp(ApplyCountdownSeconds, 0, 120)
            : 0;

        if (delaySeconds > 0)
        {
            _forceApplyImmediately = false;
            var countdownCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var previousCts = Interlocked.Exchange(ref _applyCountdownCts, countdownCts);
            try { previousCts?.Cancel(); } catch { }
            try { previousCts?.Dispose(); } catch { }

            await _uiDispatcher.InvokeAsync(() =>
            {
                RemainingApplySeconds = delaySeconds;
                IsApplyCountdownRunning = true;
                StatusMessage = $"Applying '{sanitized.ProfileName}' in {delaySeconds}s — Alt+Tab into SE2 or click Now / Cancel.";
            });

            var proceedWithFlush = false;
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), _timeProvider);
                var remaining = delaySeconds;
                while (remaining > 0)
                {
                    if (!await timer.WaitForNextTickAsync(countdownCts.Token))
                    {
                        break;
                    }

                    remaining--;
                    var displayRemaining = remaining;
                    await _uiDispatcher.InvokeAsync(() =>
                    {
                        RemainingApplySeconds = displayRemaining;
                        if (displayRemaining > 0)
                        {
                            StatusMessage = $"Applying '{sanitized.ProfileName}' in {displayRemaining}s — Alt+Tab into SE2 or click Now / Cancel.";
                        }
                    });
                }

                proceedWithFlush = true;
            }
            catch (OperationCanceledException)
            {
                proceedWithFlush = _forceApplyImmediately && !cancellationToken.IsCancellationRequested;
            }
            finally
            {
                var currentCts = Interlocked.CompareExchange(ref _applyCountdownCts, null, countdownCts);
                if (ReferenceEquals(currentCts, countdownCts))
                {
                    try { countdownCts.Dispose(); } catch { }
                }

                _forceApplyImmediately = false;
                _uiDispatcher.InvokeOrPost(() =>
                {
                    IsApplyCountdownRunning = false;
                    RemainingApplySeconds = 0;
                });
            }

            if (!proceedWithFlush)
            {
                return;
            }
        }

        try
        {
            CombatDirectorProfile finalProfile = null!;
            await _uiDispatcher.InvokeAsync(() =>
            {
                var finalReport = CombatProfileSanitizer.SanitizeWithReport(BuildCurrentProfile());
                finalProfile = finalReport.Profile;
                LoadProfileIntoViewModels(finalProfile, syncPresetSelection: false, markUnsaved: false);
                Bridge.IsBusy = true;
            });

            var saved = await _profileStore.SaveActiveProfileAsync(finalProfile, cancellationToken);
            _lastPersistedOrAppliedProfile = saved;
            var applyResult = await _bridgeClient.ApplyProfileAsync(saved, persistToDisk: true, cancellationToken);
            await Bridge.RefreshTelemetryAfterBridgeMutationAsync(cancellationToken);

            await _uiDispatcher.InvokeAsync(() =>
            {
                HasUnsavedEdits = false;
                if (applyResult.Ok)
                {
                    var warnSuffix = applyResult.Warnings.Count > 0
                        ? $" Warnings: {string.Join("; ", applyResult.Warnings)}"
                        : string.Empty;
                    if (!Bridge.IsInWorld)
                    {
                        if (Bridge.IsWorldLoading)
                        {
                            var phaseNote = string.IsNullOrWhiteSpace(Bridge.WorldReadinessStatus)
                                ? "World is still loading and stabilizing."
                                : Bridge.WorldReadinessStatus;
                            StatusMessage = $"Queued '{saved.ProfileName}' — {phaseNote} Settings will apply automatically once the world is ready.{warnSuffix}";
                            _errorDialogService.ShowWarning(
                                "Combat Director — World Still Loading",
                                $"Space Engineers 2 is still loading and stabilizing the world ({phaseNote}).\n\n" +
                                $"Your '{saved.ProfileName}' settings are queued and will activate automatically as soon as 'Connected · In World' turns green.");
                        }
                        else
                        {
                            StatusMessage = $"Saved & synced '{saved.ProfileName}'. Space Engineers 2 is running, but you must enter a game to use Combat Director.{warnSuffix}";
                            _errorDialogService.ShowWarning(
                                "Combat Director — Enter a Game First",
                                $"Space Engineers 2 is running, but you must enter a game to use Combat Director.\n\n" +
                                $"Your '{saved.ProfileName}' settings have been saved and synced — load or start any survival or creative world to begin!");
                        }
                    }
                    else
                    {
                        StatusMessage = $"{applyResult.Message ?? $"Applied '{saved.ProfileName}' live."}{warnSuffix}";
                    }
                }
                else
                {
                    StatusMessage = $"Saved locally, but SE2 bridge returned an error: {applyResult.Error}";
                    _errorDialogService.ShowWarning("Bridge Apply Warning", applyResult.Error ?? "Unknown bridge error.");
                }
            });
        }
        catch (OperationCanceledException)
        {
            _uiDispatcher.InvokeOrPost(() => StatusMessage = "Apply Live cancelled.");
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() =>
            {
                StatusMessage = $"Apply Live failed: {ex.Message}";
                _errorDialogService.ShowError("Apply Live Error", ex.Message);
            });
        }
        finally
        {
            _uiDispatcher.InvokeOrPost(() => Bridge.IsBusy = false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunProfileMutation))]
    private async Task ChaosRollAsync(CancellationToken cancellationToken)
    {
        CancelPendingApplyCountdown(updateStatus: false);
        if (Bridge.IsBusy)
        {
            return;
        }

        var rolled = BuiltInCombatPresets.RollChaosEncounter();
        await _uiDispatcher.InvokeAsync(() =>
        {
            LoadProfileIntoViewModels(rolled, syncPresetSelection: true, markUnsaved: false);
            Bridge.IsBusy = true;
        });

        try
        {
            var saved = await _profileStore.SaveActiveProfileAsync(rolled, cancellationToken);
            _lastPersistedOrAppliedProfile = saved;
            var health = await _bridgeClient.ProbeHealthAsync(cancellationToken);
            if (health.IsReachable)
            {
                var applyResult = await _bridgeClient.ApplyProfileAsync(saved, persistToDisk: true, cancellationToken);
                await Bridge.RefreshTelemetryAfterBridgeMutationAsync(cancellationToken);
                await _uiDispatcher.InvokeAsync(() =>
                {
                    StatusMessage = applyResult.Ok
                        ? $"Chaos Roll active: {saved.ProfileName} (Threat {ThreatScore}/100 - {ThreatCodename})."
                        : $"Rolled '{saved.ProfileName}' locally, bridge error: {applyResult.Error}";
                });
            }
            else
            {
                await _uiDispatcher.InvokeAsync(() =>
                    StatusMessage = $"Chaos Roll saved: '{saved.ProfileName}' (Threat {ThreatScore}/100 - {ThreatCodename}).");
            }
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() => StatusMessage = $"Chaos Roll failed: {ex.Message}");
        }
        finally
        {
            _uiDispatcher.InvokeOrPost(() => Bridge.IsBusy = false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunProfileMutation))]
    private async Task StartWarDemoAsync(CancellationToken cancellationToken)
    {
        CancelPendingApplyCountdown(updateStatus: false);
        if (Bridge.IsBusy)
        {
            return;
        }

        if (!Bridge.IsConnected || !Bridge.IsInWorld)
        {
            await Bridge.ProbeHealthSilentAsync(cancellationToken);
        }

        if (!Bridge.IsConnected)
        {
            if (Bridge.IsSe2RunningWithoutBridge)
            {
                _errorDialogService.ShowWarning("WAR DEMO — Restart Space Engineers 2 Required", Bridge.BridgeSummaryText);
                StatusMessage = Bridge.BridgeSummaryText;
                return;
            }

            const string offlineGuidance =
                "Load into a Space Engineers 2 world first!\n\n" +
                "1. Click 'Launch Proto SE2' on the left.\n" +
                "2. Click Allow/OK if Steam prompts for -plugins:.\n" +
                "3. Load any survival or creative world.\n" +
                "4. Once 'Connected · In World' turns green, click 'WAR DEMO'!";
            _errorDialogService.ShowWarning("WAR DEMO — Load Into a World First", offlineGuidance);
            StatusMessage = "WAR DEMO requires an active Space Engineers 2 world. Click 'Launch Proto SE2' and load a world first.";
            return;
        }

        if (!Bridge.IsInWorld)
        {
            if (Bridge.IsWorldLoading)
            {
                var phaseNote = string.IsNullOrWhiteSpace(Bridge.WorldReadinessStatus)
                    ? "Streaming terrain & spawning player character"
                    : Bridge.WorldReadinessStatus;
                var loadingGuidance =
                    $"Space Engineers 2 has left the menu, but the world is still loading and stabilizing ({phaseNote}).\n\n" +
                    "Wait a few seconds until you can move your character and 'Connected · In World' turns green, then click 'WAR DEMO'!";
                _errorDialogService.ShowWarning("WAR DEMO — World Still Loading", loadingGuidance);
                StatusMessage = $"WAR DEMO waiting for world load to finish ({phaseNote}) — wait until 'Connected · In World' turns green.";
                return;
            }

            const string menuGuidance =
                "Space Engineers 2 is running, but you must enter a game to use Combat Director.\n\n" +
                "Load or start any survival or creative world — once 'Connected · In World' turns green, click 'WAR DEMO'!";
            _errorDialogService.ShowWarning("WAR DEMO — Enter a Game First", menuGuidance);
            StatusMessage = "Space Engineers 2 is running, but you must enter a game to start WAR DEMO.";
            return;
        }

        const string briefing =
            "PREPARE FOR SHOCK & AWE!\n\n" +
            "WAR DEMO runs a guided 5-wave live showcase (1-minute waves, 12 NPCs max, 30-second clear & resupply cooldown between waves):\n" +
            "• Wave 1: 7 Pincer Riflemen & 3 Ghost Snipers (clear skies)\n" +
            "• Wave 2: 10 Airborne Paratroopers & Jetpack Troopers (clear skies)\n" +
            "• Wave 3: Contested Supply Air-Drop & 10 Raiders (downward rockets, random storm/fog)\n" +
            "• Wave 4: 5 Ground & 5 Jetpack Armored Boatmen (downward rockets, random storm/fog)\n" +
            "• Wave 5: Heavy Boatman Commander Finale & 6 Escorts (downward rockets, random storm/fog)\n\n" +
            "STARTER LOADOUT, SURVIVABILITY & ANNOUNCER ENABLED:\n" +
            "• A Rifle, 10x Rifle Ammo & 5x Medkits are placed directly in your inventory\n" +
            "• Health boosted to 650 HP with 78% armor, fast regen, Auto Night Vision & terrain craters OFF\n" +
            "• Random waves activate 360° surround explosions (announced by Male Wave Announcer) with zero craters\n" +
            "• Male Wave Announcer broadcasts every wave transition & cooldown + Valkyrie-1 deploys with emergency Medkits\n\n" +
            "Click YES, ALT+TAB straight back into Space Engineers 2, and EQUIP YOUR RIFLE during the 15-second countdown!";

        if (!_errorDialogService.Confirm("WAR DEMO — Operation: Shock & Awe", briefing))
        {
            StatusMessage = "WAR DEMO cancelled.";
            return;
        }

        var userSurroundInterval = SmokeWeatherGrenades.SurroundExplosionTestIntervalSeconds.ToStatSetting();
        var demoProfile = BuiltInCombatPresets.CreateWarDemoProfile();
        demoProfile = demoProfile with
        {
            Grenades = demoProfile.Grenades with
            {
                SurroundExplosionTestIntervalSeconds = userSurroundInterval
            }
        };
        await _uiDispatcher.InvokeAsync(() =>
        {
            LoadProfileIntoViewModels(demoProfile, syncPresetSelection: false, markUnsaved: false);
            IsLiveDrawerOpen = true;
            Bridge.IsBusy = true;
        });

        try
        {
            var payload = new StartWarDemoActionRequest(demoProfile, CountdownSeconds: 15);
            var response = await _bridgeClient.InvokeActionAsync(
                BridgeProtocolConstants.Actions.StartWarDemo,
                payload,
                cancellationToken);
            await Bridge.RefreshTelemetryAfterBridgeMutationAsync(cancellationToken);

            await _uiDispatcher.InvokeAsync(() =>
            {
                if (response.Ok)
                {
                    StatusMessage = response.Message ?? "WAR DEMO armed! Valkyrie-1 deployed — Alt+Tab into Space Engineers 2 (15s countdown)!";
                }
                else
                {
                    StatusMessage = $"WAR DEMO failed: {response.Error ?? response.Message}";
                    _errorDialogService.ShowWarning("WAR DEMO Warning", response.Error ?? response.Message ?? "Failed to start WAR DEMO.");
                }
            });
        }
        catch (OperationCanceledException)
        {
            _uiDispatcher.InvokeOrPost(() => StatusMessage = "WAR DEMO cancelled.");
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() =>
            {
                StatusMessage = $"WAR DEMO error: {ex.Message}";
                _errorDialogService.ShowError("WAR DEMO Error", ex.Message);
            });
        }
        finally
        {
            _uiDispatcher.InvokeOrPost(() => Bridge.IsBusy = false);
        }
    }

    [RelayCommand]
    private async Task StopWarDemoAsync(CancellationToken cancellationToken)
    {
        if (!Bridge.IsConnected || Bridge.IsBusy)
        {
            return;
        }

        await _uiDispatcher.InvokeAsync(() => Bridge.IsBusy = true);
        try
        {
            var response = await _bridgeClient.InvokeActionAsync(
                BridgeProtocolConstants.Actions.StopWarDemo,
                parameters: null,
                cancellationToken);
            await Bridge.RefreshTelemetryAfterBridgeMutationAsync(cancellationToken);
            await _uiDispatcher.InvokeAsync(() =>
                StatusMessage = response.Ok
                    ? (response.Message ?? "Stopped WAR DEMO sequence.")
                    : $"Stop WAR DEMO failed: {response.Error}");
        }
        finally
        {
            _uiDispatcher.InvokeOrPost(() => Bridge.IsBusy = false);
        }
    }

    [RelayCommand]
    private void CreateDesktopShortcut()
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            StatusMessage = "Could not locate current executable path for Desktop shortcut.";
            return;
        }

        if (_shellService.TryCreateDesktopShortcut(
                "SE2 Combat Director",
                exePath,
                "Space Engineers 2 Combat Director Control Panel",
                out var createdPath,
                out var error))
        {
            StatusMessage = $"Created Desktop shortcut: {createdPath}";
        }
        else
        {
            StatusMessage = $"Could not create Desktop shortcut: {error}";
            _errorDialogService.ShowWarning("Desktop Shortcut", error ?? "Failed to create Desktop shortcut.");
        }
    }

    [RelayCommand]
    private void OpenAppDataFolder()
    {
        if (!_shellService.TryOpenFolder(_profileStore.BaseDirectoryPath, out var error))
        {
            StatusMessage = $"Could not open data folder: {error}";
        }
    }

    [RelayCommand]
    private async Task ImportPresetAsync(CancellationToken cancellationToken)
    {
        var filePath = _fileDialogService.PickFile(
            "Import Combat Director Preset (.json)",
            "Preset JSON (*.json)|*.json|All files (*.*)|*.*",
            _profileStore.PresetsDirectoryPath);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length <= 0 || info.Length > BridgeProtocolConstants.MaxProfileFileBytes)
            {
                _errorDialogService.ShowWarning("Import Preset", "Selected preset file is empty or exceeds the 1 MB limit.");
                return;
            }

            var json = await File.ReadAllTextAsync(filePath, Encoding.UTF8, cancellationToken);
            var imported = CombatJsonOptions.DeserializeProfile(json);
            if (imported is null)
            {
                _errorDialogService.ShowWarning("Import Preset", "Selected file does not contain a valid Combat Director preset.");
                return;
            }

            var presetName = string.IsNullOrWhiteSpace(imported.ProfileName)
                ? Path.GetFileNameWithoutExtension(filePath)
                : imported.ProfileName.Trim();
            var slug = ProfileStore.SanitizeSlug(string.IsNullOrWhiteSpace(imported.PresetId) || imported.PresetId == "custom"
                ? presetName
                : imported.PresetId);

            var saved = await _profileStore.SaveCustomPresetAsync(
                imported with { PresetId = slug, ProfileName = presetName },
                slug,
                cancellationToken);
            var customPresets = await _profileStore.ListCustomPresetsAsync(cancellationToken);

            await _uiDispatcher.InvokeAsync(() =>
            {
                PopulatePresets(customPresets);
                LoadProfileIntoViewModels(saved, syncPresetSelection: true, markUnsaved: true);
                StatusMessage = $"Imported preset '{saved.ProfileName}'. Click Apply Live to push it to SE2.";
            });
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() =>
            {
                StatusMessage = $"Import preset failed: {ex.Message}";
                _errorDialogService.ShowError("Import Preset Error", ex.Message);
            });
        }
    }

    [RelayCommand]
    private async Task ExportPresetAsync(CancellationToken cancellationToken)
    {
        CombatDirectorProfile current = null!;
        await _uiDispatcher.InvokeAsync(() => current = BuildCurrentProfile());

        var defaultFileName = $"{ProfileStore.SanitizeSlug(string.IsNullOrWhiteSpace(current.ProfileName) ? "combat-preset" : current.ProfileName)}.json";
        var targetPath = _fileDialogService.SaveFile(
            "Export Combat Director Preset (.json)",
            "Preset JSON (*.json)|*.json",
            defaultFileName,
            _profileStore.PresetsDirectoryPath);
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return;
        }

        try
        {
            var json = CombatJsonOptions.SerializeProfile(current, indented: true);
            await File.WriteAllTextAsync(targetPath, json, new UTF8Encoding(false), cancellationToken);
            await _uiDispatcher.InvokeAsync(() => StatusMessage = $"Exported preset '{current.ProfileName}' to '{targetPath}'.");
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() =>
            {
                StatusMessage = $"Export preset failed: {ex.Message}";
                _errorDialogService.ShowError("Export Preset Error", ex.Message);
            });
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunProfileMutation))]
    private async Task ResetBackToStandardAsync(CancellationToken cancellationToken)
    {
        CancelPendingApplyCountdown(updateStatus: false);
        if (Bridge.IsBusy)
        {
            return;
        }

        var vanilla = BuiltInCombatPresets.VanillaStandard;
        await _uiDispatcher.InvokeAsync(() =>
        {
            LoadProfileIntoViewModels(vanilla, syncPresetSelection: true, markUnsaved: false);
            Bridge.IsBusy = true;
        });

        try
        {
            await _profileStore.SaveActiveProfileAsync(vanilla, cancellationToken);
            _lastPersistedOrAppliedProfile = vanilla;
            var health = await _bridgeClient.ProbeHealthAsync(cancellationToken);
            if (!health.IsReachable)
            {
                await _uiDispatcher.InvokeAsync(() =>
                {
                    HasUnsavedEdits = false;
                    StatusMessage = "Reset active profile to Vanilla Standard (SE2 offline).";
                });
                return;
            }

            var resetResult = await _bridgeClient.ResetToVanillaAsync(cancellationToken);
            await Bridge.RefreshTelemetryAfterBridgeMutationAsync(cancellationToken);

            await _uiDispatcher.InvokeAsync(() =>
            {
                HasUnsavedEdits = false;
                StatusMessage = resetResult.Ok
                    ? $"Reset Back to Standard: restored {resetResult.RestoredFields} field(s), despawned {resetResult.DespawnedNpcs} plugin NPC(s). Note: already-spawned vanilla NPCs keep the stats they spawned with."
                    : $"Reset locally, bridge reported restore error: {resetResult.Error}";
            });
        }
        catch (OperationCanceledException)
        {
            _uiDispatcher.InvokeOrPost(() => StatusMessage = "Reset cancelled.");
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() =>
            {
                StatusMessage = $"Reset failed: {ex.Message}";
                _errorDialogService.ShowError("Reset Error", ex.Message);
            });
        }
        finally
        {
            _uiDispatcher.InvokeOrPost(() => Bridge.IsBusy = false);
        }
    }

    [RelayCommand]
    private async Task SaveCustomPresetAsync(CancellationToken cancellationToken)
    {
        var requestedName = CustomPresetNameInput.Trim();
        if (string.IsNullOrWhiteSpace(requestedName))
        {
            _uiDispatcher.InvokeOrPost(() => StatusMessage = "Enter a preset name before saving a custom preset.");
            return;
        }

        try
        {
            var slug = ProfileStore.SanitizeSlug(requestedName);
            CombatDirectorProfile current = null!;
            await _uiDispatcher.InvokeAsync(() =>
            {
                current = BuildCurrentProfile() with
                {
                    PresetId = slug,
                    ProfileName = requestedName,
                    Description = $"Custom preset saved {DateTime.Now:yyyy-MM-dd HH:mm}."
                };
            });

            var saved = await _profileStore.SaveCustomPresetAsync(current, slug, cancellationToken);
            var customPresets = await _profileStore.ListCustomPresetsAsync(cancellationToken);

            await _uiDispatcher.InvokeAsync(() =>
            {
                CustomPresetNameInput = string.Empty;
                IsSavePresetFlyoutOpen = false;
                PopulatePresets(customPresets);
                LoadProfileIntoViewModels(saved, syncPresetSelection: true, markUnsaved: false);
                StatusMessage = $"Saved custom preset '{saved.ProfileName}'.";
            });
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() => StatusMessage = $"Could not save custom preset: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSelectedPreset))]
    private async Task DeleteSelectedCustomPresetAsync(CancellationToken cancellationToken)
    {
        if (SelectedPreset is not { IsBuiltIn: false } target)
        {
            return;
        }

        if (!_errorDialogService.Confirm(
                "Delete Custom Preset",
                $"Delete custom preset '{target.DisplayName}' permanently?"))
        {
            return;
        }

        try
        {
            await _profileStore.DeleteCustomPresetAsync(target.PresetId, cancellationToken);
            var customPresets = await _profileStore.ListCustomPresetsAsync(cancellationToken);

            await _uiDispatcher.InvokeAsync(() =>
            {
                PopulatePresets(customPresets);
                var vanilla = Presets.FirstOrDefault();
                if (vanilla is not null)
                {
                    LoadProfileIntoViewModels(vanilla.Profile, syncPresetSelection: true, markUnsaved: true);
                }

                StatusMessage = $"Deleted custom preset '{target.DisplayName}'.";
            });
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() => StatusMessage = $"Could not delete preset: {ex.Message}");
        }
    }

    private void PopulatePresets(IReadOnlyList<CombatDirectorProfile> customPresets)
    {
        var previousId = SelectedPreset?.PresetId;
        var prevLoading = _isLoadingProfile;
        _isLoadingProfile = true;
        try
        {
            Presets.Clear();
            foreach (var builtIn in BuiltInCombatPresets.All)
            {
                Presets.Add(new PresetItemViewModel(
                    builtIn.PresetId,
                    builtIn.ProfileName,
                    builtIn.Description,
                    IsBuiltIn: true,
                    builtIn));
            }

            foreach (var custom in customPresets)
            {
                Presets.Add(new PresetItemViewModel(
                    custom.PresetId,
                    custom.ProfileName,
                    custom.Description,
                    IsBuiltIn: false,
                    custom));
            }

            if (previousId is not null)
            {
                SelectedPreset = Presets.FirstOrDefault(p => p.PresetId.Equals(previousId, StringComparison.OrdinalIgnoreCase))
                                 ?? Presets.FirstOrDefault();
            }
        }
        finally
        {
            _isLoadingProfile = prevLoading;
        }
    }

    private void LoadProfileIntoViewModels(CombatDirectorProfile profile, bool syncPresetSelection, bool markUnsaved)
    {
        var sanitized = CombatProfileSanitizer.Sanitize(profile);
        var prevLoading = _isLoadingProfile;
        _isLoadingProfile = true;
        try
        {
            _activePresetId = sanitized.PresetId;
            _activeProfileName = sanitized.ProfileName;
            _activeProfileDescription = sanitized.Description;

            Enemies.LoadFrom(sanitized.Npc);
            SquadsAndModes.LoadFrom(sanitized.Modes, sanitized.Safety);
            PlayerAndLoadout.LoadFrom(sanitized.Player, sanitized.SniperRifle);
            Loot.LoadFrom(sanitized.Loot, sanitized.Modes.SupplyDrops);
            SmokeWeatherGrenades.LoadFrom(sanitized.SmokeAndWeather, sanitized.Grenades);
            Boss.LoadFrom(sanitized.Modes.Boss);
            Operations.LoadFrom(sanitized.Operations);
            CampaignAndAllies.LoadFrom(sanitized.Operations, sanitized.Campaign, sanitized.Audio);
            Bridge.UpdateMaxNpcCapDisplay(sanitized.Safety.MaxActivePluginNpcs);

            if (syncPresetSelection)
            {
                SelectedPreset = Presets.FirstOrDefault(p => p.PresetId.Equals(sanitized.PresetId, StringComparison.OrdinalIgnoreCase));
            }

            HasUnsavedEdits = markUnsaved;
            ActiveProfileSummaryText = sanitized.ProfileName;
            RecomputeThreatAssessment(sanitized);
        }
        finally
        {
            _isLoadingProfile = prevLoading;
        }
    }

    private void OnAnySectionChanged()
    {
        if (_isLoadingProfile)
        {
            return;
        }

        _activePresetId = "custom";
        if (!_activeProfileName.EndsWith(" (Modified)", StringComparison.Ordinal))
        {
            _activeProfileName = string.IsNullOrWhiteSpace(_activeProfileName)
                ? "Custom Profile"
                : $"{_activeProfileName} (Modified)";
        }

        HasUnsavedEdits = true;
        ActiveProfileSummaryText = _activeProfileName;
        var current = BuildCurrentProfile();
        Bridge.UpdateMaxNpcCapDisplay(current.Safety.MaxActivePluginNpcs);
        RecomputeThreatAssessment(current);
    }

    private void RecomputeThreatAssessment(CombatDirectorProfile profile)
    {
        var assessment = ThreatRatingCalculator.Evaluate(profile);
        ThreatScore = assessment.Score;
        ThreatCodename = assessment.Codename;
        ThreatTierRangeLabel = assessment.TierRangeLabel;
        ChaosArchetypeLabel = assessment.ChaosArchetype;
        HasChaosArchetype = !string.IsNullOrWhiteSpace(assessment.ChaosArchetype);
        ThreatSeverityKind = assessment.Score switch
        {
            <= 25 => "Low",
            <= 55 => "Medium",
            <= 80 => "High",
            _ => "Omega"
        };
        ThreatBreakdownText =
            $"Tier {assessment.TierRangeLabel} | NPC Threat: {assessment.NpcThreatPoints:0.#} pts | Player Mitigation: {assessment.PlayerMitigationPoints:0.#} pts";
    }

    private void OnBridgeStatusPublished(string message)
    {
        if (!IsApplyCountdownRunning)
        {
            StatusMessage = message;
        }
    }

    private void OnNativeGrenadesDetectedChanged(bool detected) =>
        SmokeWeatherGrenades.NativeKeenGrenadesDetected = detected;

    private void OnClearPluginNpcsRequested() =>
        CancelPendingApplyCountdown(updateStatus: false);

    private void OnWingmanDeploymentToggled(bool enabled)
    {
        if (Volatile.Read(ref _disposed) != 0 || _isLoadingProfile)
        {
            return;
        }

        _ = SyncWingmanToggleImmediatelyAsync(enabled);
    }

    private void OnWingmanOrderChanged(WingmanOrderMode order)
    {
        if (Volatile.Read(ref _disposed) != 0 || _isLoadingProfile)
        {
            return;
        }

        _ = SyncWingmanOrderImmediatelyAsync(order);
    }

    private async Task SyncWingmanToggleImmediatelyAsync(bool enabled)
    {
        try
        {
            // B-05: Patch ONLY Campaign.Wingman (plus auto-enabled SWAT comms checkboxes when armed)
            // onto the last persisted/applied baseline profile so toggling Wingman never silently pushes unrelated edits.
            WingmanSettings wingmanSlice = null!;
            TacticalAudioSettings audioSlice = null!;
            var priorUnsaved = false;
            await _uiDispatcher.InvokeAsync(() =>
            {
                wingmanSlice = CampaignAndAllies.BuildCampaignSettings().Wingman;
                audioSlice = CampaignAndAllies.BuildAudioSettings();
                priorUnsaved = HasUnsavedEdits;
            });

            var baseline = _lastPersistedOrAppliedProfile;
            var patched = CombatProfileSanitizer.Sanitize(baseline with
            {
                Campaign = baseline.Campaign with { Wingman = wingmanSlice },
                Audio = enabled
                    ? baseline.Audio with
                    {
                        EnableCompanionRadioComms = audioSlice.EnableCompanionRadioComms,
                        EnableWindowsTtsRadioAnnouncer = audioSlice.EnableWindowsTtsRadioAnnouncer,
                        EnableSwatWingmanComms = audioSlice.EnableSwatWingmanComms,
                        EnableEnhancedNpcVoiceBarks = audioSlice.EnableEnhancedNpcVoiceBarks
                    }
                    : baseline.Audio
            });

            var saved = await _profileStore.SaveActiveProfileAsync(patched);
            _lastPersistedOrAppliedProfile = saved;
            var otherTabsStillDirty = priorUnsaved && !AreNonWingmanSlicesEqual(BuildCurrentProfile(), saved);

            if (!Bridge.IsConnected || Bridge.IsBusy || IsApplyCountdownRunning)
            {
                await _uiDispatcher.InvokeAsync(() =>
                {
                    HasUnsavedEdits = otherTabsStillDirty;
                    StatusMessage = enabled
                        ? $"Wingman '{saved.Campaign.Wingman.Callsign}' armed — will deploy automatically when SE2 connects."
                        : "Wingman disabled in active-profile.json.";
                });
                return;
            }

            await _uiDispatcher.InvokeAsync(() => Bridge.IsBusy = true);
            try
            {
                var applyResult = await _bridgeClient.ApplyProfileAsync(saved, persistToDisk: true);
                await Bridge.RefreshTelemetryAfterBridgeMutationAsync();
                await _uiDispatcher.InvokeAsync(() =>
                {
                    HasUnsavedEdits = otherTabsStillDirty;
                    StatusMessage = applyResult.Ok
                        ? (enabled
                            ? $"Deployed friendly SPERA Wingman '{saved.Campaign.Wingman.Callsign}' ({saved.Campaign.Wingman.Order})."
                            : "Dismissed SPERA Wingman.")
                        : $"Saved Wingman setting locally, bridge returned: {applyResult.Error}";
                });
            }
            finally
            {
                _uiDispatcher.InvokeOrPost(() => Bridge.IsBusy = false);
            }
        }
        catch (Exception ex)
        {
            _uiDispatcher.InvokeOrPost(() => StatusMessage = $"Wingman sync failed: {ex.Message}");
        }
    }

    private async Task SyncWingmanOrderImmediatelyAsync(WingmanOrderMode order)
    {
        try
        {
            // B-05: Patch only Wingman.Order on the persisted baseline and preserve HasUnsavedEdits for other tabs.
            var priorUnsaved = false;
            WingmanSettings wingmanSlice = null!;
            await _uiDispatcher.InvokeAsync(() =>
            {
                priorUnsaved = HasUnsavedEdits;
                wingmanSlice = CampaignAndAllies.BuildCampaignSettings().Wingman with { Order = order };
            });

            var baseline = _lastPersistedOrAppliedProfile;
            var patched = CombatProfileSanitizer.Sanitize(baseline with
            {
                Campaign = baseline.Campaign with { Wingman = wingmanSlice }
            });

            var saved = await _profileStore.SaveActiveProfileAsync(patched);
            _lastPersistedOrAppliedProfile = saved;
            var otherTabsStillDirty = priorUnsaved && !AreNonWingmanSlicesEqual(BuildCurrentProfile(), saved);

            if (!Bridge.IsConnected || !Bridge.IsInWorld || Bridge.IsBusy || IsApplyCountdownRunning)
            {
                await _uiDispatcher.InvokeAsync(() => HasUnsavedEdits = otherTabsStillDirty);
                return;
            }

            var parameters = JsonSerializer.SerializeToElement(
                new IssueWingmanOrderActionRequest(order.ToString()),
                CombatJsonOptions.Compact);
            await Bridge.InvokeParameterizedActionAsync(
                BridgeProtocolConstants.Actions.IssueWingmanOrder,
                $"Setting Wingman order to {order}...",
                parameters);
            await _uiDispatcher.InvokeAsync(() => HasUnsavedEdits = otherTabsStillDirty);
        }
        catch
        {
        }
    }

    private static bool AreNonWingmanSlicesEqual(CombatDirectorProfile a, CombatDirectorProfile b)
    {
        var normalizedA = a with { LastModifiedUtc = null, Campaign = a.Campaign with { Wingman = b.Campaign.Wingman } };
        var normalizedB = b with { LastModifiedUtc = null };
        return string.Equals(
            CombatJsonOptions.SerializeProfile(normalizedA, indented: false),
            CombatJsonOptions.SerializeProfile(normalizedB, indented: false),
            StringComparison.Ordinal);
    }

    partial void OnIsLiveDrawerOpenChanged(bool value) => PersistUiSettings();

    partial void OnIsApplyCountdownEnabledChanged(bool value) => PersistUiSettings();

    private void LoadPersistedUiSettings()
    {
        if (_userSettingsStore is null)
        {
            return;
        }

        _suppressUiSettingsPersistence = true;
        try
        {
            var settings = _userSettingsStore.Load();
            Bridge.ApplyPersistedUiSettings(
                settings.Port,
                settings.Se2InstallDirOverride,
                settings.PluginDllPathOverride,
                settings.AutoPollTelemetry);
            IsLiveDrawerOpen = settings.IsLiveDrawerOpen;
            IsApplyCountdownEnabled = settings.ApplyCountdownEnabled;
            ApplyCountdownSeconds = settings.ApplyCountdownSeconds;
        }
        finally
        {
            _suppressUiSettingsPersistence = false;
        }
    }

    private void PersistUiSettings()
    {
        if (_suppressUiSettingsPersistence || _userSettingsStore is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var existing = _userSettingsStore.Load();
        _userSettingsStore.Save(existing with
        {
            Port = Bridge.Port,
            Se2InstallDirOverride = string.IsNullOrWhiteSpace(Bridge.Se2InstallDirOverride) ? null : Bridge.Se2InstallDirOverride.Trim(),
            PluginDllPathOverride = string.IsNullOrWhiteSpace(Bridge.PluginDllPathOverride) ? null : Bridge.PluginDllPathOverride.Trim(),
            AutoPollTelemetry = Bridge.AutoPollTelemetry,
            IsLiveDrawerOpen = IsLiveDrawerOpen,
            ApplyCountdownEnabled = IsApplyCountdownEnabled,
            ApplyCountdownSeconds = Math.Clamp(ApplyCountdownSeconds, 0, 120)
        });
    }

    private async Task TryAutoSyncProfileOnConnectAsync()
    {
        if (Volatile.Read(ref _disposed) != 0 || Bridge.IsBusy || IsApplyCountdownRunning)
        {
            return;
        }

        try
        {
            CombatDirectorProfile current = null!;
            var hadUnsaved = false;
            await _uiDispatcher.InvokeAsync(() =>
            {
                current = CombatProfileSanitizer.Sanitize(BuildCurrentProfile());
                hadUnsaved = HasUnsavedEdits;
            });

            var isCurrentVanilla = !hadUnsaved &&
                                   string.Equals(current.PresetId, BuiltInCombatPresets.VanillaStandardId, StringComparison.OrdinalIgnoreCase);
            if (isCurrentVanilla)
            {
                return;
            }

            var remoteState = await _bridgeClient.GetActiveBridgeProfileAsync();
            var remoteIsVanilla = remoteState is { Ok: true, Profile: { } remote } &&
                                  string.Equals(remote.PresetId, BuiltInCombatPresets.VanillaStandardId, StringComparison.OrdinalIgnoreCase);

            if (!hadUnsaved && !remoteIsVanilla)
            {
                return;
            }

            if (Bridge.IsBusy || IsApplyCountdownRunning || !Bridge.IsConnected)
            {
                return;
            }

            await _uiDispatcher.InvokeAsync(() => Bridge.IsBusy = true);
            try
            {
                var saved = await _profileStore.SaveActiveProfileAsync(current);
                var applyResult = await _bridgeClient.ApplyProfileAsync(saved, persistToDisk: true);
                await Bridge.RefreshTelemetryAfterBridgeMutationAsync();
                if (applyResult.Ok)
                {
                    await _uiDispatcher.InvokeAsync(() =>
                    {
                        HasUnsavedEdits = false;
                        StatusMessage = $"Connected & synced '{saved.ProfileName}' live to Space Engineers 2.";
                    });
                }
            }
            finally
            {
                _uiDispatcher.InvokeOrPost(() => Bridge.IsBusy = false);
            }
        }
        catch
        {
        }
    }

    private void OnBridgePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BridgeConnectionViewModel.IsBusy))
        {
            ApplyLiveCommand.NotifyCanExecuteChanged();
            ApplyImmediatelyCommand.NotifyCanExecuteChanged();
            CancelApplyCountdownCommand.NotifyCanExecuteChanged();
            ChaosRollCommand.NotifyCanExecuteChanged();
            StartWarDemoCommand.NotifyCanExecuteChanged();
            ResetBackToStandardCommand.NotifyCanExecuteChanged();
            DeleteSelectedCustomPresetCommand.NotifyCanExecuteChanged();

            if (!Bridge.IsBusy && _pendingAutoSyncOnConnect)
            {
                _pendingAutoSyncOnConnect = false;
                if (Bridge.IsConnected)
                {
                    _ = TryAutoSyncProfileOnConnectAsync();
                }
            }
        }
        else if (e.PropertyName == nameof(BridgeConnectionViewModel.IsConnected))
        {
            var isNowConnected = Bridge.IsConnected;
            if (!_wasBridgeConnected && isNowConnected)
            {
                IsLiveDrawerOpen = true;
                if (Bridge.IsBusy)
                {
                    _pendingAutoSyncOnConnect = true;
                }
                else
                {
                    _ = TryAutoSyncProfileOnConnectAsync();
                }
            }
            else if (!isNowConnected)
            {
                _pendingAutoSyncOnConnect = false;
            }

            _wasBridgeConnected = isNowConnected;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CancelPendingApplyCountdown(updateStatus: false);

        Enemies.Changed -= OnAnySectionChanged;
        SquadsAndModes.Changed -= OnAnySectionChanged;
        PlayerAndLoadout.Changed -= OnAnySectionChanged;
        Loot.Changed -= OnAnySectionChanged;
        SmokeWeatherGrenades.Changed -= OnAnySectionChanged;
        Boss.Changed -= OnAnySectionChanged;
        Operations.Changed -= OnAnySectionChanged;
        CampaignAndAllies.Changed -= OnAnySectionChanged;
        CampaignAndAllies.WingmanDeploymentToggled -= OnWingmanDeploymentToggled;
        CampaignAndAllies.WingmanOrderChanged -= OnWingmanOrderChanged;

        Bridge.StatusPublished -= OnBridgeStatusPublished;
        Bridge.NativeGrenadesDetectedChanged -= OnNativeGrenadesDetectedChanged;
        Bridge.ClearPluginNpcsRequested -= OnClearPluginNpcsRequested;
        Bridge.UserSettingsChanged -= PersistUiSettings;
        Bridge.PropertyChanged -= OnBridgePropertyChanged;
        Bridge.Dispose();
    }
}
