namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Keen.Game2.Client.GameSystems.ItemKnowledge;
using Keen.Game2.Client.UI.HUD.Notification;
using Keen.Game2.Client.UI.HUD.Notifications.Fanfare;
using Keen.Game2.Client.UI.InGame;
using Keen.Game2.Client.WorldObjects.Weather;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.AI.NPC;
using Keen.Game2.Simulation.GameSystems.Explosions;
using Keen.Game2.Simulation.GameSystems.FloatingObjects;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.GameSystems.Weather;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.AI.Perception;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Client.Effects.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Utils;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Contracts.Serialization;
using SE2CombatDirector.Contracts.Threat;
using SE2CombatDirector.Contracts.Validation;
using SE2CombatDirectorBridge.UI;

/// <summary>
/// Central Phase 2/3 game-thread orchestrator coordinating standalone profile persistence
/// (<c>%LocalAppData%\SE2 Combat Director\active-profile.json</c>), strict <c>P0-12</c> patch ordering
/// (<see cref="PlayerDefinitionPatcher"/> -&gt; <see cref="NpcDefinitionPatcher"/> -&gt; <see cref="LootDropPatcher"/>),
/// Phase 3 combat directors (<see cref="WaveDirector"/>, <see cref="AmbushDirector"/>,
/// <see cref="ParatrooperController"/>, <see cref="BossController"/>, <see cref="SmokeAndWeatherDirector"/>,
/// <see cref="GrenadeSupport"/>), definition-set reload survival, session unload cleanup, telemetry, and full vanilla reset.
/// </summary>
internal sealed class CombatDirectorCoordinator : IInGameMenuController
{
    private static readonly TimeSpan RuntimeTickInterval = TimeSpan.FromMilliseconds(500);
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly string PluginVersionString = ResolvePluginVersion();
    private static readonly string CanonicalVanillaProfileJson = SerializeCanonicalProfile(BuiltInCombatPresets.VanillaStandard);
    private const long MaxStandaloneProfileFileBytes = 1024 * 1024;

    private readonly VanillaDefinitionSnapshotStore _snapshots;
    private readonly VirtualEffectiveHpController _virtualHp;
    private readonly PlayerDefinitionPatcher _playerPatcher;
    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly LootDropPatcher _lootPatcher;
    private readonly SmokeAndWeatherDirector _smokeAndWeatherDirector;
    private readonly GrenadeSupport _grenadeSupport;
    private readonly WaveDirector _waveDirector;
    private readonly AmbushDirector _ambushDirector;
    private readonly ParatrooperController _paratrooperController;
    private readonly BossController _bossController;
    private readonly SupplyDropController _supplyDropController;
    private readonly ProceduralEncounterGridFactory _gridFactory;
    private readonly GridCaptureController _gridCaptureController;
    private readonly WorldOperationsDirector _worldOperationsDirector;
    private readonly BaseEscalationAndSabotageDirector _baseEscalationDirector;
    private readonly NightStealthAndCoverController _nightStealthController;
    private readonly NemesisAndRequisitionController _nemesisController;
    private readonly WingmanCompanionController _wingmanController;
    private readonly CombatAudioAndVoiceController _audioController;
    private readonly WarDemoDirector _warDemoDirector;
    private readonly PlayerLoadoutProvisioner _loadoutProvisioner;
    private readonly StandaloneHotkeyController _hotkeyController;
    private readonly StandaloneAnnouncerVoiceController _standaloneAnnouncer;
    private readonly Func<Action, TimeSpan, bool> _tryEnqueueDelayed;
    private readonly Random _rng = new();
    private InGameTacticalMenuView? _inGameMenuView;
    private InGameUiHost? _inGameUiHost;

    private DateTime _lastExternalTelemetryPollUtc = DateTime.MinValue;

    private const double WorldReadySettleDurationSeconds = 2.5;
    private const string CreativeModeBlockedMessage =
        "Combat Director is blocked in Creative worlds. Enable 'Allow Combat Director in Creative worlds' under Squads & Modes -> Safety Guardrails (or load a Survival world) to activate.";

    private volatile CombatDirectorProfile _activeProfile = BuiltInCombatPresets.VanillaStandard;
    private bool _isSessionActivated;
    private bool _isCreativeModeActive;
    private bool _isBlockedByCreativeMode;
    private bool _loggedCreativeBlockForSession;
    private bool _hasPendingApply;
    private bool _runtimeTickScheduled;
    private Keen.Game2.Simulation.RuntimeSystems.CoreScenes.GameCoreScene? _subscribedCoreScene;
    private Entity? _subscribedGameClientEntity;
    private Session? _lastServerSession;
    private Session? _autoGrantedLoadoutServerSession;
    private Session? _autoDeployedStartupSupportSession;
    private Session? _cleanSlateAppliedServerSession;
    private Session? _suppressedItemDiscoveryClientSession;
    private CombatDirectorProfile? _preWarDemoProfile;
    private bool _wasSessionActivatedBeforeWarDemo;
    private bool _profileCarriedFromPreviousWorld;
    private DateTime _worldLoadAmbushGraceUntilUtc = DateTime.MinValue;
    private DateTime? _worldReadyCandidateSinceUtc;
    private bool _isWorldFullyReady;
    private bool _isWorldLoading;
    private string _worldReadinessStatus = "Main Menu";
    private bool _lastPlayerPilotingGrid;
    private bool _disposed;

    public CombatDirectorCoordinator(Func<Action, TimeSpan, bool> tryEnqueueDelayed)
    {
        _tryEnqueueDelayed = tryEnqueueDelayed ?? throw new ArgumentNullException(nameof(tryEnqueueDelayed));
        _snapshots = new VanillaDefinitionSnapshotStore();
        _virtualHp = new VirtualEffectiveHpController(tryEnqueueDelayed);
        _playerPatcher = new PlayerDefinitionPatcher(_snapshots, _virtualHp);
        _npcPatcher = new NpcDefinitionPatcher(_snapshots, _virtualHp, tryEnqueueDelayed);
        _lootPatcher = new LootDropPatcher(_snapshots);
        _smokeAndWeatherDirector = new SmokeAndWeatherDirector(_snapshots, _npcPatcher, tryEnqueueDelayed);
        _grenadeSupport = new GrenadeSupport(_snapshots, _npcPatcher, _smokeAndWeatherDirector, tryEnqueueDelayed);
        _waveDirector = new WaveDirector(_npcPatcher, _smokeAndWeatherDirector);
        _ambushDirector = new AmbushDirector(_npcPatcher);
        _paratrooperController = new ParatrooperController(_npcPatcher, _smokeAndWeatherDirector, tryEnqueueDelayed);
        _bossController = new BossController(_snapshots, _virtualHp, _npcPatcher);
        _gridFactory = new ProceduralEncounterGridFactory();
        _supplyDropController = new SupplyDropController(_npcPatcher, _smokeAndWeatherDirector, _virtualHp, _gridFactory, tryEnqueueDelayed);
        _gridCaptureController = new GridCaptureController(_gridFactory);
        _worldOperationsDirector = new WorldOperationsDirector(_snapshots, _gridFactory, _gridCaptureController, _npcPatcher, _smokeAndWeatherDirector, _virtualHp, tryEnqueueDelayed);
        _baseEscalationDirector = new BaseEscalationAndSabotageDirector(_npcPatcher, _smokeAndWeatherDirector, _worldOperationsDirector, tryEnqueueDelayed);
        _nightStealthController = new NightStealthAndCoverController(_npcPatcher);
        _nemesisController = new NemesisAndRequisitionController(_virtualHp, _npcPatcher, _smokeAndWeatherDirector, tryEnqueueDelayed);
        _wingmanController = new WingmanCompanionController(_virtualHp, _npcPatcher, _smokeAndWeatherDirector, tryEnqueueDelayed);
        _audioController = new CombatAudioAndVoiceController(_snapshots);
        _loadoutProvisioner = new PlayerLoadoutProvisioner();
        _warDemoDirector = new WarDemoDirector(
            _npcPatcher,
            _smokeAndWeatherDirector,
            _grenadeSupport,
            _waveDirector,
            _paratrooperController,
            _supplyDropController,
            _bossController,
            _wingmanController);
        // Never instantiate Avalonia or VRage.UI types during plugin startup (before UIEngineComponent
        // initializes AvaloniaApp); _inGameMenuView and _inGameUiHost are created lazily on first F3 press.
        _hotkeyController = new StandaloneHotkeyController(
            tryEnqueueDelayed,
            isWorldReady: () => _isWorldFullyReady,
            onToggleMenu: ToggleInGameMenuFromHotkeyOnGameThread,
            onToggleWarDemo: ToggleWarDemoFromHotkeyOnGameThread,
            onCycleNextPreset: CycleNextPresetFromHotkeyOnGameThread,
            onToggleWingman: ToggleWingmanFromHotkeyOnGameThread,
            onResetToVanilla: ResetToVanillaFromHotkeyOnGameThread);
        _standaloneAnnouncer = new StandaloneAnnouncerVoiceController();
        _audioController.CuePublished += OnAudioCuePublished;

        _gridCaptureController.GridCapturedByPlayer += (name, _) =>
        {
            _nemesisController.AwardRequisition(40, $"Captured {name}");
            _audioController.PublishCue("GridCaptured");
        };
        _worldOperationsDirector.RequisitionEarned += (pts, reason) => _nemesisController.AwardRequisition(pts, reason);
        _worldOperationsDirector.TacticalCueRaised += cue => _audioController.PublishCue(cue, isPilotingGrid: _lastPlayerPilotingGrid);
        _worldOperationsDirector.VipPromotedToWingman += vip => _wingmanController.PromoteRescuedVip(vip);
        _audioController.AllClearReached += () =>
        {
            var activeServer = Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene())
                               ?? _lastServerSession;
            _worldOperationsDirector.OnSectorAllClear(activeServer);
        };
        _baseEscalationDirector.EscalationCueRaised += cue => _audioController.PublishCue(cue, isPilotingGrid: _lastPlayerPilotingGrid);
        _nightStealthController.AmbushCueRaised += cue => _audioController.PublishCue(cue, isPilotingGrid: _lastPlayerPilotingGrid);
        _nemesisController.NemesisCueRaised += cue => _audioController.PublishCue(cue, isPilotingGrid: _lastPlayerPilotingGrid);
        _wingmanController.WingmanTacticalCueRaised += (cue, persona, pan) => _audioController.PublishCue(cue, preferredPersona: persona, stereoPan: pan, isPilotingGrid: _lastPlayerPilotingGrid);
        _wingmanController.WingmanSpatialBarkRequested += wt => _audioController.PlaySpatialWingmanCombatBark(wt, _rng);
        _wingmanController.WingmanDeployedForLoadout += (srvSession, playerCtx) =>
        {
            if (_activeProfile.Player.Loadout.GrantOnWingmanSpawn && !_warDemoDirector.IsActive)
            {
                _loadoutProvisioner.ProvisionLoadout(srvSession, playerCtx, _activeProfile.Player.Loadout, "WingmanSpawn");
            }
        };
        _warDemoDirector.DemoCueRaised += (cue, persona, spokenText) =>
            _audioController.PublishCue(
                cue,
                preferredPersona: persona,
                customSpokenText: spokenText,
                isPilotingGrid: _lastPlayerPilotingGrid,
                bypassCrossCueCooldown: true);
        _warDemoDirector.DemoSequenceCompleted += RestoreProfileAfterWarDemoOnGameThread;
        _grenadeSupport.GrenadeCueRaised += cue => _audioController.PublishCue(cue, isPilotingGrid: _lastPlayerPilotingGrid);
        _grenadeSupport.SpatialGrenadeBarkRequested += (wt, isFlash) => _audioController.PlaySpatialGrenadeOrFlashBark(wt, isFlash, _rng);
        _grenadeSupport.SpatialExplosionAudioRequested += (wt, onSurface) => _audioController.PlaySpatialExplosionAudio(wt, onSurface, _rng);
        _bossController.BossCueRaised += cue =>
        {
            if (!_warDemoDirector.IsActive)
            {
                _audioController.PublishCue(cue, isPilotingGrid: _lastPlayerPilotingGrid);
            }
        };
        _waveDirector.WaveCueRaised += cue =>
        {
            if (!_warDemoDirector.IsActive)
            {
                _audioController.PublishCue(cue, isPilotingGrid: _lastPlayerPilotingGrid);
            }
        };
        _ambushDirector.AmbushCueRaised += cue => _audioController.PublishCue(cue, isPilotingGrid: _lastPlayerPilotingGrid);
        _paratrooperController.ParatrooperCueRaised += cue =>
        {
            if (!_warDemoDirector.IsActive)
            {
                _audioController.PublishCue(cue, isPilotingGrid: _lastPlayerPilotingGrid);
            }
        };
        _npcPatcher.TacticalCueRaised += cue =>
        {
            if (!_warDemoDirector.IsActive)
            {
                _audioController.PublishCue(cue, isPilotingGrid: _lastPlayerPilotingGrid);
            }
        };
        _npcPatcher.SpatialJetpackSfxRequested += (wt, idx) => _audioController.PlaySpatialJetpackAudio(wt, idx);

