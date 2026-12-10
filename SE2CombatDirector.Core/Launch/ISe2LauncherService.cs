using System.Diagnostics;
using SE2CombatDirector.Contracts;

namespace SE2CombatDirector.Core.Launch;

/// <summary>
/// Parameters for launching Space Engineers 2 with the <c>SE2CombatDirectorBridge</c> plugin enabled (Decision D3).
/// </summary>
public sealed record Se2LaunchRequest(
    int Port = BridgeProtocolConstants.DefaultPort,
    string? BearerToken = null,
    string? Se2InstallDirOverride = null,
    string? PluginDllPathOverride = null,
    string BuildConfiguration = "Release");

/// <summary>
/// Categorized reason a launch attempt did not start Space Engineers 2, enabling targeted gamer-friendly recovery (<c>R-01</c>, <c>R-06</c>).
/// </summary>
public enum Se2LaunchFailureKind
{
    None = 0,
    InvalidToken = 1,
    Se2NotFound = 2,
    PluginMissingUnextractedZip = 3,
    PluginMissing = 4,
    ProcessFailed = 5,
    Se2AlreadyRunningWithoutPlugin = 6
}

/// <summary>
/// Outcome of attempting to launch Space Engineers 2 with the companion plugin.
/// </summary>
public sealed record Se2LaunchResult(
    bool Launched,
    int Port,
    string BearerToken,
    string? ExecutablePath,
    string? PluginDllPath,
    string StatusMessage,
    string? ErrorMessage = null,
    Se2LaunchFailureKind FailureKind = Se2LaunchFailureKind.None,
    IReadOnlyList<string>? LoadedPluginDllPaths = null);

/// <summary>
/// Abstraction over <see cref="Process.Start(ProcessStartInfo)"/> for testable process launching.
/// </summary>
public interface IProcessLauncher
{
    bool Start(ProcessStartInfo startInfo);
}

/// <summary>
/// Resolves Space Engineers 2 and <c>SE2CombatDirectorBridge.dll</c> paths, participates in the shared
/// <c>%LocalAppData%\SE2-ProtoBridge\plugins.json</c> co-launch registry, and launches SE2 with <c>-plugins:</c>
/// and per-launch loopback authentication environment variables.
/// </summary>
public interface ISe2LauncherService
{
    string? TryResolveSe2ExecutablePath(string? installDirOverride = null);

    string? TryResolvePluginDllPath(string? pluginDllPathOverride = null, string buildConfiguration = "Release");

    Task<Se2LaunchResult> LaunchAsync(Se2LaunchRequest? request = null, CancellationToken cancellationToken = default);

    bool TryRegisterCompanionPlugin(
        string? pluginDllPathOverride = null,
        int? defaultPort = null,
        string buildConfiguration = "Release") => false;

    bool IsSe2ProcessRunning() => false;

    IReadOnlyList<CompanionRegisteredPlugin> GetRegisteredCompanionPlugins() => [];

    bool IsCompanionPluginCoLaunchEnabled() => true;

    bool TrySetCompanionPluginCoLaunchEnabled(
        bool enabled,
        string? pluginDllPathOverride = null,
        int? defaultPort = null,
        string buildConfiguration = "Release") => false;
}
