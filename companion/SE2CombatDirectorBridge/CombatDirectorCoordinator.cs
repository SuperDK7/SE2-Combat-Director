namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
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
using Keen.VRage.Game.Client.Effects.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Contracts.Serialization;
using SE2CombatDirector.Contracts.Threat;
using SE2CombatDirector.Contracts.Validation;

/// <summary>
/// Central Phase 2/3 game-thread orchestrator coordinating standalone profile persistence
/// (<c>%LocalAppData%\SE2 Combat Director\active-profile.json</c>), strict <c>P0-12</c> patch ordering
/// (<see cref="PlayerDefinitionPatcher"/> -&gt; <see cref="NpcDefinitionPatcher"/> -&gt; <see cref="LootDropPatcher"/>),
/// Phase 3 combat directors (<see cref="WaveDirector"/>, <see cref="AmbushDirector"/>,
/// <see cref="ParatrooperController"/>, <see cref="BossController"/>, <see cref="SmokeAndWeatherDirector"/>,
/// <see cref="GrenadeSupport"/>), definition-set reload survival, session unload cleanup, telemetry, and full vanilla reset.
/// </summary>
internal sealed class CombatDirectorCoordinator
{
    private static readonly TimeSpan RuntimeTickInterval = TimeSpan.FromMilliseconds(500);
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly string PluginVersionString = ResolvePluginVersion();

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
    private readonly Func<Action, TimeSpan, bool> _tryEnqueueDelayed;
    private readonly Random _rng = new();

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
    private Session? _lastServerSession;
    private Session? _autoGrantedLoadoutServerSession;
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

    /// <summary>
    /// Starts the coordinator in dormant Vanilla Standby mode so co-launched or fresh SE2 sessions
    /// never spawn wingmen, loadouts, or NPCs until the user explicitly clicks Apply Live or invokes a live action.
    /// </summary>
    public void Initialize()
    {
        _activeProfile = BuiltInCombatPresets.VanillaStandard;
        _isSessionActivated = false;
        _isCreativeModeActive = false;
        _isBlockedByCreativeMode = false;
        _loggedCreativeBlockForSession = false;
        _hasPendingApply = false;
        BridgeDiagnosticsLogger.Info(
            "Coordinator",
            "Initialized in Vanilla Standby mode — waiting for explicit Apply Live or live action from Combat Director.");
        EnsureRuntimeLoopScheduled();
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
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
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

            var baseDemoProfile = requestedDemoProfile ?? BuiltInCombatPresets.CreateWarDemoProfile();
            if (requestedDemoProfile is null)
            {
                // Preserve the user's configured 360-degree explosion interval and Creative preference when launching War Demo.
                baseDemoProfile = baseDemoProfile with
                {
                    Grenades = baseDemoProfile.Grenades with
                    {
                        SurroundExplosionTestIntervalSeconds = _activeProfile.Grenades.SurroundExplosionTestIntervalSeconds
                    },
                    Safety = baseDemoProfile.Safety with
                    {
                        AllowInCreativeWorlds = allowCreativeForDemo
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
                Safety = rolled.Safety with { AllowInCreativeWorlds = allowCreative }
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
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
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
        _npcPatcher.PluginNpcsCleared -= OnPluginNpcsCleared;
    }

    private void OnPluginNpcsCleared()
    {
        _paratrooperController.ClearTrackedState();
        _bossController.ClearTrackedState();
        _grenadeSupport.ClearTrackedState(null);
        _nemesisController.ClearTrackedState(null);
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
                _lastServerSession = null;
                _autoGrantedLoadoutServerSession = null;
                _worldReadyCandidateSinceUtc = null;
                _isWorldFullyReady = false;
                _isWorldLoading = false;
                _isCreativeModeActive = false;
                _isBlockedByCreativeMode = false;
                _loggedCreativeBlockForSession = false;
                _worldReadinessStatus = "Main Menu";
                _hasPendingApply = _isSessionActivated;
            }

            var player = Se2WorldContextScanner.ResolvePlayerContext(coreScene, clientSession, serverSession);
            var dm = Singleton<DefinitionManager>.Instance;
            var worldReady = UpdateAndEvaluateWorldReadiness(coreScene, clientSession, serverSession, player, dm);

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

                _lastPlayerPilotingGrid = player.PilotedGrid is not null;
                _playerPatcher.TickHealthRegen(serverSession, player, _activeProfile.Player);
                _npcPatcher.ProcessRuntimeTick(serverSession, player, _rng);
                _lootPatcher.ProcessRuntimeTick(serverSession, _rng);
                _smokeAndWeatherDirector.ProcessRuntimeTick(serverSession, clientSession, player, _rng);
                _grenadeSupport.ProcessRuntimeTick(serverSession, clientSession, player, _activeProfile, _rng, suppressNewThrows: _warDemoDirector.IsInCooldownPhase);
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

    private static string ResolvePluginVersion()
    {
        var asm = typeof(CombatDirectorCoordinator).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plusIdx = info.IndexOf('+');
            return plusIdx > 0 ? info[..plusIdx] : info;
        }

        return asm.GetName().Version?.ToString(3) ?? "1.2.1";
    }
}
