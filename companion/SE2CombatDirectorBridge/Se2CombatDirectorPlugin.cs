namespace SE2CombatDirectorBridge;

using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Keen.VRage.Core;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Library.Utils;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Contracts.Serialization;

/// <summary>
/// Space Engineers 2 <see cref="IPlugin"/> entry point for <c>SE2CombatDirectorBridge</c>.
/// Loopback HTTP (<c>127.0.0.1:58422</c>), authentication (env token → Steam-relaunch handoff → opt-in →
/// <c>bridge.token</c>), the SE2 lifecycle (bootstrapper guard, ready/exit, definition-set events) and game-thread
/// dispatch are provided by <c>SE2-ProtoBridge-Core</c> (<see cref="Se2PluginLifecycleHost"/>). This class wires those to
/// <see cref="CombatDirectorCoordinator"/>, loads standalone configuration from
/// <c>%LocalAppData%\SE2 Combat Director\active-profile.json</c>, executes all engine mutations strictly on
/// <see cref="VRageCore.UpdateQueue"/>, and restores snapshotted vanilla definitions on reset, definition-set pop and unload.
/// </summary>
public sealed class Se2CombatDirectorPlugin : IPlugin, IDisposable
{
    /// <summary>
    /// Kit options. Values mirror <see cref="BridgeProtocolConstants"/> so the desktop app, launch scripts and docs keep working:
    /// env vars <c>SE2_COMBAT_DIRECTOR_PORT / _TOKEN / _ALLOW_UNAUTHENTICATED</c>, <c>%LocalAppData%\SE2 Combat Director\</c>,
    /// <c>logs\bridge.log</c>, <c>bridge-session.json</c> (180 s), <c>bridge.token</c>, port 58422.
    /// </summary>
    private static readonly BridgeCoreOptions BridgeOptions = new()
    {
        EnvPrefix = "SE2_COMBAT_DIRECTOR",
        AppDataFolderName = BridgeProtocolConstants.AppDataFolderName,
        DefaultPort = BridgeProtocolConstants.DefaultPort,
        LogFileName = BridgeProtocolConstants.DefaultBridgeLogFileName,
        LaunchHandoffFileName = BridgeProtocolConstants.LaunchHandoffFileName,
        LaunchHandoffMaxAgeSeconds = BridgeProtocolConstants.LaunchHandoffMaxAgeSeconds,
        MaxBodyBytes = 4 * 1024 * 1024,
    };

    private Se2PluginLifecycleHost? _host;
    private CombatDirectorCoordinator? _coordinator;
#if DEBUG || INCLUDE_PHASE0_SPIKE
    private Phase0SpikeRunner? _spikeRunner;
#endif
    private int _disposed;

    public Se2CombatDirectorPlugin()
    {
        // Point the kit logger at %LocalAppData%\SE2 Combat Director\logs\bridge.log before anything logs.
        BridgeDiagnosticsLogger.Configure(BridgeOptions);

        try
        {
            if (Singleton<VRageCore>.Instance is null)
            {
                // SE2 bootstrapper pass before VRageCore exists: build nothing, bind nothing.
                return;
            }

            _coordinator = new CombatDirectorCoordinator(Se2PluginLifecycleHost.TryEnqueueOnGameThreadDelayed);
            _coordinator.Initialize();
#if DEBUG || INCLUDE_PHASE0_SPIKE
            _spikeRunner = new Phase0SpikeRunner(
                Se2PluginLifecycleHost.TryEnqueueOnGameThread,
                Se2PluginLifecycleHost.TryEnqueueOnGameThreadDelayed);
#endif

            var router = new CombatBridgeRouter(
                getHealth: () => _coordinator.BuildHealthResponse(
                    _host?.BoundPort ?? BridgeProtocolConstants.DefaultPort,
                    Se2PluginLifecycleHost.TryGetAppDataPath(),
                    _host?.IsGameReady ?? false),
                getProfileAsync: _ => Task.FromResult(_coordinator.GetProfileState()),
                applyProfileAsync: ApplyProfileAsync,
                getTelemetryAsync: GetTelemetryAsync,
                runSpikeTestAsync: RunActionOrSpikeAsync,
                resetAsync: ResetAsync,
                getCampaignAsync: GetCampaignAsync);

            _host = new Se2PluginLifecycleHost(
                BridgeOptions,
                router.HandleAsync,
                onGameReadyOnGameThread: OnGameReady,
                onDefinitionSetPushed: OnDefinitionSetPushed,
                onBeforeDefinitionSetPopped: OnBeforeDefinitionSetPopped,
                onApplicationExiting: OnApplicationExiting);

            // Start only now that every field the router/callbacks touch is assigned.
            _host.Start();
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Error("CombatDirectorPlugin", "Failed to initialize Se2CombatDirectorPlugin.", ex);
            try
            {
                _host?.Dispose();
            }
            catch
            {
                // Teardown must never throw into SE2.
            }
        }
    }

