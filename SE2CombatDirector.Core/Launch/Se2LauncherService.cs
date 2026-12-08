using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using SE2CombatDirector.Contracts;

namespace SE2CombatDirector.Core.Launch;

/// <summary>
/// Default process starter backed by <see cref="Process.Start(ProcessStartInfo)"/>.
/// </summary>
public sealed class SystemProcessLauncher : IProcessLauncher
{
    public bool Start(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        using var process = Process.Start(startInfo);
        return process is not null;
    }
}

/// <summary>
/// Launches Space Engineers 2 with <c>-plugins:"...\SE2CombatDirectorBridge.dll"</c> and injects
/// <c>SE2_COMBAT_DIRECTOR_PORT</c> and <c>SE2_COMBAT_DIRECTOR_TOKEN</c> via the child process environment (Decision D3).
/// </summary>
public sealed class Se2LauncherService : ISe2LauncherService
{
    public const string DefaultSteamInstallDirectory = @"C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers2";
    private const string Se2ExeRelativePath = @"Game2\SpaceEngineers2.exe";
    private const string PluginDllFileName = "SE2CombatDirectorBridge.dll";

    private readonly IProcessLauncher _processLauncher;
    private readonly Func<string, bool> _fileExists;
    private readonly bool _usesRealFileSystem;
    private readonly string _appBaseDirectory;
    private readonly IBridgeLaunchHandoffStore? _handoffStore;
    private readonly ILaunchSessionTokenStore? _launchSessionTokenStore;

    public Se2LauncherService(
        IProcessLauncher processLauncher,
        Func<string, bool>? fileExists = null,
        string? appBaseDirectoryOverride = null,
        IBridgeLaunchHandoffStore? handoffStore = null,
        ILaunchSessionTokenStore? launchSessionTokenStore = null)
    {
        _processLauncher = processLauncher ?? throw new ArgumentNullException(nameof(processLauncher));
        _usesRealFileSystem = fileExists is null;
        _fileExists = fileExists ?? File.Exists;
        _appBaseDirectory = string.IsNullOrWhiteSpace(appBaseDirectoryOverride)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(appBaseDirectoryOverride);
        _handoffStore = handoffStore;
        _launchSessionTokenStore = launchSessionTokenStore;
    }

    public string? TryResolveSe2ExecutablePath(string? installDirOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(installDirOverride))
        {
            var trimmed = installDirOverride.Trim().Trim('"');
            if (trimmed.EndsWith("SpaceEngineers2.exe", StringComparison.OrdinalIgnoreCase))
            {
                return _fileExists(trimmed) ? trimmed : null;
            }

            var fromOverride = Path.Combine(trimmed.TrimEnd('\\', '/'), Se2ExeRelativePath);
            return _fileExists(fromOverride) ? fromOverride : null;
        }

