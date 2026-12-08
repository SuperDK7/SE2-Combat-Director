using SE2CombatDirector.Contracts;

namespace SE2CombatDirector.Core.Bridge;

/// <summary>
/// Loopback endpoint and authentication options for <see cref="ICombatBridgeClient"/>.
/// </summary>
public sealed record CombatBridgeClientOptions(
    string BaseUrl = BridgeProtocolConstants.DefaultBaseUrl,
    string? BearerToken = null,
    int TimeoutSeconds = 15,
    int ProbeTimeoutMilliseconds = 1500);