    private void OnGameReady()
    {
        _coordinator?.OnDefinitionSetPushedOnGameThread();
        BridgeDiagnosticsLogger.Info("CombatDirectorPlugin", "SE2 application ready; Combat Director bridge listening in Vanilla Standby mode.");
    }

    private void OnDefinitionSetPushed()
    {
        if (_coordinator?.OnDefinitionSetPushedOnGameThread() == true)
        {
            BridgeDiagnosticsLogger.Info("CombatDirectorPlugin", "DefinitionManager DefinitionSetPushed observed; scheduled coalesced profile re-apply.");
        }
    }

    private void OnBeforeDefinitionSetPopped()
    {
        BridgeDiagnosticsLogger.Info("CombatDirectorPlugin", "DefinitionManager BeforeDefinitionSetPopped observed; restoring vanilla definitions.");
        _coordinator?.OnBeforeDefinitionSetPoppedOnGameThread();
    }

    private Task<BridgeOperationResponse> ApplyProfileAsync(
        CombatDirectorProfile profile,
        bool persistToDisk,
        CancellationToken ct) =>
        RunOnGameThreadAsync(
            () => _coordinator?.ApplyProfileOnGameThread(profile, persistToDisk)
                  ?? new BridgeOperationResponse { Ok = false, Error = "CombatDirectorCoordinator unavailable." },
            err => new BridgeOperationResponse { Ok = false, Error = err },
            ct);

    private Task<object> GetTelemetryAsync(CancellationToken ct) =>
        RunOnGameThreadAsync<object>(
            () =>
            {
                if (_coordinator is not null)
                {
#if DEBUG || INCLUDE_PHASE0_SPIKE
                    return _coordinator.BuildTelemetryOnGameThread(
                        _spikeRunner?.TrackedSpikeNpcCount,
                        _spikeRunner?.ActiveSmokeCount ?? 0);
#else
                    return _coordinator.BuildTelemetryOnGameThread(null, 0);
#endif
                }

                return new CombatTelemetrySnapshot { Ok = false, Error = "Coordinator unavailable." };
            },
            ct);

    private Task<BridgeCampaignStateResponse> GetCampaignAsync(CancellationToken ct) =>
        RunOnGameThreadAsync(
            () => _coordinator?.BuildCampaignStateOnGameThread()
                  ?? new BridgeCampaignStateResponse { Ok = false, Error = "Coordinator unavailable." },
            err => new BridgeCampaignStateResponse { Ok = false, Error = err },
            ct);

