using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Audio;
using SE2CombatDirector.Contracts.Campaign;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Core.Bridge;
using SE2CombatDirector.Core.Storage;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// ViewModel for the <c>Allies &amp; Campaign</c> tab covering Friendly SPERA Wingmen,
/// Persistent Nemesis Dossier &amp; Requisition Support, Base Siege Escalation &amp; Sabotage,
/// Night-Ops Stealth &amp; Cover Doctrine, and Combat Music &amp; Tactical Radio Audio Deck.
/// </summary>
public sealed partial class CampaignAndAlliesTabViewModel : SettingsSectionViewModelBase
{
    private readonly INemesisRosterStore? _rosterStore;
    private readonly ITacticalAudioService _tacticalAudioService;
    private readonly IShellService _shellService;
    private readonly IFileDialogService _fileDialogService;
    private readonly ICombatBridgeClient? _bridgeClient;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IErrorDialogService _errorDialogService;

    private bool _wingmanEnabled;
    private WingmanGenderMode _wingmanGender = WingmanGenderMode.Female;
    private string _wingmanCallsign = "Valkyrie-1";
    private WingmanOrderMode _wingmanOrder = WingmanOrderMode.FollowAndAssist;
    private bool _autoBoardPlayerVehicle = true;
    private bool _enableLastStandPlayerRevive = true;
    private bool _enableTalkativeComms;

    private bool _nemesisEnabled;
    private bool _autoAmbushReturningNemesis = true;
    private double _retreatHealthThresholdPercent = 18.0;
    private bool _enableRequisitionSupport = true;
    private bool _allowJetpackNemesis = true;
    private RequisitionSupportKind _selectedSupportKind = RequisitionSupportKind.AlliedSupplyDrop;
    private NemesisRecord? _selectedRival;
    private int _rosterRequisitionPoints;
    private string _chronicleSummary = "No Nemesis rivalries recorded yet.";

    private bool _baseEscalationEnabled;
    private bool _scaleByBlockFootprint = true;
    private bool _scaleByPowerOutput = true;
    private bool _scaleByActiveTurrets = true;
    private bool _enablePreSiegeReconScout = true;
    private bool _enableArtilleryBombardmentAtHighTier = true;
    private bool _enableJumpPackRoofFlankers = true;
    private bool _useNativeJetpackRoofFlankers = true;
    private bool _enablePowerBlackoutSaboteurs;

    private bool _enableNightDarknessAmbush;
    private bool _nightCrouchStalking = true;
    private bool _enableFlashlightConeOutposts;
    private bool _enableTacticalSuitNightVision;
    private CoverMovementDoctrine _coverDoctrine = CoverMovementDoctrine.Vanilla;

    private CombatMusicMode _musicMode = CombatMusicMode.VanillaDefault;
    private bool _enableEnhancedNpcVoiceBarks;
    private bool _enableCompanionRadioComms;
    private bool _enableWindowsTtsRadioAnnouncer;
    private bool _enableInGameComputerSuitVocals;
    private bool _enableOrdnanceInboundWarnings;
    private bool _enableSwatWingmanComms;
    private bool _enablePreAmbushEerieSilence;
    private double _preAmbushSilenceSeconds = 5.5;
    private bool _enableNightStalkerSpatialAudio;
    private bool _enablePeacefulAmbientSoundscape;
    private TacticalRadioVoiceStyle _radioVoiceStyle = TacticalRadioVoiceStyle.MixedFemaleForwardCrew;
    private double _radioCalloutCooldownSeconds = 4.0;
    private bool _addRadioSquelchFilter = true;
    private double _companionMusicVolumePercent = 65.0;
    private double _companionCommsVolumePercent = 80.0;
    private string _customMusicFolderPath = string.Empty;
    private string _customCommsFolderPath = string.Empty;
    private string _audioDeckStatusText = "Audio Deck ready.";