        _npcPatcher.PluginNpcsCleared += OnPluginNpcsCleared;
    }

    public static string GetActiveProfilePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(
            localAppData,
            BridgeProtocolConstants.AppDataFolderName,
            BridgeProtocolConstants.ActiveProfileFileName);
    }

    public static string GetPresetsDirectoryPath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(
            localAppData,
            BridgeProtocolConstants.AppDataFolderName,
            "presets");
    }

    /// <summary>
    /// Initializes the coordinator for both standalone SE2 Plugin Loader play and desktop companion control:
    /// seeds built-in JSON presets under <c>%LocalAppData%\SE2 Combat Director\presets\</c>, loads
    /// <c>active-profile.json</c> if set to a non-vanilla profile (otherwise remains in dormant Vanilla Standby
    /// so multi-plugin co-launches stay non-intrusive), and enables native in-game hotkeys (<c>Ctrl+Alt+F8..F12</c>).
    /// </summary>
    public void Initialize()
    {
        _activeProfile = BuiltInCombatPresets.VanillaStandard;
        _isSessionActivated = false;
        _isCreativeModeActive = false;
        _isBlockedByCreativeMode = false;
        _loggedCreativeBlockForSession = false;
        _hasPendingApply = false;

        EnsureStandalonePresetsSeeded();
        TryLoadStandaloneActiveProfileOnStartup();

        if (_isSessionActivated)
        {
            BridgeDiagnosticsLogger.Info(
                "Coordinator",
                $"Loaded standalone active-profile.json ('{_activeProfile.ProfileName}') — armed to apply automatically once a Survival world finishes loading.");
        }
        else
        {
            BridgeDiagnosticsLogger.Info(
                "Coordinator",
                "Initialized in Vanilla Standby mode — use F3 (In-Game Menu), Ctrl+Alt+F8 (WAR DEMO), Ctrl+Alt+F9 (Cycle Preset), Ctrl+Alt+F10 (Valkyrie-1), Ctrl+Alt+F12 (Reset), edit active-profile.json, or connect the Control Panel.");
        }

        EnsureRuntimeLoopScheduled();
        _hotkeyController.Start();
    }

    public BridgeHealthResponse BuildHealthResponse(int port, string? appDataPath, bool gameReady)
    {
        // B-06: Never call Singleton<DefinitionManager>.Instance off VRageCore.UpdateQueue; read the game-thread cached flag.
        return new BridgeHealthResponse
        {
            Status = "ok",
            Plugin = "SE2CombatDirectorBridge",
            Phase = "Phase3Directors",
            Version = PluginVersionString,
            GameReady = gameReady,
            Port = port,
            AppDataPath = appDataPath,
            LogPath = BridgeDiagnosticsLogger.CurrentLogPath,
            Capabilities = new BridgeCapabilitiesDto
            {
                ProfileSync = true,
                Telemetry = true,
                Actions = true,
                NativeKeenGrenadesDetected = _grenadeSupport.NativeKeenGrenadesDetected,
                NpcFragSubstituteSupported = BridgeProtocolConstants.IsNpcFragSubstituteSupported
            }
        };
    }

    public BridgeProfileStateResponse GetProfileState()
    {
        var current = _activeProfile;
        var threat = ThreatRatingCalculator.Evaluate(current);
        return new BridgeProfileStateResponse
        {
            Ok = true,
            Profile = current,
            ThreatScore = threat.Score,
            ThreatCodename = threat.Codename
        };
    }

    public BridgeOperationResponse ApplyProfileOnGameThread(CombatDirectorProfile requestedProfile, bool persistToDisk)
    {
        ArgumentNullException.ThrowIfNull(requestedProfile);
        var sanitized = CombatProfileSanitizer.Sanitize(requestedProfile);
        var warnings = new List<string>();

        if (persistToDisk)
        {
            try
            {
                SaveActiveProfileToDisk(sanitized);
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not persist active-profile.json: {ex.Message}");
                BridgeDiagnosticsLogger.Warn("Coordinator", "Failed persisting active-profile.json.", ex);
            }
        }

        _activeProfile = sanitized;
        _profileCarriedFromPreviousWorld = false;
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        EnsureScenePreUnloadHooksRegistered(coreScene);
        var clientSession = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
        var serverSession = Se2WorldContextScanner.TryGetActiveServerSession(coreScene);
        var player = Se2WorldContextScanner.ResolvePlayerContext(coreScene, clientSession, serverSession);
        var dm = Singleton<DefinitionManager>.Instance;
        var worldReady = UpdateAndEvaluateWorldReadiness(coreScene, clientSession, serverSession, player, dm);
        var isCreativeMode = worldReady && Se2WorldContextScanner.IsCreativeModeActive(serverSession, player);
        _isCreativeModeActive = isCreativeMode;

        if (worldReady && isCreativeMode && !sanitized.Safety.AllowInCreativeWorlds)
        {
            PauseForCreativeModeOnGameThread(serverSession, clientSession);
            _isSessionActivated = false;
            _hasPendingApply = false;
            _isBlockedByCreativeMode = true;
            return new BridgeOperationResponse
            {
                Ok = false,
                Message = CreativeModeBlockedMessage,
                Error = CreativeModeBlockedMessage,
                MutatedFieldsSnapshotted = _snapshots.Count,
                Warnings = warnings
            };
        }

        _isSessionActivated = true;
        _isBlockedByCreativeMode = false;
        _loggedCreativeBlockForSession = false;

        if (!worldReady || dm is null)
        {
            _hasPendingApply = true;
            EnsureRuntimeLoopScheduled();
            var waitMsg = _isWorldLoading
                ? $"Stored profile '{sanitized.ProfileName}'; world is still loading ({_worldReadinessStatus}) — will apply automatically once ready."
                : $"Stored profile '{sanitized.ProfileName}'; will apply automatically once a Survival world (or Creative world if enabled) finishes loading.";
            return new BridgeOperationResponse
            {
                Ok = true,
                Message = waitMsg,
                MutatedFieldsSnapshotted = _snapshots.Count,
                Warnings = warnings
            };
        }

        var prevRestore = RestorePreviousMutationsInternal(serverSession, clientSession, fullResetDirectors: false);
        if (prevRestore.FailedRestores.Count > 0)
        {
            foreach (var fail in prevRestore.FailedRestores)
            {
                warnings.Add($"Pre-apply restore warning: {fail}");
            }
        }

        // Strict P0-12 ordering invariant: PlayerDefinitionPatcher (Sniper Rifle) MUST run before NpcDefinitionPatcher.
        SuppressVanillaItemDiscoveryFanfare(clientSession, dm);
        _playerPatcher.Apply(sanitized, serverSession, player, _rng, warnings);
        _npcPatcher.Apply(sanitized, serverSession, player, _playerPatcher.AppliedSharedMoveSpeedScale, _rng, warnings);
        _lootPatcher.Apply(sanitized, serverSession, _rng, warnings);
        _smokeAndWeatherDirector.Apply(sanitized.SmokeAndWeather, serverSession, clientSession, player, _rng);
        _grenadeSupport.Apply(sanitized.Grenades, dm);
        _waveDirector.Apply(sanitized.Modes.Waves, _rng);
        _ambushDirector.Apply(sanitized.Modes.Ambush, _rng);
        _paratrooperController.Apply(sanitized.Modes.Paratroopers);
        _bossController.Apply(sanitized.Modes.Boss, _rng);
        _supplyDropController.Apply(sanitized.Modes.SupplyDrops, _rng);
        _gridCaptureController.Apply(sanitized.Operations.GridCapture);
        _worldOperationsDirector.Apply(sanitized.Operations, _rng, sanitized.Loot);
        _baseEscalationDirector.Apply(sanitized.Operations.BaseEscalation);
        _nightStealthController.Apply(sanitized.Operations.NightStealth);
        _nemesisController.Apply(sanitized.Campaign.Nemesis);
        _wingmanController.Apply(sanitized.Campaign.Wingman, serverSession, clientSession, player, _rng);
        _audioController.Apply(sanitized.Audio);

        _lastServerSession = serverSession is { IsUnloading: false } ? serverSession : null;
        _hasPendingApply = false;
        EnsureRuntimeLoopScheduled();

        var threat = ThreatRatingCalculator.Evaluate(sanitized);
        BridgeDiagnosticsLogger.Info(
            "Coordinator",
            $"Applied profile '{sanitized.ProfileName}' (Threat {threat.Score}/100 {threat.Codename}, snapshotted={_snapshots.Count}, inWorld={_lastServerSession is not null}).");

        return new BridgeOperationResponse
        {
            Ok = true,
            Message = $"Applied '{sanitized.ProfileName}' (Threat {threat.Score}/100 - {threat.Codename}).",
            RestoredFields = prevRestore.RestoredFields,
            MutatedFieldsSnapshotted = _snapshots.Count,
            Warnings = warnings
        };
    }

    public BridgeOperationResponse ResetAllOnGameThread(bool clearActiveProfileToVanilla)
    {
        var serverSession = Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());
        var clientSession = Se2WorldContextScanner.TryGetActiveClientSession(Se2WorldContextScanner.TryResolveGameCoreScene());
        var despawnedNpcs = _npcPatcher.DespawnPluginNpcs(serverSession);
        var removedSmoke = _smokeAndWeatherDirector.Reset(serverSession);
        var restore = RestorePreviousMutationsInternal(serverSession, clientSession, fullResetDirectors: true);
        _isSessionActivated = false;
        _isBlockedByCreativeMode = false;
        _loggedCreativeBlockForSession = false;
        _hasPendingApply = false;

        if (clearActiveProfileToVanilla)
        {
            _suppressedItemDiscoveryClientSession = null;
            _preWarDemoProfile = null;
            _wasSessionActivatedBeforeWarDemo = false;
            _profileCarriedFromPreviousWorld = false;
            _activeProfile = BuiltInCombatPresets.VanillaStandard;
            _npcPatcher.ResetProfileToVanilla();
            try
            {
                SaveActiveProfileToDisk(_activeProfile);
            }
            catch (Exception ex)
            {
                BridgeDiagnosticsLogger.Warn("Coordinator", "Could not overwrite active-profile.json with Vanilla Standard on reset.", ex);
            }
        }

        return new BridgeOperationResponse
        {
            Ok = restore.FailedRestores.Count == 0,
            Message = clearActiveProfileToVanilla
                ? "Reset active profile and restored all vanilla SE2 definitions."
                : "Restored all vanilla SE2 definitions.",
            RestoredFields = restore.RestoredFields,
            DespawnedNpcs = despawnedNpcs,
            RemovedSmoke = removedSmoke,
            MutatedFieldsSnapshotted = _snapshots.Count,
            FailedRestores = restore.FailedRestores
        };
    }

    public BridgeActionResponse? TryHandleActionOnGameThread(string actionName, JsonElement? parameters)
    {
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        EnsureScenePreUnloadHooksRegistered(coreScene);
        var client = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
        var server = Se2WorldContextScanner.TryGetActiveServerSession(coreScene);
        var player = Se2WorldContextScanner.ResolvePlayerContext(coreScene, client, server);
        var dm = Singleton<DefinitionManager>.Instance;
        var worldReady = UpdateAndEvaluateWorldReadiness(coreScene, client, server, player, dm);
        var isCreativeMode = worldReady && Se2WorldContextScanner.IsCreativeModeActive(server, player);
        _isCreativeModeActive = isCreativeMode;

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.StopWarDemo, StringComparison.OrdinalIgnoreCase) &&
            !_warDemoDirector.IsActive)
        {
            return new BridgeActionResponse
            {
                Ok = true,
                Action = actionName,
                Message = "No active WAR DEMO sequence running."
            };
        }

        if (!worldReady)
        {
            var notReadyMsg = _isWorldLoading
                ? $"Space Engineers 2 is still loading and stabilizing the world ({_worldReadinessStatus}). Wait a few seconds until 'Connected · In World' turns green."
                : "Load into a Space Engineers 2 world first before running live Combat Director actions.";
            return new BridgeActionResponse
            {
                Ok = false,
                Action = actionName,
                Message = notReadyMsg,
                Error = notReadyMsg
            };
        }

        // Cleanup / stop actions are always permitted without activating a dormant session or triggering Creative blocks.
        if (string.Equals(actionName, BridgeProtocolConstants.Actions.ClearPluginNpcs, StringComparison.OrdinalIgnoreCase))
        {
            var count = _npcPatcher.DespawnPluginNpcs(server);
            return new BridgeActionResponse
            {
                Ok = true,
                Action = actionName,
                Message = $"Cleared {count} plugin-spawned NPC(s)."
            };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.ClearWeather, StringComparison.OrdinalIgnoreCase))
        {
            var cleared = _smokeAndWeatherDirector.ClearWeather(server);
            var removedSmoke = Se2DefinitionHelper.TryReadBool(parameters, "clearSmoke") == true
                ? _smokeAndWeatherDirector.RemoveAllSmokeAndEffects(server)
                : 0;
            return new BridgeActionResponse
            {
                Ok = true,
                Action = actionName,
                Message = removedSmoke > 0
                    ? $"Cleared weather ({cleared} planet(s)) and {removedSmoke} smoke/effect(s)."
                    : $"Cleared weather directives across {cleared} planet component(s)."
            };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.CancelEvacuation, StringComparison.OrdinalIgnoreCase))
        {
            var (ok, message) = _worldOperationsDirector.CancelEvacuationNow();
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.DespawnWingman, StringComparison.OrdinalIgnoreCase))
        {
            var (ok, message) = _wingmanController.DespawnWingmenNow(server);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.ResetNemesisRoster, StringComparison.OrdinalIgnoreCase))
        {
            var (ok, message) = _nemesisController.ResetRosterNow(server);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.StopWarDemo, StringComparison.OrdinalIgnoreCase))
        {
            var (ok, message) = _warDemoDirector.Stop(server);
            RestoreProfileAfterWarDemoOnGameThread(server);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.ClearEncounters, StringComparison.OrdinalIgnoreCase))
        {
            _gridCaptureController.Reset(server);
            _worldOperationsDirector.Reset(server);
            _baseEscalationDirector.Reset(server);
            return new BridgeActionResponse
            {
                Ok = true,
                Action = actionName,
                Message = "Cleared all unclaimed plugin encounter grids and active world objectives."
            };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.ClearAllPrevious, StringComparison.OrdinalIgnoreCase))
        {
            var (ok, message) = ClearAllPreviousOnGameThread(server, client, player, isWorldLoadAutoSweep: false);
            return new BridgeActionResponse
            {
                Ok = ok,
                Action = actionName,
                Message = message,
                Error = ok ? null : message
            };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.StartWarDemo, StringComparison.OrdinalIgnoreCase))
        {
            if (server is null || server.IsUnloading || !player.PlayerPosition.HasValue)
            {
                const string msg = "Load into a Space Engineers 2 world first before starting WAR DEMO.";
                return new BridgeActionResponse { Ok = false, Action = actionName, Message = msg, Error = msg };
            }

            CombatDirectorProfile? requestedDemoProfile = null;
            var countdown = 15;
            if (parameters is { ValueKind: JsonValueKind.Object } root)
            {
                if (root.TryGetProperty("profile", out var profProp) && profProp.ValueKind == JsonValueKind.Object)
                {
                    try
                    {
                        requestedDemoProfile = JsonSerializer.Deserialize<CombatDirectorProfile>(profProp.GetRawText(), CombatJsonOptions.Default);
                    }
                    catch
                    {
                        requestedDemoProfile = null;
                    }
                }

                if (root.TryGetProperty("countdownSeconds", out var cdProp) && cdProp.TryGetInt32(out var parsedCd))
                {
                    countdown = parsedCd;
                }
            }

            var allowCreativeForDemo = requestedDemoProfile?.Safety.AllowInCreativeWorlds
                                       ?? _activeProfile.Safety.AllowInCreativeWorlds;
            if (isCreativeMode && !allowCreativeForDemo)
            {
                _isBlockedByCreativeMode = true;
                return new BridgeActionResponse
                {
                    Ok = false,
                    Action = actionName,
                    Message = CreativeModeBlockedMessage,
                    Error = CreativeModeBlockedMessage
                };
            }

            // Snapshot the pre-demo profile (unless we are restarting WAR DEMO while already inside WAR DEMO)
            // so stopping or completing WAR DEMO cleanly restores the player's previous preset & health tier.
            if (!_warDemoDirector.IsActive &&
                !string.Equals(_activeProfile.PresetId, BuiltInCombatPresets.WarDemoId, StringComparison.OrdinalIgnoreCase))
            {
                _preWarDemoProfile = _activeProfile;
                _wasSessionActivatedBeforeWarDemo = _isSessionActivated;
            }

            var sourceForPreservedSettings = _preWarDemoProfile ?? _activeProfile;
            var baseDemoProfile = requestedDemoProfile ?? BuiltInCombatPresets.CreateWarDemoProfile();
            if (requestedDemoProfile is null)
            {
                // Preserve the user's chosen Health/Armor/Regen tier, 360-degree explosion interval, and Safety preferences when launching War Demo.
                baseDemoProfile = baseDemoProfile with
                {
                    Player = baseDemoProfile.Player with
                    {
                        MaxHealth = sourceForPreservedSettings.Player.MaxHealth,
                        DamageTakenMultiplier = sourceForPreservedSettings.Player.DamageTakenMultiplier,
                        HealthRegenPerSecond = sourceForPreservedSettings.Player.HealthRegenPerSecond
                    },
                    Grenades = baseDemoProfile.Grenades with
                    {
                        SurroundExplosionTestIntervalSeconds = sourceForPreservedSettings.Grenades.SurroundExplosionTestIntervalSeconds
                    },
                    Safety = baseDemoProfile.Safety with
                    {
                        AllowInCreativeWorlds = allowCreativeForDemo,
                        AutoClearPreviousOnWorldLoad = sourceForPreservedSettings.Safety.AutoClearPreviousOnWorldLoad,
                        AutoDeploySupportOnWorldStart = sourceForPreservedSettings.Safety.AutoDeploySupportOnWorldStart
                    }
                };
            }

            var demoProfile = CombatProfileSanitizer.Sanitize(baseDemoProfile);
            _warDemoDirector.Reset();
            _grenadeSupport.StopSurroundExplosionTest();
            _npcPatcher.DespawnPluginNpcs(server);
            _gridCaptureController.Reset(server);
            _worldOperationsDirector.Reset(server);
            _baseEscalationDirector.Reset(server);
            _smokeAndWeatherDirector.ClearWeather(server);
            _smokeAndWeatherDirector.RemoveAllSmokeAndEffects(server);

            var applied = ApplyProfileOnGameThread(demoProfile, persistToDisk: false);
            if (!applied.Ok)
            {
                return new BridgeActionResponse { Ok = false, Action = actionName, Message = applied.Error, Error = applied.Error };
            }

            var (ok, message) = _warDemoDirector.Start(server, client, player, _activeProfile, countdown, _rng);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (isCreativeMode && !_activeProfile.Safety.AllowInCreativeWorlds)
        {
            _isBlockedByCreativeMode = true;
            return new BridgeActionResponse
            {
                Ok = false,
                Action = actionName,
                Message = CreativeModeBlockedMessage,
                Error = CreativeModeBlockedMessage
            };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.SpawnWave, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message, _) = _waveDirector.TriggerWaveNow(server, client, player, _activeProfile, parameters, _rng);
            return new BridgeActionResponse
            {
                Ok = ok,
                Action = actionName,
                Message = message,
                Error = ok ? null : message
            };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.SpawnParatroopers, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message, _) = _paratrooperController.SpawnParatroopersNow(server, client, player, _activeProfile, parameters, _rng);
            return new BridgeActionResponse
            {
                Ok = ok,
                Action = actionName,
                Message = message,
                Error = ok ? null : message
            };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.UnleashRambo, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message, _) = _bossController.UnleashRamboNow(server, player, _activeProfile, parameters, _rng);
            return new BridgeActionResponse
            {
                Ok = ok,
                Action = actionName,
                Message = message,
                Error = ok ? null : message
            };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.ChaosRoll, StringComparison.OrdinalIgnoreCase))
        {
            var persist = Se2DefinitionHelper.TryReadBool(parameters, "persist") == true;
            var allowCreative = _activeProfile.Safety.AllowInCreativeWorlds;
            var rolled = BuiltInCombatPresets.RollChaosEncounter(_rng);
            rolled = rolled with
            {
                Player = rolled.Player with
                {
                    MaxHealth = _activeProfile.Player.MaxHealth,
                    DamageTakenMultiplier = _activeProfile.Player.DamageTakenMultiplier,
                    HealthRegenPerSecond = _activeProfile.Player.HealthRegenPerSecond
                },
                Safety = rolled.Safety with
                {
                    AllowInCreativeWorlds = allowCreative,
                    AutoClearPreviousOnWorldLoad = _activeProfile.Safety.AutoClearPreviousOnWorldLoad,
                    AutoDeploySupportOnWorldStart = _activeProfile.Safety.AutoDeploySupportOnWorldStart
                }
            };
            var applied = ApplyProfileOnGameThread(rolled, persistToDisk: persist);

            var bonusNote = string.Empty;
            if (applied.Ok && server is { IsUnloading: false } && player.PlayerPosition.HasValue)
            {
                if (rolled.ProfileName.Contains("Drop Ambush", StringComparison.OrdinalIgnoreCase))
                {
                    var (_, msg, _) = _paratrooperController.SpawnParatroopersNow(server, client, player, _activeProfile, null, _rng);
                    bonusNote = $" {msg}";
                }
                else if (rolled.ProfileName.Contains("Surprise Rambo", StringComparison.OrdinalIgnoreCase))
                {
                    var (_, msg, _) = _bossController.UnleashRamboNow(server, player, _activeProfile, null, _rng);
                    bonusNote = $" {msg}";
                }
                else if (rolled.Modes.Waves.Enabled)
                {
                    var (_, msg, _) = _waveDirector.TriggerWaveNow(server, client, player, _activeProfile, null, _rng);
                    bonusNote = $" {msg}";
                }
            }

            return new BridgeActionResponse
            {
                Ok = applied.Ok,
                Action = actionName,
                Message = $"Chaos Roll -> '{rolled.ProfileName}'. {applied.Message}{bonusNote}",
                Error = applied.Error
            };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.SpawnSupplyDrop, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message) = _supplyDropController.SpawnSupplyDropNow(server, client, player, _activeProfile, parameters, _rng);
            return new BridgeActionResponse
            {
                Ok = ok,
                Action = actionName,
                Message = message,
                Error = ok ? null : message
            };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.TriggerGrenadeExplosion, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message) = _grenadeSupport.TriggerGrenadeExplosionAction(server, client, player, _activeProfile, _rng);
            return new BridgeActionResponse
            {
                Ok = ok,
                Action = actionName,
                Message = message,
                Error = ok ? null : message
            };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.SurroundExplosionTest, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var minInterval = Se2DefinitionHelper.TryReadDouble(parameters, "minIntervalSeconds");
            var maxInterval = Se2DefinitionHelper.TryReadDouble(parameters, "maxIntervalSeconds");
            var (ok, message) = _grenadeSupport.TriggerSurroundExplosionTestAction(server, client, player, _rng, minInterval, maxInterval);
            return new BridgeActionResponse
            {
                Ok = ok,
                Action = actionName,
                Message = message,
                Error = ok ? null : message
            };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.Flashbang, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var blinded = _grenadeSupport.TriggerFlashbangAction(server, client, player, _rng);
            return new BridgeActionResponse
            {
                Ok = true,
                Action = actionName,
                Message = $"Detonated flashbang substitute; disoriented {blinded} hostile NPC(s)."
            };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.SpawnExpeditionDrop, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message) = _worldOperationsDirector.SpawnExpeditionDropNow(server, client, player, _activeProfile, _rng);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.SpawnConvoy, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message) = _worldOperationsDirector.SpawnConvoyNow(server, player, _activeProfile, parameters, _rng);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.SpawnEnemyBunker, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message) = _worldOperationsDirector.SpawnEnemyBunkerNow(server, player, _rng);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.StartEvacuation, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message) = _worldOperationsDirector.StartEvacuationNow(server, client, player, _rng, parameters);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.SpawnVipRescue, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message) = _worldOperationsDirector.SpawnVipRescueNow(server, client, player, _rng);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.SpawnLandingPod, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message) = _worldOperationsDirector.SpawnLandingPodNow(server, client, player, _rng);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.GrantPlayerLoadout, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var effectiveLoadout = PlayerLoadoutProvisioner.ResolveFromActionParameters(parameters, _activeProfile.Player.Loadout);
            var (ok, message) = _loadoutProvisioner.ProvisionLoadout(server, player, effectiveLoadout, "ManualAction");
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.SpawnWingman, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message) = _wingmanController.SpawnWingmanNow(server, client, player, _activeProfile.Campaign.Wingman, _rng);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.IssueWingmanOrder, StringComparison.OrdinalIgnoreCase))
        {
            var (ok, message) = _wingmanController.IssueOrder(parameters);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.SpawnNemesis, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message) = _nemesisController.SpawnNemesisNow(server, client, player, parameters, _rng, preferSurvivingBoss: false);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.ReloadSurvivingBoss, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message) = _nemesisController.SpawnNemesisNow(server, client, player, parameters, _rng, preferSurvivingBoss: true);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.CallRequisitionSupport, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message) = _nemesisController.CallRequisitionSupport(server, client, player, _activeProfile, _wingmanController, parameters, _rng);
            return new BridgeActionResponse { Ok = ok, Action = actionName, Message = message, Error = ok ? null : message };
        }

        if (string.Equals(actionName, BridgeProtocolConstants.Actions.ToggleNightVision, StringComparison.OrdinalIgnoreCase))
        {
            ActivateForLiveAction();
            var (ok, message, _) = _nightStealthController.ToggleNightVision(client);
            return new BridgeActionResponse
            {
                Ok = ok,
                Action = actionName,
                Message = message,
                Error = ok ? null : message
            };
        }

        return null;
    }

    public BridgeCampaignStateResponse BuildCampaignStateOnGameThread() =>
        new()
        {
            Ok = true,
            Roster = _nemesisController.CurrentRoster,
            ActiveObjectives = _worldOperationsDirector.BuildActiveObjectivesList()
        };

    public void OnBeforeDefinitionSetPoppedOnGameThread()
    {
        var server = Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene())
                     ?? _lastServerSession;
        _npcPatcher.DespawnPluginNpcs(server);
        RestorePreviousMutationsInternal(server, null, fullResetDirectors: true);
        _hasPendingApply = _isSessionActivated;
    }

    public bool OnDefinitionSetPushedOnGameThread()
    {
        EnsureRuntimeLoopScheduled();
        if (!_isSessionActivated)
        {
            _hasPendingApply = false;
            return false;
        }

        var firstInBatch = !_hasPendingApply;
        _hasPendingApply = true;
        return firstInBatch;
    }

    public CombatTelemetrySnapshot BuildTelemetryOnGameThread(int? additionalSpikeNpcs = null, int additionalSpikeSmoke = 0)
    {
        _lastExternalTelemetryPollUtc = DateTime.UtcNow;
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        EnsureScenePreUnloadHooksRegistered(coreScene);
        var clientSession = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
        var serverSession = Se2WorldContextScanner.TryGetActiveServerSession(coreScene);
        var player = Se2WorldContextScanner.ResolvePlayerContext(coreScene, clientSession, serverSession);
        var dm = Singleton<DefinitionManager>.Instance;
        var worldReady = UpdateAndEvaluateWorldReadiness(coreScene, clientSession, serverSession, player, dm);
        var isCreativeMode = worldReady && Se2WorldContextScanner.IsCreativeModeActive(serverSession, player);
        _isCreativeModeActive = isCreativeMode;
        _isBlockedByCreativeMode = isCreativeMode && !_activeProfile.Safety.AllowInCreativeWorlds;

        var spawner = worldReady ? Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(serverSession) : null;
        var perception = worldReady ? Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession) : null;
        var ownership = worldReady ? Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession) : null;
        var floatingSpawner = worldReady ? Se2WorldContextScanner.TryFindComponent<FloatingObjectSpawnerSessionComponent>(serverSession) : null;
        var explosions = worldReady ? Se2WorldContextScanner.TryFindComponent<ExplosionsServerSessionComponent>(serverSession) : null;
        var particles = worldReady ? Se2WorldContextScanner.TryFindComponent<ParticleEffectsSessionComponent>(clientSession) : null;
        var planetWeathers = worldReady ? Se2WorldContextScanner.FindAllComponents<PlanetWeatherComponent>(serverSession) : [];
        var identities = worldReady ? Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession) : null;

        var percDef = Se2DefinitionHelper.TryGetDef<PerceptionProfileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PerceptionProfile);
        var rifleProj = Se2DefinitionHelper.TryGetDef<ProjectileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ProjectileRifle);
        var rifleGun = Se2DefinitionHelper.TryGetDef<GunToolDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleGunTool);
        var renegadeTarget = Se2DefinitionHelper.TryGetDef<AITargetingDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RenegadeTargeting);

        var npcDtos = new List<ActiveNpcTelemetryDto>();
        if (worldReady && serverSession is not null)
        {
            foreach (var aiCtrl in Se2WorldContextScanner.FindAllComponents<AIControllerComponent>(serverSession))
            {
                if (aiCtrl.ControlledEntity is not { } body || !Se2DefinitionHelper.IsEntityActive(body)) continue;
                var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(body);
                var percState = perception?.GetPerceptionState(body);
                var hasVirtual = _virtualHp.TryGetState(body, out var vh, out var vMax);
                double? distance = null;
                if (player.PlayerPosition.HasValue && Se2WorldContextScanner.TryReadWorldTransform(body, out var wt))
                {
                    distance = Math.Round(Se2DefinitionHelper.DistanceBetween(player.PlayerPosition.Value, wt.Position), 2);
                }

                npcDtos.Add(new ActiveNpcTelemetryDto
                {
                    ControllerEntityId = aiCtrl.Entity is not null
                        ? Se2WorldContextScanner.TryReadEntityPackedId(aiCtrl.Entity, aiCtrl)
                        : null,
                    BodyEntityId = Se2WorldContextScanner.TryReadEntityPackedId(body, body),
                    OwnerId = ownership?.TryGetOwnerOf(body).ToString(),
                    IsHostileNpc = identities?.IsHostileNPC(body),
                    IsAlive = life?.IsAlive,
                    Health = life is not null ? Math.Round(life.Health, 2) : null,
                    MaxHealth = life is not null ? Math.Round(life.MaxHealth, 2) : null,
                    VirtualHealth = hasVirtual ? Math.Round(vh, 2) : null,
                    VirtualMaxHealth = hasVirtual ? Math.Round(vMax, 2) : null,
                    DistanceMeters = distance,
                    Alertness = percState?.Alertness.ToString(),
                    AlertnessLevel = percState is not null ? Math.Round(percState.AlertnessLevel, 3) : null,
                    TakingFire = percState?.TakingFire,
                    ProfileVisionMaxDistance = percState?.Profile?.VisionMaxDistance
                });
            }
        }

        var threat = ThreatRatingCalculator.Evaluate(_activeProfile);
        var pluginNpcs = _npcPatcher.TrackedPluginNpcCount;

        return new CombatTelemetrySnapshot
        {
            Ok = true,
            InWorld = worldReady,
            IsWorldLoading = _isWorldLoading,
            WorldReadinessStatus = _worldReadinessStatus,
            IsDirectorActive = _isSessionActivated && !_isBlockedByCreativeMode,
            IsCreativeMode = _isCreativeModeActive,
            IsBlockedByCreativeMode = _isBlockedByCreativeMode,
            HasClientSession = clientSession is not null,
            HasServerSession = serverSession is not null,
            HasDefinitionManager = dm is not null,
            Services = new BridgeServicesStatusDto
            {
                NpcSpawner = spawner is not null,
                Perception = perception is not null,
                Ownership = ownership is not null,
                FloatingObjectSpawner = floatingSpawner is not null,
                Explosions = explosions is not null,
                ParticleEffects = particles is not null,
                PlanetWeatherCount = planetWeathers.Count,
                NativeGrenadesDetected = _grenadeSupport.RefreshDetection(dm)
            },
            Player = new PlayerTelemetryDto
            {
                HasPosition = player.PlayerPosition.HasValue,
                X = player.PlayerPosition?.X,
                Y = player.PlayerPosition?.Y,
                Z = player.PlayerPosition?.Z,
                LocalOwnerId = player.LocalOwnerId
            },
            TrackedPluginNpcs = pluginNpcs,
            TrackedSpikeNpcs = additionalSpikeNpcs,
            HostilesAlive = _npcPatcher.HostilesAliveCount,
            BoatmenAlive = _npcPatcher.BoatmenAliveCount,
            JetpackHostilesAlive = _npcPatcher.JetpackHostilesAliveCount,
            CurrentWaveNumber = _waveDirector.CurrentWaveNumber,
            NextWaveCountdownSeconds = _waveDirector.NextWaveCountdownSeconds.HasValue
                ? Math.Round(_waveDirector.NextWaveCountdownSeconds.Value, 1)
                : null,
            ResolvedBaseName = _npcPatcher.ResolvedBaseName,
            NearestGridBlockCount = _npcPatcher.NearestGridBlockCount,
            NearestGridMultiplier = _npcPatcher.NearestGridMultiplier,
            ActiveSmokeEffects = _smokeAndWeatherDirector.ActiveSmokeCount + additionalSpikeSmoke,
            ActiveParatroopers = _paratrooperController.ActiveParatroopersCount,
            ActiveSupplyDrops = _supplyDropController.ActiveSupplyDropsCount,
            DetectedPlayerAntennas = _npcPatcher.DetectedPlayerAntennasCount,
            IsNighttime = _nightStealthController.IsNighttime,
            SolarElevationDot = _nightStealthController.SolarElevationDot,
            IsNightVisionActive = _nightStealthController.IsNightVisionActive,
            BaseThreatTierMultiplier = _baseEscalationDirector.BaseThreatTierMultiplier,
            BasePowerBlocksCount = _baseEscalationDirector.BasePowerBlocksCount,
            BaseActiveTurretsCount = _baseEscalationDirector.BaseActiveTurretsCount,
            ActiveObjectivesCount = _worldOperationsDirector.ActiveObjectivesCount,
            ActiveObjectiveSummary = _worldOperationsDirector.BuildActiveObjectiveSummary(),
            ActiveWingmenCount = _wingmanController.ActiveWingmenCount,
            WingmanStatusText = _wingmanController.WingmanStatusText,
            ActiveNemesisName = _nemesisController.ActiveNemesisDisplayName,
            RequisitionPoints = _nemesisController.RequisitionPoints,
            EvacuationCountdownSeconds = _worldOperationsDirector.EvacuationCountdownSeconds.HasValue
                ? Math.Round(_worldOperationsDirector.EvacuationCountdownSeconds.Value, 1)
                : null,
            IsWarDemoActive = _warDemoDirector.IsActive,
            WarDemoCountdownSeconds = _warDemoDirector.CountdownSecondsRemaining,
            WarDemoStage = _warDemoDirector.CurrentStage,
            WarDemoTotalStages = WarDemoDirector.TotalStages,
            WarDemoStatusText = _warDemoDirector.StatusText,
            IsSurroundExplosionTestActive = _grenadeSupport.IsSurroundExplosionTestActive,
            SurroundExplosionTestRemainingSeconds = _grenadeSupport.SurroundExplosionTestRemainingSeconds,
            InCombatMusicState = _audioController.InCombatMusicState,
            LatestTacticalEventCue = _audioController.LatestTacticalEventCue,
            RecentTacticalCues = _audioController.RecentTacticalCues,
            MutatedFieldsSnapshotted = _snapshots.Count,
            ActivePresetId = _activeProfile.PresetId,
            ActiveProfileName = _activeProfile.ProfileName,
            ThreatScore = threat.Score,
            ThreatCodename = threat.Codename,
            CurrentDefs = new CurrentDefinitionsTelemetryDto
            {
                VisionMaxDistance = percDef?.VisionMaxDistance,
                HearingMaxDistance = percDef?.HearingMaxDistance,
                RifleProjectileRange = rifleProj?.Range,
                RifleMaxAdsDeviation = rifleGun?.MaxADSAngleDeviation,
                RifleMinDeviation = rifleGun?.MinAngleDeviation,
                RenegadeMinOpenFireHitChance = renegadeTarget?.MinOpenFireHitChance,
                RenegadePreferredHitChance = renegadeTarget?.PreferredHitChance,
                RenegadeShootingAccuracy = renegadeTarget?.ShootingAccuracy
            },
            ActiveNpcs = npcDtos
        };
    }

    public void Dispose()
    {
        _disposed = true;
        UnsubscribeScenePreUnloadHooks();
        _audioController.CuePublished -= OnAudioCuePublished;
        if (_inGameUiHost is not null)
        {
            if (_inGameMenuView is not null)
            {
                _inGameUiHost.Opened -= _inGameMenuView.StartLiveRefresh;
                _inGameUiHost.Closed -= _inGameMenuView.StopLiveRefresh;
                _inGameMenuView.StopLiveRefresh();
            }

            _inGameUiHost.Dispose();
        }
        _hotkeyController.Dispose();
        _standaloneAnnouncer.Dispose();
        _npcPatcher.PluginNpcsCleared -= OnPluginNpcsCleared;
    }

    private void OnAudioCuePublished(TacticalAudioCueDto cue)
    {
        if (string.IsNullOrWhiteSpace(cue.SpokenText))
        {
            return;
        }

        // Always show Male Wave Announcer & major wave briefings on SE2's native HUD (Windows + Linux),
        // and speak them aloud via in-process Windows SAPI when running standalone without the WPF Control Panel.
        var isWaveAnnouncerCue =
            cue.Persona == TacticalVoicePersona.WarAnnouncerMale ||
            string.Equals(cue.CueKey, SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.BogiesApproaching, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cue.CueKey, SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.RedAlertBattleStations, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cue.CueKey, SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.DropPodsAndAirborne, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cue.CueKey, SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.NemesisArrived, StringComparison.OrdinalIgnoreCase);

        var isSwatBuddyCue =
            cue.Persona is TacticalVoicePersona.ValkyrieFemaleSwat or TacticalVoicePersona.ReaperMaleSwat ||
            SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.IsSwatBuddyCue(cue.CueKey);

        if (!isWaveAnnouncerCue && !isSwatBuddyCue)
        {
            return;
        }

        // Show wave briefings & wingman deploy/check-in messages on SE2's native HUD (Windows + Linux).
        if (isWaveAnnouncerCue ||
            string.Equals(cue.CueKey, SE2CombatDirector.Contracts.Audio.TacticalVocalCatalog.CueKeys.WingmanDeployed, StringComparison.OrdinalIgnoreCase))
        {
            ShowInGameHudNotification(cue.SpokenText, NotificationType.Info);
        }

        // If SE2CombatDirector.App.exe polled telemetry within the last 10 seconds, let its full studio TTS speak instead.
        var externalCompanionActive = (DateTime.UtcNow - _lastExternalTelemetryPollUtc).TotalSeconds < 10.0;
        var allowStandaloneSpeech = isSwatBuddyCue
            ? _activeProfile.Audio.EnableSwatWingmanComms
            : _activeProfile.Audio.EnableWindowsTtsRadioAnnouncer;
        if (!externalCompanionActive && allowStandaloneSpeech)
        {
            _standaloneAnnouncer.EnqueueSpeak(cue.SpokenText, cue.Persona);
        }
    }

    private void EnableWingmanForActiveSession(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player)
    {
        var current = _activeProfile.Campaign.Wingman;
        var respawn = current.Enabled
            ? current.RespawnCooldownSeconds
            : StatSetting.Fixed(25.0);
        var enabledWingman = current with
        {
            Enabled = true,
            RespawnCooldownSeconds = respawn
        };
        _activeProfile = _activeProfile with
        {
            Campaign = _activeProfile.Campaign with { Wingman = enabledWingman }
        };
        _wingmanController.Apply(enabledWingman, serverSession, clientSession, player, _rng);
    }

    private void EnsureStandaloneSwatCommsEnabled()
    {
        // Only auto-enable SWAT wingman comms & radio announcer when starting from untouched Vanilla Standard
        // (where all audio flags default to false); never override a customized profile where the user muted vocals.
        if (!string.Equals(_activeProfile.PresetId, BuiltInCombatPresets.VanillaStandardId, StringComparison.OrdinalIgnoreCase) ||
            !HasOnlyVanillaCombatSettings(_activeProfile))
        {
            return;
        }

        if (!_activeProfile.Audio.EnableSwatWingmanComms || !_activeProfile.Audio.EnableWindowsTtsRadioAnnouncer)
        {
            var updatedAudio = _activeProfile.Audio with
            {
                EnableSwatWingmanComms = true,
                EnableWindowsTtsRadioAnnouncer = true,
                EnableCompanionRadioComms = true
            };
            _activeProfile = _activeProfile with { Audio = updatedAudio };
            _audioController.Apply(updatedAudio);
        }
    }

    private void OnPluginNpcsCleared()
    {
        var serverSession = Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());
        _paratrooperController.ClearTrackedState();
        _bossController.ClearTrackedState();
        _grenadeSupport.ClearTrackedState(serverSession);
        _nemesisController.ClearTrackedState(serverSession);
    }

    private SnapshotRestoreResult RestorePreviousMutationsInternal(Session? serverSession, Session? clientSession, bool fullResetDirectors)
    {
        _lootPatcher.DetachHooks();
        _virtualHp.RestoreAllAndClear();
        _npcPatcher.RestoreLiveEntitiesAndCaches(serverSession);
        var result = _snapshots.RestoreAll();
        _playerPatcher.ResetRuntimeState();

        if (fullResetDirectors)
        {
            _smokeAndWeatherDirector.Reset(serverSession);
            _grenadeSupport.Reset(serverSession);
            _waveDirector.Reset();
            _ambushDirector.Reset();
            _paratrooperController.Reset();
            _bossController.Reset();
            _supplyDropController.Reset(serverSession);
            _gridCaptureController.Reset(serverSession);
            _worldOperationsDirector.Reset(serverSession);
            _baseEscalationDirector.Reset(serverSession);
            _nightStealthController.Reset(serverSession, clientSession);
            _nemesisController.Reset(serverSession);
            _wingmanController.Reset(serverSession);
            _warDemoDirector.Reset();
            _loadoutProvisioner.Reset(serverSession);
            _audioController.Reset(clientSession);
            _autoGrantedLoadoutServerSession = null;
        }

        return result;
    }

    private void EnsureScenePreUnloadHooksRegistered(
        Keen.Game2.Simulation.RuntimeSystems.CoreScenes.GameCoreScene? coreScene)
    {
        if (coreScene is null)
        {
            return;
        }

        var gameClient = coreScene.GameClient;
        if (ReferenceEquals(_subscribedCoreScene, coreScene) &&
            ReferenceEquals(_subscribedGameClientEntity, gameClient))
        {
            return;
        }

        UnsubscribeScenePreUnloadHooks();
        if (gameClient is null)
        {
            return;
        }

        try
        {
            coreScene.OnBeforeEntityRemoved.Add(gameClient, OnGameClientEntityBeforeUnload);
            _subscribedCoreScene = coreScene;
            _subscribedGameClientEntity = gameClient;
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Coordinator", "Could not subscribe GameClient pre-unload hook.", ex);
        }
    }

    private void UnsubscribeScenePreUnloadHooks()
    {
        var scene = _subscribedCoreScene;
        var clientEntity = _subscribedGameClientEntity;
        _subscribedCoreScene = null;
        _subscribedGameClientEntity = null;

        if (scene is null || clientEntity is null)
        {
            return;
        }

        try
        {
            scene.OnBeforeEntityRemoved.Remove(clientEntity, OnGameClientEntityBeforeUnload);
        }
        catch
        {
        }
    }

    private void OnGameClientEntityBeforeUnload(Entity removingClientEntity)
    {
        _subscribedGameClientEntity = null;
        try
        {
            // CRITICAL: GameCoreSerializer.DestroyEntity invokes GameCoreScene.OnBeforeEntityRemoved synchronously
            // on the Main Thread BEFORE WorldSessionComponent.Destroy -> Session.Dispose destroys any Client root
            // entities or ParticleEffectsSessionComponent. Disposing every active and deferred-dying ParticleEffectHandle
            // here prevents Render12 explicit-lifetime child assertions and SceneManager.DestroyEntityInternal crashes.
            var disposedParticles = _smokeAndWeatherDirector.DisposeAllClientParticlesImmediate();
            _inGameUiHost?.Close();
            _profileCarriedFromPreviousWorld = true;
            var clientSession = Se2WorldContextScanner.TryGetActiveClientSession(_subscribedCoreScene);
            _audioController.Reset(clientSession);
            if (disposedParticles > 0)
            {
                BridgeDiagnosticsLogger.Info(
                    "SmokeAndWeather",
                    $"Disposed {disposedParticles} active/fading particle handle(s) synchronously before GameClient Session.Dispose.");
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Coordinator", "Error during GameClient pre-unload particle cleanup.", ex);
        }
    }

    private void EnsureRuntimeLoopScheduled()
    {
        if (_disposed || _runtimeTickScheduled) return;
        _runtimeTickScheduled = true;
        if (!_tryEnqueueDelayed(TickRuntimeLoopOnGameThread, RuntimeTickInterval))
        {
            _runtimeTickScheduled = false;
        }
    }

    private void TickRuntimeLoopOnGameThread()
    {
        _runtimeTickScheduled = false;
        if (_disposed) return;

        try
        {
            var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
            EnsureScenePreUnloadHooksRegistered(coreScene);
            var clientSession = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
            var serverSession = Se2WorldContextScanner.TryGetActiveServerSession(coreScene);

            if (_lastServerSession is not null &&
                (serverSession is null || !ReferenceEquals(_lastServerSession, serverSession) || _lastServerSession.IsUnloading))
            {
                if (_activeProfile.Safety.DespawnPluginNpcsOnSaveOrUnload)
                {
                    _npcPatcher.DespawnPluginNpcs(_lastServerSession);
                }

                _virtualHp.ClearWithoutRestore();
                _lootPatcher.DetachHooks();
                _smokeAndWeatherDirector.Reset(null);
                _grenadeSupport.Reset(null);
                _waveDirector.Reset();
                _ambushDirector.Reset();
                _paratrooperController.Reset();
                _bossController.Reset();
                _supplyDropController.Reset(_lastServerSession);
                _gridCaptureController.Reset(_lastServerSession);
                _worldOperationsDirector.Reset(_lastServerSession);
                _baseEscalationDirector.Reset(_lastServerSession);
                _nightStealthController.Reset(_lastServerSession, clientSession);
                _nemesisController.Reset(_lastServerSession);
                _wingmanController.Reset(_lastServerSession);
                _warDemoDirector.Reset();
                _loadoutProvisioner.Reset(_lastServerSession);
                _audioController.Reset(clientSession);
                _inGameUiHost?.Close();
                _preWarDemoProfile = null;
                _wasSessionActivatedBeforeWarDemo = false;
                _profileCarriedFromPreviousWorld = true;
                _lastServerSession = null;
                _autoGrantedLoadoutServerSession = null;
                _autoDeployedStartupSupportSession = null;
                _cleanSlateAppliedServerSession = null;
                _suppressedItemDiscoveryClientSession = null;
                _worldLoadAmbushGraceUntilUtc = DateTime.MinValue;
                _worldReadyCandidateSinceUtc = null;
                _isWorldFullyReady = false;
                _isWorldLoading = false;
                _isCreativeModeActive = false;
                _isBlockedByCreativeMode = false;
                _loggedCreativeBlockForSession = false;
                _worldReadinessStatus = "Main Menu";
                RestorePreviousMutationsInternal(null, clientSession, fullResetDirectors: false);
                _hasPendingApply = _isSessionActivated;
            }

            var player = Se2WorldContextScanner.ResolvePlayerContext(coreScene, clientSession, serverSession);
            var dm = Singleton<DefinitionManager>.Instance;
            var worldReady = UpdateAndEvaluateWorldReadiness(coreScene, clientSession, serverSession, player, dm);
            _inGameUiHost?.EnsureCursorVisibleWhileOpen();

            if (worldReady && serverSession is { IsUnloading: false })
            {
                var isCreativeMode = Se2WorldContextScanner.IsCreativeModeActive(serverSession, player);
                _isCreativeModeActive = isCreativeMode;
                _isBlockedByCreativeMode = isCreativeMode && !_activeProfile.Safety.AllowInCreativeWorlds;

                if (_isBlockedByCreativeMode)
                {
                    PauseForCreativeModeOnGameThread(serverSession, clientSession);
                    _hasPendingApply = false;
                    if (!_loggedCreativeBlockForSession)
                    {
                        _loggedCreativeBlockForSession = true;
                        BridgeDiagnosticsLogger.Info(
                            "Coordinator",
                            "Creative Mode detected and AllowInCreativeWorlds is disabled — Combat Director paused in Vanilla Standby.");
                    }

                    return;
                }

                _loggedCreativeBlockForSession = false;

                // Disable vanilla "New Item Discovered" fanfare popup & chime cleanly in memory (restored on Reset/exit).
                SuppressVanillaItemDiscoveryFanfare(clientSession, dm);

                // Clean Slate on new/loaded world: clear leftover plugin battles/unclaimed encounter grids/supply drops/storms
                // AND reset any carried-over combat preset back to Vanilla Standard (preserving Safety preferences) once per world load
                // when Safety.AutoClearPreviousOnWorldLoad is enabled (player-owned grids are never touched).
                if (!ReferenceEquals(_cleanSlateAppliedServerSession, serverSession))
                {
                    _cleanSlateAppliedServerSession = serverSession;
                    if (_activeProfile.Safety.AutoClearPreviousOnWorldLoad)
                    {
                        if (_profileCarriedFromPreviousWorld)
                        {
                            ResetCombatPresetToVanillaPreservingSafetyOnGameThread(serverSession, clientSession);
                        }

                        ClearAllPreviousOnGameThread(serverSession, clientSession, player, isWorldLoadAutoSweep: true);
                    }

                    _profileCarriedFromPreviousWorld = false;
                }

                // Auto-deploy Valkyrie-1 + Battle Loadout once per Survival world load (with a 12s anti-ambush grace window)
                // so the player is never caught empty-handed on first spawn. Pressing Ctrl+Alt+F10 or Ctrl+Alt+F12 later stays respected.
                if (!ReferenceEquals(_autoDeployedStartupSupportSession, serverSession) &&
                    !_warDemoDirector.IsActive &&
                    _activeProfile.Safety.AutoDeploySupportOnWorldStart &&
                    !IsStartupAutoSupportDisabled())
                {
                    _autoDeployedStartupSupportSession = serverSession;
                    _worldLoadAmbushGraceUntilUtc = DateTime.UtcNow.AddSeconds(12.0);
                    ActivateForLiveAction();

                    if (!ReferenceEquals(_autoGrantedLoadoutServerSession, serverSession))
                    {
                        var (granted, _) = _loadoutProvisioner.ProvisionLoadout(serverSession, player, _activeProfile.Player.Loadout, "WorldStart");
                        if (granted)
                        {
                            _autoGrantedLoadoutServerSession = serverSession;
                        }
                    }

                    if (_wingmanController.ActiveWingmenCount == 0)
                    {
                        EnsureStandaloneSwatCommsEnabled();
                        EnableWingmanForActiveSession(serverSession, clientSession, player);
                        BridgeDiagnosticsLogger.Info(
                            "Coordinator",
                            $"World-load auto-support: Loadout provisioned & Valkyrie-1 enabled/deployed (auto-respawn active, count={_wingmanController.ActiveWingmenCount}); 12s ambush grace active.");
                    }

                    ShowInGameHudNotification(
                        "Combat Director: Valkyrie-1 Deployed & Battle Loadout Ready!",
                        NotificationType.Success);
                }

                if (!_isSessionActivated)
                {
                    return;
                }

                if (!ReferenceEquals(_lastServerSession, serverSession))
                {
                    _lastServerSession = serverSession;
                    _hasPendingApply = true;
                }

                if (_hasPendingApply)
                {
                    TryApplyPendingOnGameThread();
                }

                if (_activeProfile.Player.Loadout.AutoGrantStartingGear &&
                    !_warDemoDirector.IsActive &&
                    !ReferenceEquals(_autoGrantedLoadoutServerSession, serverSession))
                {
                    var (granted, _) = _loadoutProvisioner.ProvisionLoadout(serverSession, player, _activeProfile.Player.Loadout, "WorldStart");
                    if (granted)
                    {
                        _autoGrantedLoadoutServerSession = serverSession;
                    }
                }

                var inWorldLoadGrace = DateTime.UtcNow < _worldLoadAmbushGraceUntilUtc && !_warDemoDirector.IsActive;

                _lastPlayerPilotingGrid = player.PilotedGrid is not null;
                _playerPatcher.TickHealthRegen(serverSession, player, _activeProfile.Player);
                _npcPatcher.ProcessRuntimeTick(serverSession, player, _rng);
                _lootPatcher.ProcessRuntimeTick(serverSession, _rng);
                _smokeAndWeatherDirector.ProcessRuntimeTick(serverSession, clientSession, player, _rng);
                _grenadeSupport.ProcessRuntimeTick(serverSession, clientSession, player, _activeProfile, _rng, suppressNewThrows: _warDemoDirector.IsInCooldownPhase || inWorldLoadGrace);
                if (!inWorldLoadGrace)
                {
                    _baseEscalationDirector.ProcessRuntimeTick(serverSession, clientSession, player, _waveDirector, _activeProfile, _rng);
                    _waveDirector.ExternalBaseEscalationMultiplier = _baseEscalationDirector.BaseThreatTierMultiplier;
                    _waveDirector.ProcessRuntimeTick(serverSession, clientSession, player, _activeProfile, _rng);
                    _ambushDirector.ProcessRuntimeTick(serverSession, player, _activeProfile, _rng);
                    _paratrooperController.ProcessRuntimeTick(serverSession, clientSession, player, _activeProfile, _rng);
                    _bossController.ProcessRuntimeTick(serverSession, player, _activeProfile, _rng);
                    _supplyDropController.ProcessRuntimeTick(serverSession, clientSession, player, _activeProfile, _rng);
                    _nightStealthController.ProcessRuntimeTick(serverSession, clientSession, player, _rng);
                    _gridCaptureController.ProcessRuntimeTick(serverSession, clientSession, player, _smokeAndWeatherDirector, _paratrooperController, _activeProfile, _rng);
                    _worldOperationsDirector.ProcessRuntimeTick(serverSession, clientSession, player, _activeProfile, _nightStealthController.IsNighttime, _baseEscalationDirector.ActiveBroadcastingAntennasCount, _rng);
                    _nemesisController.ProcessRuntimeTick(serverSession, clientSession, player, _activeProfile, _rng);
                }

                _wingmanController.ProcessRuntimeTick(serverSession, clientSession, player, _rng);
                _warDemoDirector.ProcessRuntimeTick(serverSession, clientSession, player, _activeProfile, _rng);
                _npcPatcher.ProcessDeadNpcCleanup(serverSession, player);

                var isHighIntensity = _npcPatcher.HostilesAliveCount > 0 ||
                                      _worldOperationsDirector.IsHighIntensityOperationActive ||
                                      (_warDemoDirector.IsActive && !_warDemoDirector.IsInCooldownPhase);
                var isBossOrNemesis = _bossController.IsBossAlive || _nemesisController.IsNemesisAlive;
                var isEvac = _worldOperationsDirector.EvacuationCountdownSeconds.HasValue;
                var nightOps = _activeProfile.Operations.NightStealth;
                var isNightStealth = nightOps.EnableNightDarknessAmbush ||
                                     nightOps.EnableFlashlightConeOutposts;
                var isNightOpsEnabled = isNightStealth || nightOps.EnableTacticalSuitNightVision;
                _audioController.ProcessRuntimeTick(
                    serverSession,
                    clientSession,
                    player,
                    isHighIntensity,
                    isBossOrNemesis,
                    isEvac,
                    _nightStealthController.IsNighttime,
                    _nightStealthController.HasSolarBaseline,
                    isNightStealth,
                    isNightOpsEnabled,
                    _wingmanController.IsFriendlyWingman,
                    _rng,
                    suppressAutoAllClear: _warDemoDirector.IsActive);
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Coordinator", "Error in runtime director loop.", ex);
        }
        finally
        {
            EnsureRuntimeLoopScheduled();
        }
    }

    private void ActivateForLiveAction()
    {
        _isSessionActivated = true;
        _isBlockedByCreativeMode = false;
        _loggedCreativeBlockForSession = false;
    }

    private void PauseForCreativeModeOnGameThread(Session? serverSession, Session? clientSession)
    {
        var hasActiveRuntimeState = _snapshots.Count > 0 ||
                                    _npcPatcher.TrackedPluginNpcCount > 0 ||
                                    _wingmanController.ActiveWingmenCount > 0 ||
                                    _warDemoDirector.IsActive ||
                                    _smokeAndWeatherDirector.ActiveSmokeCount > 0;
        if (!hasActiveRuntimeState)
        {
            return;
        }

        _npcPatcher.DespawnPluginNpcs(serverSession);
        RestorePreviousMutationsInternal(serverSession, clientSession, fullResetDirectors: true);
    }

    private void TryApplyPendingOnGameThread()
    {
        if (!_isSessionActivated || _isBlockedByCreativeMode || Singleton<DefinitionManager>.Instance is null || !_isWorldFullyReady) return;
        ApplyProfileOnGameThread(_activeProfile, persistToDisk: false);
    }

    private bool UpdateAndEvaluateWorldReadiness(
        Keen.Game2.Simulation.RuntimeSystems.CoreScenes.GameCoreScene? coreScene,
        Session? clientSession,
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        DefinitionManager? dm)
    {
        var eval = Se2WorldContextScanner.EvaluateWorldReadiness(coreScene, clientSession, serverSession, player, dm);
        if (!eval.IsSimulationAndPlayerReady)
        {
            _worldReadyCandidateSinceUtc = null;
            _isWorldFullyReady = false;
            _isWorldLoading = eval.IsWorldLoading;
            _worldReadinessStatus = eval.StatusReason;
            return false;
        }

        var now = DateTime.UtcNow;
        _worldReadyCandidateSinceUtc ??= now;
        var elapsed = (now - _worldReadyCandidateSinceUtc.Value).TotalSeconds;
        if (elapsed < WorldReadySettleDurationSeconds)
        {
            _isWorldFullyReady = false;
            _isWorldLoading = true;
            _worldReadinessStatus = $"Stabilizing World ({Math.Max(0.5, WorldReadySettleDurationSeconds - elapsed):0.0}s)...";
            return false;
        }

        if (!_isWorldFullyReady)
        {
            _isWorldFullyReady = true;
            BridgeDiagnosticsLogger.Info(
                "Coordinator",
                _isSessionActivated
                    ? "World loading & stabilization complete — Combat Director ready for live operations."
                    : "World loading & stabilization complete — Combat Director standing by in Vanilla mode.");
        }

        _isWorldLoading = false;
        _worldReadinessStatus = "World Ready";
        return true;
    }

    private static void SaveActiveProfileToDisk(CombatDirectorProfile profile)
    {
        var path = GetActiveProfilePath();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(profile, CombatJsonOptions.Default);
        File.WriteAllText(tempPath, json, Utf8NoBom);
        File.Move(tempPath, path, overwrite: true);
    }

    private void ToggleWarDemoFromHotkeyOnGameThread()
    {
        var wasActive = _warDemoDirector.IsActive;
        var action = wasActive
            ? BridgeProtocolConstants.Actions.StopWarDemo
            : BridgeProtocolConstants.Actions.StartWarDemo;
        var result = TryHandleActionOnGameThread(action, null);
        var ok = result?.Ok ?? false;
        BridgeDiagnosticsLogger.Info(
            "Hotkeys",
            $"Ctrl+Alt+F8 ({action}): ok={ok} — {result?.Message ?? result?.Error ?? "no response"}");

        var hudText = ok
            ? (wasActive
                ? "Combat Director: WAR DEMO Stopped"
                : "Combat Director: WAR DEMO ARMED (15s prep — equip your Rifle!)")
            : $"Combat Director: {result?.Error ?? result?.Message ?? "WAR DEMO unavailable"}";
        ShowInGameHudNotification(hudText, ok ? NotificationType.Success : NotificationType.Error);
    }

    private void CycleNextPresetFromHotkeyOnGameThread()
    {
        var presets = BuiltInCombatPresets.All;
        if (presets.Count == 0)
        {
            return;
        }

        var currentIndex = -1;
        for (var i = 0; i < presets.Count; i++)
        {
            if (string.Equals(presets[i].PresetId, _activeProfile.PresetId, StringComparison.OrdinalIgnoreCase))
            {
                currentIndex = i;
                break;
            }
        }

        var nextPreset = presets[(currentIndex + 1) % presets.Count];
        if (string.Equals(nextPreset.PresetId, BuiltInCombatPresets.VanillaStandardId, StringComparison.OrdinalIgnoreCase))
        {
            var reset = ResetAllOnGameThread(clearActiveProfileToVanilla: true);
            BridgeDiagnosticsLogger.Info(
                "Hotkeys",
                $"Ctrl+Alt+F9 (Cycle Preset -> Vanilla Standard): ok={reset.Ok} — {reset.Message}");
            ShowInGameHudNotification("Combat Director: Preset -> Vanilla Standard", NotificationType.Info);
            return;
        }

        var keepWingmanActive = _activeProfile.Campaign.Wingman.Enabled || _wingmanController.ActiveWingmenCount > 0;
        var profileToApply = nextPreset with
        {
            Player = nextPreset.Player with
            {
                MaxHealth = _activeProfile.Player.MaxHealth,
                DamageTakenMultiplier = _activeProfile.Player.DamageTakenMultiplier,
                HealthRegenPerSecond = _activeProfile.Player.HealthRegenPerSecond
            },
            Safety = nextPreset.Safety with
            {
                AllowInCreativeWorlds = _activeProfile.Safety.AllowInCreativeWorlds,
                AutoClearPreviousOnWorldLoad = _activeProfile.Safety.AutoClearPreviousOnWorldLoad,
                AutoDeploySupportOnWorldStart = _activeProfile.Safety.AutoDeploySupportOnWorldStart
            }
        };
        if (keepWingmanActive && !profileToApply.Campaign.Wingman.Enabled)
        {
            profileToApply = profileToApply with
            {
                Campaign = profileToApply.Campaign with
                {
                    Wingman = profileToApply.Campaign.Wingman with
                    {
                        Enabled = true,
                        RespawnCooldownSeconds = _activeProfile.Campaign.Wingman.RespawnCooldownSeconds
                    }
                }
            };
        }

        var applied = ApplyProfileOnGameThread(profileToApply, persistToDisk: true);
        BridgeDiagnosticsLogger.Info(
            "Hotkeys",
            $"Ctrl+Alt+F9 (Cycle Preset -> {nextPreset.ProfileName}): ok={applied.Ok} — {applied.Message ?? applied.Error}");

        var threat = ThreatRatingCalculator.Evaluate(nextPreset);
        var hudText = applied.Ok
            ? $"Combat Director: Preset -> {nextPreset.ProfileName} (Threat {threat.Score}/100)"
            : $"Combat Director: {applied.Error ?? applied.Message ?? "Could not apply preset"}";
        ShowInGameHudNotification(hudText, applied.Ok ? NotificationType.Info : NotificationType.Error);
    }

    private void ToggleWingmanFromHotkeyOnGameThread()
    {
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var client = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
        var server = Se2WorldContextScanner.TryGetActiveServerSession(coreScene);
        var player = Se2WorldContextScanner.ResolvePlayerContext(coreScene, client, server);
        var dm = Singleton<DefinitionManager>.Instance;
        if (!UpdateAndEvaluateWorldReadiness(coreScene, client, server, player, dm) || server is null || server.IsUnloading)
        {
            return;
        }

        var dismissing = _wingmanController.ActiveWingmenCount > 0 || _activeProfile.Campaign.Wingman.Enabled;
        if (dismissing)
        {
            var disabledWingman = _activeProfile.Campaign.Wingman with { Enabled = false };
            _activeProfile = _activeProfile with
            {
                Campaign = _activeProfile.Campaign with { Wingman = disabledWingman }
            };
            _wingmanController.Apply(disabledWingman, server, client, player, _rng);
            BridgeDiagnosticsLogger.Info("Hotkeys", "Ctrl+Alt+F10 (despawn-wingman): Dismissed Valkyrie-1 and disabled auto-respawn.");
            ShowInGameHudNotification("Combat Director: Valkyrie-1 Dismissed", NotificationType.Info);
            return;
        }

        var isCreative = Se2WorldContextScanner.IsCreativeModeActive(server, player);
        if (isCreative && !_activeProfile.Safety.AllowInCreativeWorlds)
        {
            _isBlockedByCreativeMode = true;
            ShowInGameHudNotification("Combat Director: Blocked in Creative Mode", NotificationType.Error);
            return;
        }

        ActivateForLiveAction();
        EnsureStandaloneSwatCommsEnabled();
        EnableWingmanForActiveSession(server, client, player);
        var deployed = _wingmanController.ActiveWingmenCount > 0;
        BridgeDiagnosticsLogger.Info("Hotkeys", $"Ctrl+Alt+F10 (spawn-wingman): deployed={deployed}, autoRespawn=True.");
        ShowInGameHudNotification(
            deployed ? "Combat Director: Valkyrie-1 Deployed (Auto-Respawn ON)" : "Combat Director: Could not deploy Valkyrie-1",
            deployed ? NotificationType.Info : NotificationType.Error);
    }

    private void ResetToVanillaFromHotkeyOnGameThread()
    {
        var reset = ResetAllOnGameThread(clearActiveProfileToVanilla: true);
        BridgeDiagnosticsLogger.Info(
            "Hotkeys",
            $"Ctrl+Alt+F12 (Reset to Vanilla): ok={reset.Ok} — {reset.Message}");
        ShowInGameHudNotification("Combat Director: Reset to Vanilla Standard", NotificationType.Info);
    }

    private static void ShowInGameHudNotification(string message, NotificationType notificationType)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        try
        {
            var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
            var clientSession = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
            var uiComponent = Se2WorldContextScanner.TryFindComponent<SessionInGameUISessionComponent>(clientSession);
            if (uiComponent is null)
            {
                return;
            }

            var notification = HudNotification.CreateTextNotification(
                default,
                LocKey.FromString(message),
                NotificationPriority.High,
                notificationType,
                useTimer: true);
            uiComponent.ShowNotification(notification);
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Hotkeys", "Could not display in-game HUD notification.", ex);
        }
    }

    private void TryLoadStandaloneActiveProfileOnStartup()
    {
        var path = GetActiveProfilePath();
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxStandaloneProfileFileBytes)
            {
                BridgeDiagnosticsLogger.Warn(
                    "Coordinator",
                    $"Ignoring standalone active-profile.json ({info.Length} bytes) outside valid bounds (1..{MaxStandaloneProfileFileBytes}).");
                return;
            }

            var json = File.ReadAllText(path, Utf8NoBom);
            if (string.IsNullOrWhiteSpace(json))
            {
                return;
            }

            var parsed = JsonSerializer.Deserialize<CombatDirectorProfile>(json, CombatJsonOptions.Default);
            if (parsed is null)
            {
                return;
            }

            var sanitized = CombatProfileSanitizer.Sanitize(parsed);
            if (sanitized.Safety.AutoClearPreviousOnWorldLoad)
            {
                var cleanVanilla = CreateCleanSlateVanillaProfile(sanitized.Safety);
                if (!HasOnlyVanillaCombatSettings(sanitized))
                {
                    BridgeDiagnosticsLogger.Info(
                        "Coordinator",
                        $"Clean Slate (AutoClearPreviousOnWorldLoad=true): resetting leftover active-profile.json ('{sanitized.ProfileName}') back to Vanilla Standard on startup.");
                    try
                    {
                        SaveActiveProfileToDisk(cleanVanilla);
                    }
                    catch (Exception saveEx)
                    {
                        BridgeDiagnosticsLogger.Warn(
                            "Coordinator",
                            "Could not write Clean-Slate Vanilla Standard profile to active-profile.json on startup.",
                            saveEx);
                    }
                }

                _activeProfile = cleanVanilla;
                _isSessionActivated = false;
                _hasPendingApply = false;
                _profileCarriedFromPreviousWorld = false;
                return;
            }

            if (HasOnlyVanillaCombatSettings(sanitized))
            {
                _activeProfile = CreateCleanSlateVanillaProfile(sanitized.Safety);
                _isSessionActivated = false;
                _hasPendingApply = false;
                return;
            }

            _activeProfile = sanitized;
            _isSessionActivated = true;
            _hasPendingApply = true;
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn(
                "Coordinator",
                "Could not read standalone active-profile.json; falling back to Vanilla Standby.",
                ex);
        }
    }

    private static void EnsureStandalonePresetsSeeded()
    {
        try
        {
            var presetsDir = GetPresetsDirectoryPath();
            Directory.CreateDirectory(presetsDir);

            var allPresets = BuiltInCombatPresets.All;
            for (var i = 0; i < allPresets.Count; i++)
            {
                var preset = allPresets[i];
                var fileName = $"{i + 1:D2}-{preset.PresetId}.json";
                var presetPath = Path.Combine(presetsDir, fileName);
                var json = JsonSerializer.Serialize(preset, CombatJsonOptions.Default);
                if (!File.Exists(presetPath) || !string.Equals(File.ReadAllText(presetPath, Utf8NoBom), json, StringComparison.Ordinal))
                {
                    File.WriteAllText(presetPath, json, Utf8NoBom);
                }
            }

            var warDemoPath = Path.Combine(presetsDir, "war-demo.json");
            var warDemoJson = JsonSerializer.Serialize(BuiltInCombatPresets.CreateWarDemoProfile(), CombatJsonOptions.Default);
            if (!File.Exists(warDemoPath) || !string.Equals(File.ReadAllText(warDemoPath, Utf8NoBom), warDemoJson, StringComparison.Ordinal))
            {
                File.WriteAllText(warDemoPath, warDemoJson, Utf8NoBom);
            }

            var appDataDir = Path.GetDirectoryName(GetActiveProfilePath());
            if (!string.IsNullOrWhiteSpace(appDataDir))
            {
                var guidePath = Path.Combine(appDataDir, "HOW_TO_CONFIGURE_STANDALONE.txt");
                var needsGuideWrite = !File.Exists(guidePath);
                if (!needsGuideWrite)
                {
                    try
                    {
                        var existingGuide = File.ReadAllText(guidePath, Utf8NoBom);
                        needsGuideWrite = existingGuide.Contains("Ctrl + Alt + C", StringComparison.Ordinal) ||
                                          existingGuide.Contains("Ctrl + Alt + M", StringComparison.Ordinal);
                    }
                    catch
                    {
                        needsGuideWrite = false;
                    }
                }

                if (needsGuideWrite)
                {
                    const string guideText =
                        "SE2 Combat Director — Standalone Mode Quick Guide\r\n" +
                        "=================================================\r\n\r\n" +
                        "In-Game Hotkeys (active in Survival worlds, or Creative if AllowInCreativeWorlds is enabled):\r\n" +
                        "  F3                : Open / Close In-Game Tactical Menu (Player Buffs, Loadout, Live Actions, NPC Counts, Clean Slate)\r\n" +
                        "  Ctrl + Alt + F8   : Start / Stop WAR DEMO (5 guided showcase waves + Valkyrie-1 wingman)\r\n" +
                        "  Ctrl + Alt + F9   : Cycle through all 12 Built-In Combat Presets (saved to active-profile.json)\r\n" +
                        "  Ctrl + Alt + F10  : Deploy / Dismiss Friendly SPERA Wingman (Valkyrie-1)\r\n" +
                        "  Ctrl + Alt + F12  : Reset all mutations & despawn plugin NPCs back to Vanilla Standard\r\n\r\n" +
                        "JSON Preset Configuration:\r\n" +
                        "  1. Copy any file from .\\presets\\*.json over .\\active-profile.json (and edit any values you like).\r\n" +
                        "  2. Note: When Clean Slate ('AutoClearPreviousOnWorldLoad') is true (default), loading a new world\r\n" +
                        "     resets leftover combat presets to Vanilla Standard. Set AutoClearPreviousOnWorldLoad=false in\r\n" +
                        "     active-profile.json (or uncheck it in the F3 menu) to keep a non-vanilla preset across restarts.\r\n" +
                        "  3. Delete active-profile.json (or press Ctrl+Alt+F12) to return to Vanilla Standby.\r\n\r\n" +
                        "Disable Hotkeys (optional):\r\n" +
                        "  Set environment variable SE2_COMBAT_DIRECTOR_DISABLE_HOTKEYS=1.\r\n";
                    File.WriteAllText(guidePath, guideText, Utf8NoBom);
                }
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Coordinator", "Could not seed standalone preset files.", ex);
        }
    }

    private void SuppressVanillaItemDiscoveryFanfare(Session? clientSession, DefinitionManager? dm)
    {
        try
        {
            if (dm is not null)
            {
                foreach (var cfg in dm.GetDefinitionsOfTypeAndDescendants<ItemDiscoveryFanfareConfiguration>())
                {
                    SilenceFanfareDefinition(cfg?.NewItemFanfare);
                }
            }

            if (clientSession is null || clientSession.IsUnloading ||
                ReferenceEquals(_suppressedItemDiscoveryClientSession, clientSession))
            {
                return;
            }

            var fanfareComp = Se2WorldContextScanner.TryFindComponent<ItemDiscoveryFanfareSessionComponent>(clientSession);
            if (fanfareComp is null)
            {
                return;
            }

            if (BridgeReflectionHelpers.GetMemberValue(fanfareComp, "_configuration") is ItemDiscoveryFanfareConfiguration liveCfg)
            {
                SilenceFanfareDefinition(liveCfg.NewItemFanfare);
            }

            if (fanfareComp.Entity is { } entity)
            {
                var unsubscribed = false;
                var onDiscMethod = typeof(ItemDiscoveryFanfareSessionComponent).GetMethod(
                    "OnItemDiscovered",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (onDiscMethod is not null &&
                    Delegate.CreateDelegate(
                        typeof(ItemDiscoveryClientSessionComponent.OnItemDiscoveredSignal.ExternalApi),
                        fanfareComp,
                        onDiscMethod,
                        throwOnBindFailure: false) is ItemDiscoveryClientSessionComponent.OnItemDiscoveredSignal.ExternalApi handler)
                {
                    unsubscribed = ItemDiscoveryClientSessionComponent.OnItemDiscoveredSignal.Unsubscribe(entity, handler);
                    if (unsubscribed)
                    {
                        _snapshots.RegisterPostRestoreAction("ItemDiscoveryFanfareSignal", () =>
                        {
                            try
                            {
                                if (!clientSession.IsUnloading && fanfareComp.Entity is { } restoreEntity)
                                {
                                    ItemDiscoveryClientSessionComponent.OnItemDiscoveredSignal.Subscribe(restoreEntity, handler);
                                }
                            }
                            catch
                            {
                            }
                        });
                    }
                }

                _suppressedItemDiscoveryClientSession = clientSession;
                BridgeDiagnosticsLogger.Info(
                    "Coordinator",
                    $"Suppressed vanilla 'New Item Discovered' fanfare popup & sound (signalUnsubscribed={unsubscribed}).");
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Coordinator", "Could not suppress vanilla item discovery fanfare.", ex);
        }
    }

    private void SilenceFanfareDefinition(FanfareDefinition? fanfare)
    {
        if (fanfare is null)
        {
            return;
        }

        _snapshots.SnapshotAndSet(fanfare, nameof(FanfareDefinition.OnOpenAudio), null);
        _snapshots.SnapshotAndSet(fanfare, nameof(FanfareDefinition.OnOpenAudioEvent), null);
        _snapshots.SnapshotAndSet(fanfare, nameof(FanfareDefinition.Timeout), TimeSpan.Zero);
    }

    private static bool IsStartupAutoSupportDisabled()
    {
        var flag = Environment.GetEnvironmentVariable("SE2_COMBAT_DIRECTOR_NO_AUTO_START_SUPPORT");
        return string.Equals(flag, "1", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsVanillaStandardProfile(CombatDirectorProfile profile) =>
        string.Equals(SerializeCanonicalProfile(profile), CanonicalVanillaProfileJson, StringComparison.Ordinal);

    private static bool HasOnlyVanillaCombatSettings(CombatDirectorProfile profile) =>
        IsVanillaStandardProfile(profile with { Safety = BuiltInCombatPresets.VanillaStandard.Safety });

    private static CombatDirectorProfile CreateCleanSlateVanillaProfile(SafetyGuardSettings preservedSafety) =>
        BuiltInCombatPresets.VanillaStandard with
        {
            Safety = BuiltInCombatPresets.VanillaStandard.Safety with
            {
                AllowInCreativeWorlds = preservedSafety.AllowInCreativeWorlds,
                AutoClearPreviousOnWorldLoad = preservedSafety.AutoClearPreviousOnWorldLoad,
                AutoDeploySupportOnWorldStart = preservedSafety.AutoDeploySupportOnWorldStart
            }
        };

    private void RestoreProfileAfterWarDemoOnGameThread(Session? serverSession)
    {
        var saved = _preWarDemoProfile;
        var wasActivated = _wasSessionActivatedBeforeWarDemo;
        _preWarDemoProfile = null;
        _wasSessionActivatedBeforeWarDemo = false;

        if (saved is null)
        {
            return;
        }

        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var clientSession = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
        var activeServer = serverSession ?? Se2WorldContextScanner.TryGetActiveServerSession(coreScene);

        if (!wasActivated && HasOnlyVanillaCombatSettings(saved))
        {
            RestorePreviousMutationsInternal(activeServer, clientSession, fullResetDirectors: false);
            _npcPatcher.ResetProfileToVanilla();
            _activeProfile = saved;
            _isSessionActivated = _wingmanController.ActiveWingmenCount > 0;
            _hasPendingApply = false;
            return;
        }

        ApplyProfileOnGameThread(saved, persistToDisk: false);
    }

    private void ResetCombatPresetToVanillaPreservingSafetyOnGameThread(Session? serverSession, Session? clientSession)
    {
        var previousName = _activeProfile.ProfileName;
        var cleanVanilla = CreateCleanSlateVanillaProfile(_activeProfile.Safety);
        var hadNonVanillaCombat = !HasOnlyVanillaCombatSettings(_activeProfile) || _snapshots.Count > 0 || _isSessionActivated;

        RestorePreviousMutationsInternal(serverSession, clientSession, fullResetDirectors: true);
        _npcPatcher.ResetProfileToVanilla();
        _activeProfile = cleanVanilla;
        _isSessionActivated = false;
        _isBlockedByCreativeMode = false;
        _loggedCreativeBlockForSession = false;
        _hasPendingApply = false;
        _profileCarriedFromPreviousWorld = false;

        if (hadNonVanillaCombat)
        {
            BridgeDiagnosticsLogger.Info(
                "Coordinator",
                $"[WorldLoad Clean Slate] Reset carried-over combat profile ('{previousName}') back to Vanilla Standard (Safety preferences preserved).");
            try
            {
                SaveActiveProfileToDisk(cleanVanilla);
            }
            catch (Exception ex)
            {
                BridgeDiagnosticsLogger.Warn(
                    "Coordinator",
                    "Could not write Clean-Slate Vanilla Standard profile to active-profile.json on world load.",
                    ex);
            }
        }
    }

    private static string SerializeCanonicalProfile(CombatDirectorProfile profile)
    {
        var normalized = CombatProfileSanitizer.Sanitize(profile) with
        {
            PresetId = BuiltInCombatPresets.VanillaStandard.PresetId,
            ProfileName = BuiltInCombatPresets.VanillaStandard.ProfileName,
            Description = BuiltInCombatPresets.VanillaStandard.Description
        };
        return JsonSerializer.Serialize(normalized, CombatJsonOptions.Default);
    }

    // ── In-Game Tactical Menu (IInGameMenuController) & Clean-Slate Cleanup ─────────────────────

    string IInGameMenuController.PluginVersion => PluginVersionString;

    CombatDirectorProfile IInGameMenuController.GetCurrentProfile() => _activeProfile;

    IReadOnlyList<CombatDirectorProfile> IInGameMenuController.GetAvailablePresets()
    {
        var results = new List<CombatDirectorProfile>(BuiltInCombatPresets.All.Count + 4);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var preset in BuiltInCombatPresets.All)
        {
            results.Add(preset);
            seenIds.Add(preset.PresetId);
        }

        // Also surface any user-created custom presets saved under %LocalAppData%\SE2 Combat Director\presets\.
        try
        {
            var presetsDir = GetPresetsDirectoryPath();
            if (Directory.Exists(presetsDir))
            {
                foreach (var file in Directory.GetFiles(presetsDir, "*.json"))
                {
                    var info = new FileInfo(file);
                    if (info.Length <= 0 || info.Length > MaxStandaloneProfileFileBytes)
                    {
                        continue;
                    }

                    var parsed = JsonSerializer.Deserialize<CombatDirectorProfile>(File.ReadAllText(file, Utf8NoBom), CombatJsonOptions.Default);
                    if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.PresetId) && seenIds.Add(parsed.PresetId))
                    {
                        results.Add(CombatProfileSanitizer.Sanitize(parsed));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("InGameUI", "Could not enumerate custom JSON presets.", ex);
        }

        return results;
    }

    InGameMenuLiveStatus IInGameMenuController.CaptureLiveStatus()
    {
        var threat = ThreatRatingCalculator.Evaluate(_activeProfile);
        return new InGameMenuLiveStatus(
            InWorld: _isWorldFullyReady,
            IsCreativeMode: _isCreativeModeActive,
            IsBlockedByCreativeMode: _isBlockedByCreativeMode,
            ActivePresetId: _activeProfile.PresetId,
            ActiveProfileName: _activeProfile.ProfileName,
            ThreatScore: threat.Score,
            ThreatCodename: threat.Codename,
            HostilesAlive: _npcPatcher.HostilesAliveCount,
            TrackedPluginNpcs: _npcPatcher.TrackedPluginNpcCount,
            CurrentWaveNumber: _waveDirector.CurrentWaveNumber,
            NextWaveCountdownSeconds: _waveDirector.NextWaveCountdownSeconds,
            IsWarDemoActive: _warDemoDirector.IsActive,
            WarDemoCountdownSeconds: _warDemoDirector.CountdownSecondsRemaining,
            WarDemoStage: _warDemoDirector.CurrentStage,
            WarDemoTotalStages: WarDemoDirector.TotalStages,
            WarDemoStatusText: _warDemoDirector.StatusText,
            IsSurroundExplosionsActive: _grenadeSupport.IsSurroundExplosionTestActive,
            SurroundExplosionsRemainingSeconds: _grenadeSupport.SurroundExplosionTestRemainingSeconds,
            IsEvacuationActive: _worldOperationsDirector.EvacuationCountdownSeconds.HasValue,
            EvacuationCountdownSeconds: _worldOperationsDirector.EvacuationCountdownSeconds,
            IsNightVisionActive: _nightStealthController.IsNightVisionActive,
            ActiveWingmenCount: _wingmanController.ActiveWingmenCount,
            WingmanStatusText: _wingmanController.WingmanStatusText,
            RequisitionPoints: _nemesisController.RequisitionPoints);
    }

    (bool Ok, string Message) IInGameMenuController.ApplyProfile(CombatDirectorProfile profile, bool persistToDisk)
    {
        var result = ApplyProfileOnGameThread(profile, persistToDisk);
        return (result.Ok, result.Message ?? result.Error ?? (result.Ok ? "Applied profile." : "Could not apply profile."));
    }

    (bool Ok, string Message) IInGameMenuController.ExecuteAction(string actionName, JsonElement? parameters)
    {
        var result = TryHandleActionOnGameThread(actionName, parameters);
        if (result is null)
        {
            return (false, $"Unknown action '{actionName}'.");
        }

        return (result.Ok, result.Message ?? result.Error ?? (result.Ok ? "Action completed." : "Action failed."));
    }

    (bool Ok, string Message) IInGameMenuController.ToggleWingman()
    {
        var before = _wingmanController.ActiveWingmenCount;
        ToggleWingmanFromHotkeyOnGameThread();
        var after = _wingmanController.ActiveWingmenCount;
        if (before > 0 && after == 0)
        {
            return (true, "Dismissed Valkyrie-1 and disabled auto-respawn.");
        }

        return after > 0
            ? (true, $"Valkyrie-1 deployed and on your six (count={after}).")
            : (false, _isBlockedByCreativeMode ? CreativeModeBlockedMessage : "Could not deploy Valkyrie-1 right now.");
    }

    (bool Ok, string Message) IInGameMenuController.ClearAllPrevious()
    {
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var client = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
        var server = Se2WorldContextScanner.TryGetActiveServerSession(coreScene);
        var player = Se2WorldContextScanner.ResolvePlayerContext(coreScene, client, server);
        return ClearAllPreviousOnGameThread(server, client, player, isWorldLoadAutoSweep: false);
    }

    (bool Ok, string Message) IInGameMenuController.ResetToVanilla()
    {
        var result = ResetAllOnGameThread(clearActiveProfileToVanilla: true);
        return (result.Ok, result.Message ?? "Reset all settings to Vanilla Standard.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private InGameUiHost EnsureInGameUiHost()
    {
        if (_inGameUiHost is not null)
        {
            return _inGameUiHost;
        }

        var view = new InGameTacticalMenuView(this, () => _inGameUiHost?.Close());
        var host = new InGameUiHost(() => view.BuildRoot());
        host.Opened += view.StartLiveRefresh;
        host.Closed += view.StopLiveRefresh;
        _inGameMenuView = view;
        _inGameUiHost = host;
        return host;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ToggleInGameMenuFromHotkeyOnGameThread()
    {
        var isNowOpen = EnsureInGameUiHost().Toggle();
        BridgeDiagnosticsLogger.Info("Hotkeys", $"F3 (In-Game Menu): isOpen={isNowOpen}.");
    }

    private (bool Ok, string Message) ClearAllPreviousOnGameThread(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        bool isWorldLoadAutoSweep)
    {
        if (serverSession is null || serverSession.IsUnloading)
        {
            return (false, "Load into a Space Engineers 2 world before clearing previous battles.");
        }

        if (_warDemoDirector.IsActive)
        {
            _warDemoDirector.Stop(serverSession);
        }

        _grenadeSupport.StopSurroundExplosionTest();
        _worldOperationsDirector.CancelEvacuationNow();
        _nemesisController.ClearTrackedState(serverSession);

        var despawnedNpcs = _npcPatcher.DespawnPluginNpcs(serverSession) +
                            _npcPatcher.SweepOrphanedSavedPluginNpcs(serverSession);
        _wingmanController.ReconcileOrphanedWingmen(serverSession);
        _supplyDropController.Reset(serverSession);
        _gridCaptureController.Reset(serverSession);
        _worldOperationsDirector.Reset(serverSession);
        _baseEscalationDirector.Reset(serverSession);
        _waveDirector.Reset();
        _ambushDirector.Reset();
        _paratrooperController.Reset();
        _bossController.Reset();

        var clearedPlanets = _smokeAndWeatherDirector.ClearWeather(serverSession);
        var removedSmoke = _smokeAndWeatherDirector.RemoveAllSmokeAndEffects(serverSession);
        var sweptSavedGrids = SweepOrphanedPluginEncounterGrids(serverSession, player);
        var sweptGps = Se2GpsHelper.RemoveOrphanedEncounterMarkers(serverSession);

        // Re-arm active profile mode directors after resetting battlefield entities/timers so clicking
        // "Clear All Previous" mid-session clears active combat without silently disabling enabled profile modes.
        if (_isSessionActivated && !_isBlockedByCreativeMode && !_hasPendingApply)
        {
            _waveDirector.Apply(_activeProfile.Modes.Waves, _rng);
            _ambushDirector.Apply(_activeProfile.Modes.Ambush, _rng);
            _paratrooperController.Apply(_activeProfile.Modes.Paratroopers);
            _bossController.Apply(_activeProfile.Modes.Boss, _rng);
            _supplyDropController.Apply(_activeProfile.Modes.SupplyDrops, _rng);
            _gridCaptureController.Apply(_activeProfile.Operations.GridCapture);
            _worldOperationsDirector.Apply(_activeProfile.Operations, _rng, _activeProfile.Loot);
            _baseEscalationDirector.Apply(_activeProfile.Operations.BaseEscalation);
        }

        var gpsSuffix = sweptGps > 0 ? $" ({sweptGps} stale GPS marker(s) removed)" : string.Empty;
        var summary = $"Clean Slate: cleared {despawnedNpcs} NPC(s), {sweptSavedGrids} leftover encounter grid(s), {removedSmoke} smoke/effect(s), and weather across {clearedPlanets} planet(s){gpsSuffix}.";
        BridgeDiagnosticsLogger.Info(
            "Coordinator",
            isWorldLoadAutoSweep ? $"[WorldLoad Clean Slate] {summary}" : summary);

        if (!isWorldLoadAutoSweep || despawnedNpcs > 0 || sweptSavedGrids > 0 || removedSmoke > 0)
        {
            ShowInGameHudNotification(
                sweptSavedGrids > 0 || despawnedNpcs > 0
                    ? $"Combat Director Clean Slate: cleared {despawnedNpcs} NPC(s) & {sweptSavedGrids} leftover grid(s)."
                    : "Combat Director: Clean Slate complete.",
                NotificationType.Info);
        }

        return (true, summary);
    }

    private static int SweepOrphanedPluginEncounterGrids(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player)
    {
        var swept = 0;
        try
        {
            var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
            var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
            var grids = Se2WorldContextScanner.CollectWorldGridCandidates(
                coreScene,
                serverSession,
                player.PlayerPosition,
                ownership,
                player.LocalOwnerId);
            foreach (var grid in grids)
            {
                // Safety invariant: NEVER delete any grid owned or captured by the local player.
                var hasPluginDebugTag = grid.Entity?.DebugName?.StartsWith("CD_", StringComparison.OrdinalIgnoreCase) == true;
                var isKinematicSplitDebris = ProceduralEncounterGridFactory.IsOrphanedKinematicSplitDebris(grid.Entity);
                if (grid.IsOwnedByLocalPlayer || (!hasPluginDebugTag && !isKinematicSplitDebris && !IsKnownPluginEncounterGridName(grid.DisplayName)))
                {
                    continue;
                }

                if (Se2DefinitionHelper.SafeCloseServerEntity(serverSession, grid.Entity))
                {
                    swept++;
                }
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Coordinator", "Error while sweeping orphaned plugin encounter grids.", ex);
        }

        return swept;
    }

    private static bool IsKnownPluginEncounterGridName(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return false;
        }

        var name = displayName.Trim();
        return name.StartsWith("CD_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Supply Air-Drop", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Crashed Supply Pod", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Derelict Recon Satellite", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Renegade Command Bunker", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Downed SPERA Shuttle", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Raider Drop Pod", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Renegade Convoy", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("SPERA Convoy", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Contested Supply", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolvePluginVersion()
    {
        var asm = typeof(CombatDirectorCoordinator).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plusIdx = info.IndexOf('+');
            return plusIdx > 0 ? info[..plusIdx] : info;
        }

        return asm.GetName().Version?.ToString(3) ?? "1.3.0";
    }
}