    private Task<object> RunActionOrSpikeAsync(string id, JsonElement? args, CancellationToken ct) =>
        RunOnGameThreadAsync<object>(
            () =>
            {
                if (_coordinator?.TryHandleActionOnGameThread(id, args) is { } actionResult)
                {
                    return actionResult;
                }

#if DEBUG || INCLUDE_PHASE0_SPIKE
#if !DEBUG
                var spikeFlag = Environment.GetEnvironmentVariable("SE2_COMBAT_DIRECTOR_ENABLE_SPIKE");
                var spikeEnabled = string.Equals(spikeFlag, "1", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(spikeFlag, "true", StringComparison.OrdinalIgnoreCase);
                if (!spikeEnabled)
                {
                    return new BridgeActionResponse
                    {
                        Ok = false,
                        Action = id,
                        Error = $"Unknown Combat Director action '{id}'."
                    };
                }
#endif

                return _spikeRunner?.RunSpikeTestOnGameThread(id, args)
                       ?? new { ok = false, error = "Spike runner unavailable." };
#else
                return new BridgeActionResponse
                {
                    Ok = false,
                    Action = id,
                    Error = $"Unknown Combat Director action '{id}'."
                };
#endif
            },
            ct);

    private Task<object> ResetAsync(CancellationToken ct) =>
        RunOnGameThreadAsync<object>(ResetAllCombinedOnGameThread, ct);

    private BridgeOperationResponse ResetAllCombinedOnGameThread()
    {
        var coordReset = _coordinator?.ResetAllOnGameThread(clearActiveProfileToVanilla: true);
        var spikeDespawned = 0;
        var spikeSmokeRemoved = 0;
        var spikeRestored = 0;

#if DEBUG || INCLUDE_PHASE0_SPIKE
        if (_spikeRunner is not null)
        {
            var spikeObj = _spikeRunner.ResetAllOnGameThread();
            var spikeType = spikeObj.GetType();
            if (spikeType.GetProperty("despawnedNpcs")?.GetValue(spikeObj) is int sd) spikeDespawned = sd;
            if (spikeType.GetProperty("removedSmoke")?.GetValue(spikeObj) is int ss) spikeSmokeRemoved = ss;
            if (spikeType.GetProperty("restoredFields")?.GetValue(spikeObj) is int sr) spikeRestored = sr;
        }
#endif

        return coordReset is null
            ? new BridgeOperationResponse { Ok = true, RestoredFields = spikeRestored, DespawnedNpcs = spikeDespawned, RemovedSmoke = spikeSmokeRemoved }
            : coordReset with
            {
                RestoredFields = coordReset.RestoredFields + spikeRestored,
                DespawnedNpcs = coordReset.DespawnedNpcs + spikeDespawned,
                RemovedSmoke = coordReset.RemovedSmoke + spikeSmokeRemoved
            };
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the SE2 game thread via the kit (bounded 10 s timeout; late work is skipped, never run off-thread).
    /// </summary>
    private Task<T> RunOnGameThreadAsync<T>(Func<T> work, Func<string, T> onError, CancellationToken ct) =>
        _host is null
            ? Task.FromResult(onError("Bridge host is not running."))
            : _host.RunOnGameThreadAsync(work, onError, ct);

    private Task<object> RunOnGameThreadAsync<T>(Func<T> work, CancellationToken ct)
        where T : notnull =>
        RunOnGameThreadAsync<object>(
            () => work(),
            err => new { ok = false, error = err },
            ct);

    private void OnApplicationExiting()
    {
        try
        {
            // Restore in-memory definitions without wiping %LocalAppData%\SE2 Combat Director\active-profile.json
            // (preserving the user's active profile across Steam's automatic relaunch and normal game exits).
            _coordinator?.ResetAllOnGameThread(clearActiveProfileToVanilla: false);
#if DEBUG || INCLUDE_PHASE0_SPIKE
            _spikeRunner?.ResetAllOnGameThread();
#endif
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("CombatDirectorPlugin", "Reset during application exit failed.", ex);
        }

        DisposeCoordinator();
    }

    private void DisposeCoordinator()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _coordinator?.Dispose();
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("CombatDirectorPlugin", "Disposing the coordinator failed.", ex);
        }
    }

    public void Dispose()
    {
        try
        {
            _host?.Dispose();
        }
        catch
        {
            // Teardown must never throw into SE2.
        }

        DisposeCoordinator();
    }
}