    public CampaignAndAlliesTabViewModel(
        BridgeConnectionViewModel? bridge = null,
        INemesisRosterStore? rosterStore = null,
        ITacticalAudioService? tacticalAudioService = null,
        IShellService? shellService = null,
        ICombatBridgeClient? bridgeClient = null,
        IUiDispatcher? uiDispatcher = null,
        IFileDialogService? fileDialogService = null,
        IErrorDialogService? errorDialogService = null)
    {
        Bridge = bridge;
        _rosterStore = rosterStore;
        _tacticalAudioService = tacticalAudioService ?? NullTacticalAudioService.Instance;
        _shellService = shellService ?? NullShellService.Instance;
        _fileDialogService = fileDialogService ?? NullFileDialogService.Instance;
        _bridgeClient = bridgeClient;
        _uiDispatcher = uiDispatcher ?? NullUiDispatcher.Instance;
        _errorDialogService = errorDialogService ?? NullErrorDialogService.Instance;

        if (Bridge is not null)
        {
            Bridge.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is nameof(BridgeConnectionViewModel.CanRunWorldDirectorActions) or nameof(BridgeConnectionViewModel.IsConnected) or nameof(BridgeConnectionViewModel.IsInWorld) or nameof(BridgeConnectionViewModel.IsBusy))
                {
                    ReloadSelectedBossCommand.NotifyCanExecuteChanged();
                    CallSupportCommand.NotifyCanExecuteChanged();
                }
            };
        }

        var campaignDefaults = new AlliesAndCampaignSettings();
        var opsDefaults = new WorldOperationsSettings();
        _allowJetpackNemesis = campaignDefaults.Nemesis.AllowJetpackNemesis;
        _useNativeJetpackRoofFlankers = opsDefaults.BaseEscalation.UseNativeJetpackRoofFlankers;
        _enableTacticalSuitNightVision = opsDefaults.NightStealth.EnableTacticalSuitNightVision;

        WingmanHealthMultiplier = RegisterStat(
            "Wingman Health Multiplier",
            "×",
            "Effective virtual HP multiplier for your allied SPERA Wingman/Wingwoman.",
            campaignDefaults.Wingman.HealthMultiplier,
            0.5, 20.0, tickStep: 0.5, hardMin: 0.25, decimalPlaces: 2);

        WingmanAccuracyMultiplier = RegisterStat(
            "Wingman Accuracy Multiplier",
            "×",
            "Weapon accuracy factor for friendly SPERA companions.",
            campaignDefaults.Wingman.AccuracyMultiplier,
            0.5, 3.0, tickStep: 0.1, hardMin: 0.25, decimalPlaces: 2);

        WingmanRespawnCooldownSeconds = RegisterStat(
            "Wingman Respawn Cooldown",
            "s",
            "Seconds before a downed SPERA Wingman automatically redeploys near you.",
            campaignDefaults.Wingman.RespawnCooldownSeconds,
            15.0, 300.0, tickStep: 15.0, hardMin: 10.0, isInteger: true);

        LegendaryLootMultiplier = RegisterStat(
            "Nemesis Legendary Loot Mult",
            "×",
            "Quantity multiplier applied to the Legendary War-Chest when defeating an Arch-Enemy.",
            campaignDefaults.Nemesis.LegendaryLootMultiplier,
            1.0, 8.0, tickStep: 0.5, hardMin: 1.0, decimalPlaces: 1);

        NightAmbushHoldFireMeters = RegisterStat(
            "Night Hold-Fire Distance",
            "m",
            "Stalking NPCs withhold gunfire until within this dark ambush distance unless spotted.",
            opsDefaults.NightStealth.NightAmbushHoldFireMeters,
            3.0, 60.0, tickStep: 1.0, hardMin: 3.0, decimalPlaces: 0);

        NightStalkSpeedMultiplier = RegisterStat(
            "Night Stalk Speed Factor",
            "×",
            "Stealth approach movement speed multiplier used by nighttime ambush squads.",
            opsDefaults.NightStealth.NightStalkSpeedMultiplier,
            0.15, 1.2, tickStep: 0.05, hardMin: 0.1, decimalPlaces: 2);

        GuardFlashlightConeDegrees = RegisterStat(
            "Flashlight Sight Cone",
            "°",
            "Horizontal searchlight FOV cone width for patrolling night-ops guards.",
            opsDefaults.NightStealth.GuardFlashlightConeDegrees,
            15.0, 90.0, tickStep: 2.0, hardMin: 10.0, decimalPlaces: 0);

        GuardFlashlightRangeMeters = RegisterStat(
            "Flashlight Sight Distance",
            "m",
            "Detection range inside a guard's active flashlight beam when player lights are OFF.",
            opsDefaults.NightStealth.GuardFlashlightRangeMeters,
            10.0, 80.0, tickStep: 2.0, hardMin: 5.0, decimalPlaces: 0);

        PlayerLightsOnDetectionMeters = RegisterStat(
            "Lights-On Exposure Range",
            "m",
            "Extended distance at which guards spot the player if helmet/vehicle lights are ON.",
            opsDefaults.NightStealth.PlayerLightsOnDetectionMeters,
            35.0, 200.0, tickStep: 5.0, hardMin: 20.0, decimalPlaces: 0);
    }

    public BridgeConnectionViewModel? Bridge { get; }

    public ObservableCollection<NemesisRecord> Rivals { get; } = [];

    public override string SectionKey => "campaign";

    public override string NavigationTitle => "Allies & Campaign";

    public override string PageSubtitle => "Command SPERA Wingmen, manage Nemesis rivals, tune Base Siege & Night Stealth, and drive Combat Audio.";

    public override string IconKey => "IconCompanionAudio";

    public override bool IsStatusBadgeActive =>
        WingmanEnabled || NemesisEnabled || EnableNightDarknessAmbush || EnableFlashlightConeOutposts || BaseEscalationEnabled;

    public override string StatusBadgeText => WingmanEnabled && NemesisEnabled
        ? "Allies + Rivals"
        : WingmanEnabled
            ? "Wingman"
            : NemesisEnabled
                ? "Nemesis"
                : "Tactical";

    public event Action<bool>? WingmanDeploymentToggled;

    public event Action<WingmanOrderMode>? WingmanOrderChanged;

    public bool WingmanEnabled
    {
        get => _wingmanEnabled;
        set
        {
            var interactive = !IsLoading;
            if (SetSectionProperty(ref _wingmanEnabled, value) && interactive)
            {
                if (value && _wingmanOrder is not WingmanOrderMode.FollowAndAssist and not WingmanOrderMode.FieldMedic)
                {
                    SetProperty(ref _wingmanOrder, WingmanOrderMode.FollowAndAssist, nameof(WingmanOrder));
                }

                if (value)
                {
                    EnableCompanionRadioComms = true;
                    EnableWindowsTtsRadioAnnouncer = true;
                    EnableSwatWingmanComms = true;
                    EnableEnhancedNpcVoiceBarks = true;
                }

                WingmanDeploymentToggled?.Invoke(value);
            }
        }
    }

    public WingmanGenderMode WingmanGender
    {
        get => _wingmanGender;
        set => SetSectionProperty(ref _wingmanGender, value);
    }

    public string WingmanCallsign
    {
        get => _wingmanCallsign;
        set => SetSectionProperty(ref _wingmanCallsign, string.IsNullOrWhiteSpace(value) ? "Valkyrie-1" : value);
    }

    public WingmanOrderMode WingmanOrder
    {
        get => _wingmanOrder;
        set
        {
            var interactive = !IsLoading;
            if (SetSectionProperty(ref _wingmanOrder, value) && interactive && _wingmanEnabled)
            {
                WingmanOrderChanged?.Invoke(value);
            }
        }
    }

    public bool AutoBoardPlayerVehicle
    {
        get => _autoBoardPlayerVehicle;
        set => SetSectionProperty(ref _autoBoardPlayerVehicle, value);
    }

    public bool EnableLastStandPlayerRevive
    {
        get => _enableLastStandPlayerRevive;
        set => SetSectionProperty(ref _enableLastStandPlayerRevive, value);
    }

    public bool EnableTalkativeComms
    {
        get => _enableTalkativeComms;
        set => SetSectionProperty(ref _enableTalkativeComms, value);
    }

    public bool NemesisEnabled
    {
        get => _nemesisEnabled;
        set => SetSectionProperty(ref _nemesisEnabled, value);
    }

    public bool AutoAmbushReturningNemesis
    {
        get => _autoAmbushReturningNemesis;
        set => SetSectionProperty(ref _autoAmbushReturningNemesis, value);
    }

    public double RetreatHealthThresholdPercent
    {
        get => _retreatHealthThresholdPercent;
        set => SetSectionProperty(ref _retreatHealthThresholdPercent, Math.Clamp(value, 5.0, 50.0));
    }

    public bool EnableRequisitionSupport
    {
        get => _enableRequisitionSupport;
        set => SetSectionProperty(ref _enableRequisitionSupport, value);
    }

    public bool AllowJetpackNemesis
    {
        get => _allowJetpackNemesis;
        set => SetSectionProperty(ref _allowJetpackNemesis, value);
    }

    public RequisitionSupportKind SelectedSupportKind
    {
        get => _selectedSupportKind;
        set => SetProperty(ref _selectedSupportKind, value);
    }

    public NemesisRecord? SelectedRival
    {
        get => _selectedRival;
        set => SetProperty(ref _selectedRival, value);
    }

    public int RosterRequisitionPoints
    {
        get => _rosterRequisitionPoints;
        private set => SetProperty(ref _rosterRequisitionPoints, value);
    }

    public string ChronicleSummary
    {
        get => _chronicleSummary;
        private set => SetProperty(ref _chronicleSummary, value);
    }

    public bool BaseEscalationEnabled
    {
        get => _baseEscalationEnabled;
        set => SetSectionProperty(ref _baseEscalationEnabled, value);
    }

    public bool ScaleByBlockFootprint
    {
        get => _scaleByBlockFootprint;
        set => SetSectionProperty(ref _scaleByBlockFootprint, value);
    }

    public bool ScaleByPowerOutput
    {
        get => _scaleByPowerOutput;
        set => SetSectionProperty(ref _scaleByPowerOutput, value);
    }

    public bool ScaleByActiveTurrets
    {
        get => _scaleByActiveTurrets;
        set => SetSectionProperty(ref _scaleByActiveTurrets, value);
    }

    public bool EnablePreSiegeReconScout
    {
        get => _enablePreSiegeReconScout;
        set => SetSectionProperty(ref _enablePreSiegeReconScout, value);
    }

    public bool EnableArtilleryBombardmentAtHighTier
    {
        get => _enableArtilleryBombardmentAtHighTier;
        set => SetSectionProperty(ref _enableArtilleryBombardmentAtHighTier, value);
    }

    public bool EnableJumpPackRoofFlankers
    {
        get => _enableJumpPackRoofFlankers;
        set => SetSectionProperty(ref _enableJumpPackRoofFlankers, value);
    }

    public bool UseNativeJetpackRoofFlankers
    {
        get => _useNativeJetpackRoofFlankers;
        set => SetSectionProperty(ref _useNativeJetpackRoofFlankers, value);
    }

    public bool EnablePowerBlackoutSaboteurs
    {
        get => _enablePowerBlackoutSaboteurs;
        set => SetSectionProperty(ref _enablePowerBlackoutSaboteurs, value);
    }

    public bool EnableNightDarknessAmbush
    {
        get => _enableNightDarknessAmbush;
        set => SetSectionProperty(ref _enableNightDarknessAmbush, value);
    }

    public bool NightCrouchStalking
    {
        get => _nightCrouchStalking;
        set => SetSectionProperty(ref _nightCrouchStalking, value);
    }

    public bool EnableFlashlightConeOutposts
    {
        get => _enableFlashlightConeOutposts;
        set => SetSectionProperty(ref _enableFlashlightConeOutposts, value);
    }

    public bool EnableTacticalSuitNightVision
    {
        get => _enableTacticalSuitNightVision;
        set => SetSectionProperty(ref _enableTacticalSuitNightVision, value);
    }

    public CoverMovementDoctrine CoverDoctrine
    {
        get => _coverDoctrine;
        set => SetSectionProperty(ref _coverDoctrine, value);
    }

    public CombatMusicMode MusicMode
    {
        get => _musicMode;
        set
        {
            if (SetSectionProperty(ref _musicMode, value))
            {
                ConfigureAudioService();
            }
        }
    }

    public bool EnableEnhancedNpcVoiceBarks
    {
        get => _enableEnhancedNpcVoiceBarks;
        set => SetSectionProperty(ref _enableEnhancedNpcVoiceBarks, value);
    }

    public bool EnableCompanionRadioComms
    {
        get => _enableCompanionRadioComms;
        set
        {
            if (SetSectionProperty(ref _enableCompanionRadioComms, value))
            {
                ConfigureAudioService();
            }
        }
    }

    public bool EnableWindowsTtsRadioAnnouncer
    {
        get => _enableWindowsTtsRadioAnnouncer;
        set
        {
            if (SetSectionProperty(ref _enableWindowsTtsRadioAnnouncer, value))
            {
                ConfigureAudioService();
            }
        }
    }

    public bool EnableInGameComputerSuitVocals
    {
        get => _enableInGameComputerSuitVocals;
        set => SetSectionProperty(ref _enableInGameComputerSuitVocals, value);
    }

    public bool EnableOrdnanceInboundWarnings
    {
        get => _enableOrdnanceInboundWarnings;
        set
        {
            if (SetSectionProperty(ref _enableOrdnanceInboundWarnings, value))
            {
                ConfigureAudioService();
            }
        }
    }

    public bool EnableSwatWingmanComms
    {
        get => _enableSwatWingmanComms;
        set
        {
            if (SetSectionProperty(ref _enableSwatWingmanComms, value))
            {
                ConfigureAudioService();
            }
        }
    }

    public bool EnablePreAmbushEerieSilence
    {
        get => _enablePreAmbushEerieSilence;
        set
        {
            if (SetSectionProperty(ref _enablePreAmbushEerieSilence, value))
            {
                ConfigureAudioService();
            }
        }
    }

    public double PreAmbushSilenceSeconds
    {
        get => _preAmbushSilenceSeconds;
        set
        {
            if (SetSectionProperty(ref _preAmbushSilenceSeconds, Math.Round(Math.Clamp(value, 2.0, 15.0), 1)))
            {
                ConfigureAudioService();
            }
        }
    }

    public bool EnableNightStalkerSpatialAudio
    {
        get => _enableNightStalkerSpatialAudio;
        set => SetSectionProperty(ref _enableNightStalkerSpatialAudio, value);
    }

    public bool EnablePeacefulAmbientSoundscape
    {
        get => _enablePeacefulAmbientSoundscape;
        set
        {
            if (SetSectionProperty(ref _enablePeacefulAmbientSoundscape, value))
            {
                ConfigureAudioService();
            }
        }
    }

    public TacticalRadioVoiceStyle RadioVoiceStyle
    {
        get => _radioVoiceStyle;
        set
        {
            if (SetSectionProperty(ref _radioVoiceStyle, value))
            {
                ConfigureAudioService();
            }
        }
    }

    public double RadioCalloutCooldownSeconds
    {
        get => _radioCalloutCooldownSeconds;
        set
        {
            if (SetSectionProperty(ref _radioCalloutCooldownSeconds, Math.Round(Math.Clamp(value, 1.5, 30.0), 1)))
            {
                ConfigureAudioService();
            }
        }
    }

    public bool AddRadioSquelchFilter
    {
        get => _addRadioSquelchFilter;
        set
        {
            if (SetSectionProperty(ref _addRadioSquelchFilter, value))
            {
                ConfigureAudioService();
            }
        }
    }

    public double CompanionMusicVolumePercent
    {
        get => _companionMusicVolumePercent;
        set
        {
            if (SetSectionProperty(ref _companionMusicVolumePercent, Math.Clamp(value, 0.0, 100.0)))
            {
                ConfigureAudioService();
            }
        }
    }

    public double CompanionCommsVolumePercent
    {
        get => _companionCommsVolumePercent;
        set
        {
            if (SetSectionProperty(ref _companionCommsVolumePercent, Math.Clamp(value, 0.0, 100.0)))
            {
                ConfigureAudioService();
            }
        }
    }

    public string CustomMusicFolderPath
    {
        get => _customMusicFolderPath;
        set
        {
            if (SetSectionProperty(ref _customMusicFolderPath, value ?? string.Empty) && !IsLoading)
            {
                ConfigureAudioService();
            }
        }
    }

    public string CustomCommsFolderPath
    {
        get => _customCommsFolderPath;
        set
        {
            if (SetSectionProperty(ref _customCommsFolderPath, value ?? string.Empty) && !IsLoading)
            {
                ConfigureAudioService();
            }
        }
    }

    public string DetectedVoiceCastSummary => _tacticalAudioService.DetectedVoiceCastSummary;

    public string AudioDeckStatusText
    {
        get => _audioDeckStatusText;
        private set => SetProperty(ref _audioDeckStatusText, value);
    }

    public StatSettingViewModel WingmanHealthMultiplier { get; }
    public StatSettingViewModel WingmanAccuracyMultiplier { get; }
    public StatSettingViewModel WingmanRespawnCooldownSeconds { get; }
    public StatSettingViewModel LegendaryLootMultiplier { get; }
    public StatSettingViewModel NightAmbushHoldFireMeters { get; }
    public StatSettingViewModel NightStalkSpeedMultiplier { get; }
    public StatSettingViewModel GuardFlashlightConeDegrees { get; }
    public StatSettingViewModel GuardFlashlightRangeMeters { get; }
    public StatSettingViewModel PlayerLightsOnDetectionMeters { get; }

    public IReadOnlyList<EnumOption<WingmanGenderMode>> WingmanGenderModes { get; } =
    [
        new(WingmanGenderMode.Female, "Female Wingwoman (SPERA)"),
        new(WingmanGenderMode.Male, "Male Wingman (SPERA)"),
        new(WingmanGenderMode.DuoMaleAndFemale, "Co-Op Duo (Male + Female)"),
        new(WingmanGenderMode.Random, "Randomized Callsign")
    ];

    public IReadOnlyList<EnumOption<WingmanOrderMode>> WingmanOrderModes { get; } =
    [
        new(WingmanOrderMode.FollowAndAssist, "Follow & Assist Player"),
        new(WingmanOrderMode.GuardBase, "Guard Base Perimeter"),
        new(WingmanOrderMode.HoldPosition, "Hold Current Position"),
        new(WingmanOrderMode.FieldMedic, "Field Medic & Revive Support")
    ];

    public IReadOnlyList<EnumOption<RequisitionSupportKind>> RequisitionSupportKinds { get; } =
    [
        new(RequisitionSupportKind.OrbitalSmokeScreen, "Orbital Smoke Screen (20 RP)"),
        new(RequisitionSupportKind.AlliedSupplyDrop, "Allied Supply Drop (25 RP)"),
        new(RequisitionSupportKind.WingmanReinforcement, "Emergency Wingman (40 RP)"),
        new(RequisitionSupportKind.DangerCloseArtillery, "Danger-Close Artillery (50 RP)")
    ];

    public IReadOnlyList<EnumOption<CoverMovementDoctrine>> CoverDoctrines { get; } =
    [
        new(CoverMovementDoctrine.Vanilla, "Vanilla SE2 Maneuver"),
        new(CoverMovementDoctrine.TacticalCoverBound, "Tactical Cover-to-Cover Bound"),
        new(CoverMovementDoctrine.AggressiveLeapfrog, "Aggressive Smoke & Leapfrog")
    ];

    public IReadOnlyList<EnumOption<CombatMusicMode>> CombatMusicModes { get; } =
    [
        new(CombatMusicMode.VanillaDefault, "Vanilla SE2 Audio"),
        new(CombatMusicMode.ForceInGameCombatTheme, "In-Game Combat Playlist"),
        new(CombatMusicMode.CompanionCustomSoundtrack, "Desktop Custom Soundtrack"),
        new(CombatMusicMode.HybridBoth, "Hybrid (In-Game + Desktop)")
    ];

    public IReadOnlyList<EnumOption<TacticalRadioVoiceStyle>> RadioVoiceStyles { get; } =
    [
        new(TacticalRadioVoiceStyle.MixedFemaleForwardCrew, "Mixed Female-Forward Crew + SWAT"),
        new(TacticalRadioVoiceStyle.ShipAiAthenaOnly, "Ship / Suit AI (Athena) Only"),
        new(TacticalRadioVoiceStyle.MilitaryCommandAndSwat, "Orbital Overwatch + SWAT Only")
    ];

    [RelayCommand]
    private async Task RefreshRosterAsync(CancellationToken cancellationToken)
    {
        try
        {
            NemesisRosterDocument? doc = null;
            if (Bridge is { IsConnected: true } && _bridgeClient is not null)
            {
                var campaignResp = await _bridgeClient.GetCampaignStateAsync(cancellationToken);
                if (campaignResp.Ok)
                {
                    doc = campaignResp.Roster;
                }
            }

            doc ??= _rosterStore is not null
                ? await _rosterStore.LoadRosterAsync(cancellationToken)
                : new NemesisRosterDocument();

            var resolvedDoc = doc;
            await _uiDispatcher.InvokeAsync(() => ApplyRosterDocument(resolvedDoc));
        }
        catch
        {
        }
    }

    public bool CanRunBridgeWorldActions => Bridge is { CanRunWorldDirectorActions: true };

    [RelayCommand]
    private async Task ResetRosterAsync(CancellationToken cancellationToken)
    {
        if (_rosterStore is null) return;
        if (!_errorDialogService.Confirm(
                "Reset Nemesis Roster",
                "Clear all recorded Nemesis rivals, chronicle entries, and Requisition Points?\n\nThis cannot be undone."))
        {
            return;
        }

        var doc = await _rosterStore.ResetRosterAsync(cancellationToken);
        if (Bridge is { IsConnected: true } && _bridgeClient is not null)
        {
            try
            {
                await _bridgeClient.InvokeActionAsync(
                    BridgeProtocolConstants.Actions.ResetNemesisRoster,
                    parameters: null,
                    cancellationToken);
            }
            catch
            {
            }
        }

        await _uiDispatcher.InvokeAsync(() => ApplyRosterDocument(doc));
    }

    [RelayCommand(CanExecute = nameof(CanRunBridgeWorldActions))]
    private Task ReloadSelectedBossAsync(CancellationToken cancellationToken)
    {
        if (Bridge is null) return Task.CompletedTask;
        JsonElement? parameters = SelectedRival is not null
            ? JsonSerializer.SerializeToElement(
                new ReloadNemesisActionRequest(SelectedRival.Id),
                SE2CombatDirector.Contracts.Serialization.CombatJsonOptions.Compact)
            : null;
        return Bridge.InvokeParameterizedActionAsync(
            BridgeProtocolConstants.Actions.ReloadSurvivingBoss,
            "Deploying selected Nemesis Boss...",
            parameters,
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanRunBridgeWorldActions))]
    private Task CallSupportAsync(CancellationToken cancellationToken)
    {
        if (Bridge is null) return Task.CompletedTask;
        var parameters = JsonSerializer.SerializeToElement(
            new CallRequisitionActionRequest(SelectedSupportKind.ToString()),
            SE2CombatDirector.Contracts.Serialization.CombatJsonOptions.Compact);
        return Bridge.InvokeParameterizedActionAsync(
            BridgeProtocolConstants.Actions.CallRequisitionSupport,
            $"Calling Requisition Support ({SelectedSupportKind})...",
            parameters,
            cancellationToken);
    }

    [RelayCommand]
    private void TestMusicSample()
    {
        ConfigureAudioService();
        _tacticalAudioService.PlayTestMusicSample();
        AudioDeckStatusText = _tacticalAudioService.CurrentPlaybackState;
    }

    [RelayCommand]
    private void TestRadioCallout()
    {
        ConfigureAudioService();
        _tacticalAudioService.PlayTestPersonaCallout(TacticalVoicePersona.AthenaShipAi, TacticalVocalCatalog.CueKeys.RocketsInbound);
        AudioDeckStatusText = _tacticalAudioService.CurrentPlaybackState;
    }

    [RelayCommand]
    private void TestSwatWingmanCallout()
    {
        ConfigureAudioService();
        _tacticalAudioService.PlayTestPersonaCallout(TacticalVoicePersona.ValkyrieFemaleSwat, TacticalVocalCatalog.CueKeys.WingmanContactIncoming, stereoPan: -0.35);
        AudioDeckStatusText = _tacticalAudioService.CurrentPlaybackState;
    }

    [RelayCommand]
    private void TestArtemisOverwatchCallout()
    {
        ConfigureAudioService();
        _tacticalAudioService.PlayTestPersonaCallout(TacticalVoicePersona.ArtemisOverwatch, TacticalVocalCatalog.CueKeys.BogiesApproaching);
        AudioDeckStatusText = _tacticalAudioService.CurrentPlaybackState;
    }

    [RelayCommand]
    private void TestReaperMaleSwatCallout()
    {
        ConfigureAudioService();
        _tacticalAudioService.PlayTestPersonaCallout(TacticalVoicePersona.ReaperMaleSwat, TacticalVocalCatalog.CueKeys.WingmanTangoDown, stereoPan: 0.35);
        AudioDeckStatusText = _tacticalAudioService.CurrentPlaybackState;
    }

    [RelayCommand]
    private void BrowseCustomMusicFolder()
    {
        var initial = !string.IsNullOrWhiteSpace(CustomMusicFolderPath)
            ? CustomMusicFolderPath
            : WpfTacticalAudioService.GetDefaultAudioRoot();
        var picked = _fileDialogService.PickFolder("Select Custom Combat Music Folder (.mp3 / .wav)", initial);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            CustomMusicFolderPath = picked;
            AudioDeckStatusText = $"Custom music folder set: '{picked}'.";
        }
    }

    [RelayCommand]
    private void ClearCustomMusicFolder()
    {
        CustomMusicFolderPath = string.Empty;
        AudioDeckStatusText = "Reverted to default %LocalAppData%\\SE2 Combat Director\\audio\\music folders.";
    }

    [RelayCommand]
    private void BrowseCustomCommsFolder()
    {
        var initial = !string.IsNullOrWhiteSpace(CustomCommsFolderPath)
            ? CustomCommsFolderPath
            : WpfTacticalAudioService.GetDefaultAudioRoot();
        var picked = _fileDialogService.PickFolder("Select Custom Radio Comms Voice Pack Folder (.wav / .mp3)", initial);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            CustomCommsFolderPath = picked;
            AudioDeckStatusText = $"Custom comms folder set: '{picked}'.";
        }
    }

    [RelayCommand]
    private void ClearCustomCommsFolder()
    {
        CustomCommsFolderPath = string.Empty;
        AudioDeckStatusText = "Reverted to default %LocalAppData%\\SE2 Combat Director\\audio\\comms folder.";
    }

    [RelayCommand]
    private void TestWindSilence()
    {
        ConfigureAudioService();
        _tacticalAudioService.PlayTestWindSilenceSample();
        AudioDeckStatusText = _tacticalAudioService.CurrentPlaybackState;
    }

    [RelayCommand]
    private void OpenAudioFolder()
    {
        var root = WpfTacticalAudioService.GetDefaultAudioRoot();
        if (!_shellService.TryOpenFolder(root, out var error))
        {
            AudioDeckStatusText = $"Unable to open audio folder: {error}";
            return;
        }

        AudioDeckStatusText = $"Opened '{root}'.";
    }

    public void ApplyRosterDocument(NemesisRosterDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        Rivals.Clear();
        foreach (var rival in doc.Rivals)
        {
            Rivals.Add(rival);
        }

        SelectedRival ??= Rivals.FirstOrDefault(r => !r.IsDefeated) ?? Rivals.FirstOrDefault();
        RosterRequisitionPoints = doc.RequisitionPoints;
        ChronicleSummary = doc.ChronicleEntries.Count > 0
            ? string.Join(" • ", doc.ChronicleEntries.TakeLast(3).Reverse())
            : "No Nemesis rivalries recorded yet.";
    }

    public void LoadFrom(WorldOperationsSettings operations, AlliesAndCampaignSettings campaign, TacticalAudioSettings audio)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(campaign);
        ArgumentNullException.ThrowIfNull(audio);

        RunWhileLoading(() =>
        {
            WingmanEnabled = campaign.Wingman.Enabled;
            WingmanGender = campaign.Wingman.GenderMode;
            WingmanCallsign = campaign.Wingman.Callsign;
            WingmanOrder = campaign.Wingman.Order;
            WingmanHealthMultiplier.Load(campaign.Wingman.HealthMultiplier);
            WingmanAccuracyMultiplier.Load(campaign.Wingman.AccuracyMultiplier);
            AutoBoardPlayerVehicle = campaign.Wingman.AutoBoardPlayerVehicle;
            EnableLastStandPlayerRevive = campaign.Wingman.EnableLastStandPlayerRevive;
            EnableTalkativeComms = campaign.Wingman.EnableTalkativeComms;
            WingmanRespawnCooldownSeconds.Load(campaign.Wingman.RespawnCooldownSeconds);

            NemesisEnabled = campaign.Nemesis.Enabled;
            AutoAmbushReturningNemesis = campaign.Nemesis.AutoAmbushReturningNemesis;
            RetreatHealthThresholdPercent = campaign.Nemesis.RetreatHealthThresholdPercent;
            LegendaryLootMultiplier.Load(campaign.Nemesis.LegendaryLootMultiplier);
            EnableRequisitionSupport = campaign.Nemesis.EnableRequisitionSupport;
            AllowJetpackNemesis = campaign.Nemesis.AllowJetpackNemesis;

            BaseEscalationEnabled = operations.BaseEscalation.Enabled;
            ScaleByBlockFootprint = operations.BaseEscalation.ScaleByBlockFootprint;
            ScaleByPowerOutput = operations.BaseEscalation.ScaleByPowerOutput;
            ScaleByActiveTurrets = operations.BaseEscalation.ScaleByActiveTurrets;
            EnablePreSiegeReconScout = operations.BaseEscalation.EnablePreSiegeReconScout;
            EnableArtilleryBombardmentAtHighTier = operations.BaseEscalation.EnableArtilleryBombardmentAtHighTier;
            EnableJumpPackRoofFlankers = operations.BaseEscalation.EnableJumpPackRoofFlankers;
            UseNativeJetpackRoofFlankers = operations.BaseEscalation.UseNativeJetpackRoofFlankers;
            EnablePowerBlackoutSaboteurs = operations.BaseEscalation.EnablePowerBlackoutSaboteurs;

            EnableNightDarknessAmbush = operations.NightStealth.EnableNightDarknessAmbush;
            NightAmbushHoldFireMeters.Load(operations.NightStealth.NightAmbushHoldFireMeters);
            NightStalkSpeedMultiplier.Load(operations.NightStealth.NightStalkSpeedMultiplier);
            NightCrouchStalking = operations.NightStealth.NightCrouchStalking;
            EnableFlashlightConeOutposts = operations.NightStealth.EnableFlashlightConeOutposts;
            GuardFlashlightConeDegrees.Load(operations.NightStealth.GuardFlashlightConeDegrees);
            GuardFlashlightRangeMeters.Load(operations.NightStealth.GuardFlashlightRangeMeters);
            PlayerLightsOnDetectionMeters.Load(operations.NightStealth.PlayerLightsOnDetectionMeters);
            EnableTacticalSuitNightVision = operations.NightStealth.EnableTacticalSuitNightVision;
            CoverDoctrine = operations.NightStealth.CoverDoctrine;

            MusicMode = audio.MusicMode;
            EnableEnhancedNpcVoiceBarks = audio.EnableEnhancedNpcVoiceBarks;
            EnableCompanionRadioComms = audio.EnableCompanionRadioComms;
            EnableWindowsTtsRadioAnnouncer = audio.EnableWindowsTtsRadioAnnouncer;
            EnableInGameComputerSuitVocals = audio.EnableInGameComputerSuitVocals;
            EnableOrdnanceInboundWarnings = audio.EnableOrdnanceInboundWarnings;
            EnableSwatWingmanComms = audio.EnableSwatWingmanComms;
            EnablePreAmbushEerieSilence = audio.EnablePreAmbushEerieSilence;
            PreAmbushSilenceSeconds = audio.PreAmbushSilenceSeconds;
            EnableNightStalkerSpatialAudio = audio.EnableNightStalkerSpatialAudio;
            EnablePeacefulAmbientSoundscape = audio.EnablePeacefulAmbientSoundscape;
            RadioVoiceStyle = audio.RadioVoiceStyle;
            RadioCalloutCooldownSeconds = audio.RadioCalloutCooldownSeconds;
            AddRadioSquelchFilter = audio.AddRadioSquelchFilter;
            CompanionMusicVolumePercent = audio.CompanionMusicVolumePercent;
            CompanionCommsVolumePercent = audio.CompanionCommsVolumePercent;
            CustomMusicFolderPath = audio.CustomMusicFolderPath ?? string.Empty;
            CustomCommsFolderPath = audio.CustomCommsFolderPath ?? string.Empty;
        });

        ConfigureAudioService();
    }

    public AlliesAndCampaignSettings BuildCampaignSettings() =>
        new()
        {
            Wingman = new WingmanSettings
            {
                Enabled = WingmanEnabled,
                GenderMode = WingmanGender,
                Callsign = string.IsNullOrWhiteSpace(WingmanCallsign) ? "Valkyrie-1" : WingmanCallsign.Trim(),
                Order = WingmanOrder,
                HealthMultiplier = WingmanHealthMultiplier.ToStatSetting(),
                AccuracyMultiplier = WingmanAccuracyMultiplier.ToStatSetting(),
                AutoBoardPlayerVehicle = AutoBoardPlayerVehicle,
                EnableLastStandPlayerRevive = EnableLastStandPlayerRevive,
                EnableTalkativeComms = EnableTalkativeComms,
                RespawnCooldownSeconds = WingmanRespawnCooldownSeconds.ToStatSetting()
            },
            Nemesis = new NemesisSystemSettings
            {
                Enabled = NemesisEnabled,
                AutoAmbushReturningNemesis = AutoAmbushReturningNemesis,
                RetreatHealthThresholdPercent = Math.Clamp(RetreatHealthThresholdPercent, 5.0, 50.0),
                LegendaryLootMultiplier = LegendaryLootMultiplier.ToStatSetting(),
                EnableRequisitionSupport = EnableRequisitionSupport,
                AllowJetpackNemesis = AllowJetpackNemesis
            }
        };

    public BaseSiegeEscalationSettings BuildBaseEscalationSettings() =>
        new()
        {
            Enabled = BaseEscalationEnabled,
            ScaleByBlockFootprint = ScaleByBlockFootprint,
            ScaleByPowerOutput = ScaleByPowerOutput,
            ScaleByActiveTurrets = ScaleByActiveTurrets,
            EnablePreSiegeReconScout = EnablePreSiegeReconScout,
            EnableArtilleryBombardmentAtHighTier = EnableArtilleryBombardmentAtHighTier,
            EnableJumpPackRoofFlankers = EnableJumpPackRoofFlankers,
            UseNativeJetpackRoofFlankers = UseNativeJetpackRoofFlankers,
            EnablePowerBlackoutSaboteurs = EnablePowerBlackoutSaboteurs
        };

    public NightStealthSettings BuildNightStealthSettings() =>
        new()
        {
            EnableNightDarknessAmbush = EnableNightDarknessAmbush,
            NightAmbushHoldFireMeters = NightAmbushHoldFireMeters.ToStatSetting(),
            NightStalkSpeedMultiplier = NightStalkSpeedMultiplier.ToStatSetting(),
            NightCrouchStalking = NightCrouchStalking,
            EnableFlashlightConeOutposts = EnableFlashlightConeOutposts,
            GuardFlashlightConeDegrees = GuardFlashlightConeDegrees.ToStatSetting(),
            GuardFlashlightRangeMeters = GuardFlashlightRangeMeters.ToStatSetting(),
            PlayerLightsOnDetectionMeters = PlayerLightsOnDetectionMeters.ToStatSetting(),
            EnableTacticalSuitNightVision = EnableTacticalSuitNightVision,
            CoverDoctrine = CoverDoctrine
        };

    public TacticalAudioSettings BuildAudioSettings() =>
        new()
        {
            MusicMode = MusicMode,
            EnableEnhancedNpcVoiceBarks = EnableEnhancedNpcVoiceBarks,
            EnableCompanionRadioComms = EnableCompanionRadioComms,
            EnableWindowsTtsRadioAnnouncer = EnableWindowsTtsRadioAnnouncer,
            EnableInGameComputerSuitVocals = EnableInGameComputerSuitVocals,
            EnableOrdnanceInboundWarnings = EnableOrdnanceInboundWarnings,
            EnableSwatWingmanComms = EnableSwatWingmanComms,
            EnablePreAmbushEerieSilence = EnablePreAmbushEerieSilence,
            PreAmbushSilenceSeconds = Math.Clamp(PreAmbushSilenceSeconds, 2.0, 15.0),
            EnableNightStalkerSpatialAudio = EnableNightStalkerSpatialAudio,
            EnablePeacefulAmbientSoundscape = EnablePeacefulAmbientSoundscape,
            RadioVoiceStyle = RadioVoiceStyle,
            RadioCalloutCooldownSeconds = Math.Clamp(RadioCalloutCooldownSeconds, 1.5, 30.0),
            AddRadioSquelchFilter = AddRadioSquelchFilter,
            CompanionMusicVolumePercent = Math.Clamp(CompanionMusicVolumePercent, 0.0, 100.0),
            CompanionCommsVolumePercent = Math.Clamp(CompanionCommsVolumePercent, 0.0, 100.0),
            CustomMusicFolderPath = string.IsNullOrWhiteSpace(CustomMusicFolderPath) ? null : CustomMusicFolderPath.Trim(),
            CustomCommsFolderPath = string.IsNullOrWhiteSpace(CustomCommsFolderPath) ? null : CustomCommsFolderPath.Trim()
        };

    private void ConfigureAudioService()
    {
        var audio = BuildAudioSettings();
        _tacticalAudioService.Configure(audio);
        AudioDeckStatusText = _tacticalAudioService.CurrentPlaybackState;
    }
}