        var defaultPath = Path.Combine(DefaultSteamInstallDirectory, Se2ExeRelativePath);
        return _fileExists(defaultPath) ? defaultPath : null;
    }

    public string? TryResolvePluginDllPath(string? pluginDllPathOverride = null, string buildConfiguration = "Release")
    {
        if (!string.IsNullOrWhiteSpace(pluginDllPathOverride))
        {
            var explicitPath = Path.GetFullPath(pluginDllPathOverride.Trim().Trim('"'));
            return _fileExists(explicitPath) ? explicitPath : null;
        }

        var besideApp = Path.Combine(_appBaseDirectory, PluginDllFileName);
        if (_fileExists(besideApp))
        {
            return besideApp;
        }

        var preferredConfig = string.IsNullOrWhiteSpace(buildConfiguration) ? "Release" : buildConfiguration.Trim();
        var configs = preferredConfig.Equals("Debug", StringComparison.OrdinalIgnoreCase)
            ? new[] { "Debug", "Release" }
            : new[] { preferredConfig, "Debug" };

        var current = new DirectoryInfo(_appBaseDirectory);
        for (var depth = 0; depth < 8 && current is not null; depth++)
        {
            string? bestCandidate = null;
            var bestWriteUtc = DateTime.MinValue;

            foreach (var cfg in configs)
            {
                var candidate = Path.Combine(
                    current.FullName,
                    "companion",
                    "SE2CombatDirectorBridge",
                    "bin",
                    cfg,
                    "net9.0",
                    PluginDllFileName);
                if (!_fileExists(candidate))
                {
                    continue;
                }

                if (!_usesRealFileSystem)
                {
                    return candidate;
                }

                var writeUtc = File.GetLastWriteTimeUtc(candidate);
                if (bestCandidate is null || writeUtc > bestWriteUtc)
                {
                    bestCandidate = candidate;
                    bestWriteUtc = writeUtc;
                }
            }

            if (bestCandidate is not null)
            {
                return bestCandidate;
            }

            current = current.Parent;
        }

        return null;
    }

    public Task<Se2LaunchResult> LaunchAsync(Se2LaunchRequest? request = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var req = request ?? new Se2LaunchRequest();

        var port = req.Port is > 0 and <= 65535
            ? req.Port
            : BridgeProtocolConstants.DefaultPort;

        var token = GenerateOrValidateToken(req.BearerToken, out var tokenError);
        if (tokenError is not null)
        {
            return Task.FromResult(new Se2LaunchResult(
                Launched: false,
                Port: port,
                BearerToken: string.Empty,
                ExecutablePath: null,
                PluginDllPath: null,
                StatusMessage: tokenError,
                ErrorMessage: tokenError));
        }

        var exePath = TryResolveSe2ExecutablePath(req.Se2InstallDirOverride);
        if (exePath is null)
        {
            const string msg = "Could not locate SpaceEngineers2.exe. Configure your Steam Space Engineers 2 installation path.";
            return Task.FromResult(new Se2LaunchResult(
                Launched: false,
                Port: port,
                BearerToken: token,
                ExecutablePath: null,
                PluginDllPath: null,
                StatusMessage: msg,
                ErrorMessage: msg));
        }

        var pluginDllPath = TryResolvePluginDllPath(req.PluginDllPathOverride, req.BuildConfiguration);
        if (pluginDllPath is null)
        {
            const string msg = "Could not locate SE2CombatDirectorBridge.dll. Build companion\\SE2CombatDirectorBridge first.";
            return Task.FromResult(new Se2LaunchResult(
                Launched: false,
                Port: port,
                BearerToken: token,
                ExecutablePath: exePath,
                PluginDllPath: null,
                StatusMessage: msg,
                ErrorMessage: msg));
        }

        var startInfo = BuildProcessStartInfo(exePath, pluginDllPath, port, token);
        var wroteHandoff = false;
        try
        {
            if (_handoffStore is not null)
            {
                try
                {
                    _handoffStore.WriteHandoff(port, token);
                    wroteHandoff = true;
                }
                catch
                {
                    // Non-fatal: child process still receives env vars directly.
                }
            }

            var started = _processLauncher.Start(startInfo);
            if (!started)
            {
                if (wroteHandoff)
                {
                    _handoffStore?.ClearHandoff();
                }

                const string msg = "SpaceEngineers2.exe failed to start.";
                return Task.FromResult(new Se2LaunchResult(
                    Launched: false,
                    Port: port,
                    BearerToken: token,
                    ExecutablePath: exePath,
                    PluginDllPath: pluginDllPath,
                    StatusMessage: msg,
                    ErrorMessage: msg));
            }

            if (_launchSessionTokenStore is not null && string.IsNullOrWhiteSpace(req.BearerToken))
            {
                try
                {
                    _launchSessionTokenStore.SaveSession(port, token);
                }
                catch
                {
                    // Non-fatal: active in-memory session token still works for this process.
                }
            }

            return Task.FromResult(new Se2LaunchResult(
                Launched: true,
                Port: port,
                BearerToken: token,
                ExecutablePath: exePath,
                PluginDllPath: pluginDllPath,
                StatusMessage: $"Launched Space Engineers 2 with Combat Director on 127.0.0.1:{port}."));
        }
        catch (Exception ex)
        {
            if (wroteHandoff)
            {
                _handoffStore?.ClearHandoff();
            }

            var msg = $"Failed to launch Space Engineers 2: {ex.Message}";
            return Task.FromResult(new Se2LaunchResult(
                Launched: false,
                Port: port,
                BearerToken: token,
                ExecutablePath: exePath,
                PluginDllPath: pluginDllPath,
                StatusMessage: msg,
                ErrorMessage: msg));
        }
    }

    public static ProcessStartInfo BuildProcessStartInfo(
        string executablePath,
        string pluginDllPath,
        int port,
        string bearerToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginDllPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(bearerToken);

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            Arguments = $"\"-plugins:{pluginDllPath}\"",
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? string.Empty,
            UseShellExecute = false
        };

        startInfo.Environment[BridgeProtocolConstants.PortEnvironmentVariable] = port.ToString(CultureInfo.InvariantCulture);
        startInfo.Environment[BridgeProtocolConstants.TokenEnvironmentVariable] = bearerToken;
        return startInfo;
    }

    public static string GenerateBearerToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static string GenerateOrValidateToken(string? candidate, out string? error)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            error = null;
            return GenerateBearerToken();
        }

        var trimmed = candidate.Trim();
        foreach (var ch in trimmed)
        {
            if (ch <= 0x20 || ch >= 0x7F)
            {
                error = "Bearer token must contain only printable ASCII non-whitespace characters.";
                return string.Empty;
            }
        }

        error = null;
        return trimmed;
    }
}
