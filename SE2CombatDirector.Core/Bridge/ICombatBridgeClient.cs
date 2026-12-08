using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;

namespace SE2CombatDirector.Core.Bridge;

/// <summary>
/// Result of probing <c>GET /health</c> on the companion plugin loopback server.
/// </summary>
public sealed record BridgeHealthCheckResult(
    bool IsReachable,
    bool GameReady,
    string? PluginVersion,
    string? Phase,
    string? AppDataPath,
    string? LogPath,
    int? StatusCode = null,
    string? ErrorMessage = null,
    BridgeCapabilitiesDto? Capabilities = null);

/// <summary>
/// Result of fetching <c>GET /api/v1/telemetry</c> from the running SE2 companion plugin.
/// </summary>
public sealed record BridgeTelemetryResult(
    bool Succeeded,
    CombatTelemetrySnapshot? Snapshot,
    int? StatusCode = null,
    string? ErrorMessage = null);

/// <summary>
/// Pure .NET 10 loopback HTTP client communicating with <c>SE2CombatDirectorBridge</c> (<c>127.0.0.1:58422</c>).
/// </summary>
public interface ICombatBridgeClient
{
    CombatBridgeClientOptions CurrentOptions { get; }

    /// <summary>
    /// Indicates whether <see cref="CurrentOptions"/> currently holds an explicit manual Bearer token
    /// override (as opposed to an auto-discovered environment, launcher, or <c>bridge.token</c> session token).
    /// </summary>
    bool HasExplicitBearerTokenOverride => !string.IsNullOrWhiteSpace(CurrentOptions.BearerToken);

    void Configure(CombatBridgeClientOptions options);

    /// <summary>
    /// Registers a per-launch session Bearer token minted by the launcher without treating it
    /// as a manual user override (allowing automatic <c>bridge.token</c> rotation on <c>HTTP 401</c>
    /// if SE2 later restarts standalone).
    /// </summary>
    void SetLaunchSessionToken(string? bearerToken) { }

    Task<BridgeHealthCheckResult> ProbeHealthAsync(CancellationToken cancellationToken = default);

    Task<BridgeTelemetryResult> GetTelemetryAsync(CancellationToken cancellationToken = default);

    Task<BridgeCampaignStateResponse> GetCampaignStateAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new BridgeCampaignStateResponse { Ok = false, Error = "Campaign endpoint not implemented by stub." });

    Task<BridgeProfileStateResponse> GetActiveBridgeProfileAsync(CancellationToken cancellationToken = default);

    Task<BridgeOperationResponse> ApplyProfileAsync(
        CombatDirectorProfile profile,
        bool persistToDisk = true,
        CancellationToken cancellationToken = default);

    Task<BridgeOperationResponse> ResetToVanillaAsync(CancellationToken cancellationToken = default);

    Task<BridgeActionResponse> InvokeActionAsync(
        string actionName,
        object? parameters = null,
        CancellationToken cancellationToken = default);

    Task<BridgeActionResponse> RunSpikeProbeAsync(
        string testId,
        object? parameters = null,
        CancellationToken cancellationToken = default);
}
