using SE2CombatDirector.Contracts.Protocol;

namespace SE2CombatDirector.Core.Launch;

/// <summary>
/// Persists the desktop launcher's active per-launch Bearer token (<c>launch-session.json</c>)
/// so restarting the desktop app after a crash or close can reconnect to an already-running
/// SE2 instance whose one-shot Steam-relaunch handoff (<c>bridge-session.json</c>) was already consumed.
/// </summary>
public interface ILaunchSessionTokenStore
{
    string SessionFilePath { get; }

    void SaveSession(int port, string bearerToken);

    BridgeLaunchHandoff? TryReadSession(int port);

    void ClearSession();
}
