using SE2CombatDirector.Contracts.Protocol;

namespace SE2CombatDirector.Core.Launch;

/// <summary>
/// Persists a short-lived, user-local launch handoff (<c>bridge-session.json</c>) so Steam's automatic
/// process relaunch preserves loopback Bearer token authentication across restarts.
/// </summary>
public interface IBridgeLaunchHandoffStore
{
    string HandoffFilePath { get; }

    void WriteHandoff(int port, string bearerToken);

    BridgeLaunchHandoff? TryConsumeFreshHandoff();

    void ClearHandoff();
}
