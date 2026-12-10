namespace SE2CombatDirector.Core.Launch;

/// <summary>
/// Snapshot of a companion plugin entry stored in the shared user-local SE2-ProtoBridge co-launch registry
/// (<c>%LocalAppData%\SE2-ProtoBridge\plugins.json</c>), enriched with live <see cref="DllExists"/> status.
/// </summary>
public sealed record CompanionRegisteredPlugin(
    string PluginId,
    string AppName,
    string DllPath,
    int? DefaultPort,
    bool Enabled,
    DateTimeOffset UpdatedUtc,
    bool DllExists);

/// <summary>
/// Injectable abstraction over the shared user-local <c>%LocalAppData%\SE2-ProtoBridge\plugins.json</c> manifest,
/// wire- and mutex-compatible with <c>SE2-ProtoBridge-Core</c>'s <c>BridgePluginRegistry</c>.
/// </summary>
public interface ICompanionPluginRegistry
{
    CompanionRegisteredPlugin RegisterOrUpdatePlugin(
        string pluginId,
        string appName,
        string dllPath,
        int? defaultPort = null,
        bool enabled = true,
        DateTimeOffset? updatedUtc = null);

    bool SetPluginEnabled(
        string pluginId,
        bool enabled,
        DateTimeOffset? updatedUtc = null);

    bool UnregisterPlugin(string pluginId);

    IReadOnlyList<CompanionRegisteredPlugin> GetRegisteredPlugins();

    IReadOnlyList<string> ResolveLaunchPluginDllPaths(
        string primaryPluginDllPath,
        int? primaryPort = null);
}
