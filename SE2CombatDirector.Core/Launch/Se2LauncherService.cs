using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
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
    public const string PluginRegistryId = "SE2CombatDirectorBridge";
    public const string CompanionAppName = "SE2 Combat Director";
    private const string Se2ExeRelativePath = @"Game2\SpaceEngineers2.exe";
    private const string SteamCommonSe2RelativePath = @"steamapps\common\SpaceEngineers2";
    private const string SteamLibraryVdfRelativePath = @"steamapps\libraryfolders.vdf";
    private const string PluginDllFileName = "SE2CombatDirectorBridge.dll";

    private static readonly Regex VdfQuotedKeyValueRegex = new(
        "\"(?<key>[^\"]+)\"\\s+\"(?<val>(?:\\\\.|[^\"\\\\])*)\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IProcessLauncher _processLauncher;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, string?> _readAllTextOrNull;
    private readonly Func<IEnumerable<string>> _steamRootCandidatesProvider;
    private readonly bool _usesRealFileSystem;
    private readonly string _appBaseDirectory;
    private readonly IBridgeLaunchHandoffStore? _handoffStore;
    private readonly ILaunchSessionTokenStore? _launchSessionTokenStore;
    private readonly ICompanionPluginRegistry? _companionPluginRegistry;
    private readonly ISe2ProcessDetector? _processDetector;

    public Se2LauncherService(
        IProcessLauncher processLauncher,
        Func<string, bool>? fileExists = null,
        string? appBaseDirectoryOverride = null,
        IBridgeLaunchHandoffStore? handoffStore = null,
        ILaunchSessionTokenStore? launchSessionTokenStore = null,
        Func<string, string?>? readAllTextOrNull = null,
        Func<IEnumerable<string>>? steamRootCandidatesProvider = null,
        ICompanionPluginRegistry? companionPluginRegistry = null,
        ISe2ProcessDetector? processDetector = null)
    {
        _processLauncher = processLauncher ?? throw new ArgumentNullException(nameof(processLauncher));
        _usesRealFileSystem = fileExists is null;
        _fileExists = fileExists ?? File.Exists;
        _readAllTextOrNull = readAllTextOrNull ?? (_usesRealFileSystem ? TryReadSmallFileText : static _ => null);
        _steamRootCandidatesProvider = steamRootCandidatesProvider ?? (_usesRealFileSystem ? DiscoverDefaultSteamRootCandidates : static () => []);
        _appBaseDirectory = string.IsNullOrWhiteSpace(appBaseDirectoryOverride)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(appBaseDirectoryOverride);
        _handoffStore = handoffStore;
        _launchSessionTokenStore = launchSessionTokenStore;
        _companionPluginRegistry = companionPluginRegistry;
        _processDetector = processDetector;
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
            if (_fileExists(fromOverride))
            {
                return fromOverride;
            }

            // Support pointing directly at the Game2 subfolder too.
            var directInFolder = Path.Combine(trimmed.TrimEnd('\\', '/'), "SpaceEngineers2.exe");
            return _fileExists(directInFolder) ? directInFolder : null;
        }

        var defaultPath = Path.Combine(DefaultSteamInstallDirectory, Se2ExeRelativePath);
        if (_fileExists(defaultPath))
        {
            return defaultPath;
        }

        // R-01: Multi-drive Steam libraryfolders.vdf & secondary drive discovery
        var visitedLibraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var steamRoot in _steamRootCandidatesProvider())
        {
            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                continue;
            }

            var trimmedRoot = steamRoot.Trim().TrimEnd('\\', '/');
            if (visitedLibraries.Add(trimmedRoot))
            {
                var candidate = Path.Combine(trimmedRoot, SteamCommonSe2RelativePath, Se2ExeRelativePath);
                if (_fileExists(candidate))
                {
                    return candidate;
                }
            }

            var vdfPath = Path.Combine(trimmedRoot, SteamLibraryVdfRelativePath);
            var vdfText = _readAllTextOrNull(vdfPath);
            if (string.IsNullOrWhiteSpace(vdfText))
            {
                continue;
            }

            foreach (var libraryPath in ParseSteamLibraryPathsFromVdf(vdfText))
            {
                if (!visitedLibraries.Add(libraryPath))
                {
                    continue;
                }

                var candidate = Path.Combine(libraryPath, SteamCommonSe2RelativePath, Se2ExeRelativePath);
                if (_fileExists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Extracts Steam library root folders from Valve's <c>libraryfolders.vdf</c> format (both modern <c>"path"</c> keys
    /// and legacy numbered entries) (<c>R-01</c>).
    /// </summary>
    public static IReadOnlyList<string> ParseSteamLibraryPathsFromVdf(string? vdfContent)
    {
        if (string.IsNullOrWhiteSpace(vdfContent))
        {
            return [];
        }

        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in VdfQuotedKeyValueRegex.Matches(vdfContent))
        {
            var key = match.Groups["key"].Value;
            var rawVal = match.Groups["val"].Value;

            var isPathKey = key.Equals("path", StringComparison.OrdinalIgnoreCase);
            var isLegacyNumericPath = !isPathKey &&
                                      int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) &&
                                      (rawVal.Contains(":\\", StringComparison.Ordinal) || rawVal.Contains(":/", StringComparison.Ordinal));
            if (!isPathKey && !isLegacyNumericPath)
            {
                continue;
            }

            var unescaped = rawVal.Replace("\\\\", "\\", StringComparison.Ordinal).Trim().TrimEnd('\\', '/');
            if (!string.IsNullOrWhiteSpace(unescaped) && seen.Add(unescaped))
            {
                results.Add(unescaped);
            }
        }

        return results;
    }

    /// <summary>
    /// Detects when the user double-clicked the executable inside an unextracted ZIP preview in Windows File Explorer
    /// (typically extracted alone to <c>%Temp%\Temp1_*.zip\</c>, leaving <c>SE2CombatDirectorBridge.dll</c> behind) (<c>R-06</c>).
    /// </summary>
    public static bool IsRunningFromTempOrUnextractedZip(string? baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return false;
        }

        var normalized = baseDirectory.Replace('/', '\\');
        if (normalized.Contains(".zip\\", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("\\INetCache\\", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("\\Temp\\Temp", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("\\AppData\\Local\\Temp\\Rar$", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("\\AppData\\Local\\Temp\\7z", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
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

    public bool TryRegisterCompanionPlugin(
        string? pluginDllPathOverride = null,
        int? defaultPort = null,
        string buildConfiguration = "Release")
    {
        if (_companionPluginRegistry is null)
        {
            return false;
        }

        var pluginDllPath = TryResolvePluginDllPath(pluginDllPathOverride, buildConfiguration);
        if (string.IsNullOrWhiteSpace(pluginDllPath))
        {
            return false;
        }

        var effectivePort = defaultPort is > 0 and <= 65535
            ? defaultPort.Value
            : BridgeProtocolConstants.DefaultPort;
        return TryRegisterResolvedPluginDll(pluginDllPath, effectivePort);
    }

    public bool IsSe2ProcessRunning() =>
        _processDetector?.IsSpaceEngineers2Running() ?? false;

    public IReadOnlyList<CompanionRegisteredPlugin> GetRegisteredCompanionPlugins()
    {
        if (_companionPluginRegistry is null)
        {
            return [];
        }

        try
        {
            return _companionPluginRegistry.GetRegisteredPlugins();
        }
        catch
        {
            return [];
        }
    }

    public bool IsCompanionPluginCoLaunchEnabled()
    {
        if (_companionPluginRegistry is null)
        {
            return true;
        }

        try
        {
            var existing = _companionPluginRegistry.GetRegisteredPlugins()
                .FirstOrDefault(p => string.Equals(p.PluginId, PluginRegistryId, StringComparison.OrdinalIgnoreCase));
            return existing?.Enabled ?? true;
        }
        catch
        {
            return true;
        }
    }

    public bool TrySetCompanionPluginCoLaunchEnabled(
        bool enabled,
        string? pluginDllPathOverride = null,
        int? defaultPort = null,
        string buildConfiguration = "Release")
    {
        if (_companionPluginRegistry is null)
        {
            return false;
        }

        try
        {
            if (_companionPluginRegistry.SetPluginEnabled(PluginRegistryId, enabled))
            {
                return true;
            }

            var pluginDllPath = TryResolvePluginDllPath(pluginDllPathOverride, buildConfiguration);
            if (string.IsNullOrWhiteSpace(pluginDllPath))
            {
                return false;
            }

            var effectivePort = defaultPort is > 0 and <= 65535
                ? defaultPort.Value
                : BridgeProtocolConstants.DefaultPort;

            _companionPluginRegistry.RegisterOrUpdatePlugin(
                pluginId: PluginRegistryId,
                appName: CompanionAppName,
                dllPath: pluginDllPath,
                defaultPort: effectivePort,
                enabled: enabled);
            return true;
        }
        catch
        {
            return false;
        }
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
                ErrorMessage: tokenError,
                FailureKind: Se2LaunchFailureKind.InvalidToken));
        }

        var exePath = TryResolveSe2ExecutablePath(req.Se2InstallDirOverride);
        if (exePath is null)
        {
            const string msg = "Could not automatically find Space Engineers 2 (SpaceEngineers2.exe). Select your SpaceEngineers2 folder when prompted or in Bridge & Launch Settings.";
            return Task.FromResult(new Se2LaunchResult(
                Launched: false,
                Port: port,
                BearerToken: token,
                ExecutablePath: null,
                PluginDllPath: null,
                StatusMessage: msg,
                ErrorMessage: msg,
                FailureKind: Se2LaunchFailureKind.Se2NotFound));
        }

        var pluginDllPath = TryResolvePluginDllPath(req.PluginDllPathOverride, req.BuildConfiguration);
        if (pluginDllPath is null)
        {
            var runningFromZip = IsRunningFromTempOrUnextractedZip(_appBaseDirectory);
            var msg = runningFromZip
                ? "SE2CombatDirectorBridge.dll was not found because the app appears to be running from inside an unextracted ZIP file. Right-click the downloaded ZIP, choose 'Extract All...', and run SE2CombatDirector.App.exe from the extracted folder."
                : "Could not find SE2CombatDirectorBridge.dll next to SE2CombatDirector.App.exe. Make sure you extracted ALL files from the release ZIP into the same folder (or browse to the DLL in Bridge & Launch Settings).";
            return Task.FromResult(new Se2LaunchResult(
                Launched: false,
                Port: port,
                BearerToken: token,
                ExecutablePath: exePath,
                PluginDllPath: null,
                StatusMessage: msg,
                ErrorMessage: msg,
                FailureKind: runningFromZip ? Se2LaunchFailureKind.PluginMissingUnextractedZip : Se2LaunchFailureKind.PluginMissing));
        }

        TryRegisterResolvedPluginDll(pluginDllPath, port);

        if (IsSe2ProcessRunning())
        {
            var alreadyRunningMsg =
                $"Space Engineers 2 is already running without {PluginDllFileName} loaded on 127.0.0.1:{port} (SE2 only loads -plugins: at game startup). " +
                "Combat Director is now registered in the shared ProtoBridge plugin list — close Space Engineers 2 and launch it again (from Combat Director or any ProtoBridge companion app) so all plugins load together.";
            return Task.FromResult(new Se2LaunchResult(
                Launched: false,
                Port: port,
                BearerToken: string.Empty,
                ExecutablePath: exePath,
                PluginDllPath: pluginDllPath,
                StatusMessage: alreadyRunningMsg,
                ErrorMessage: alreadyRunningMsg,
                FailureKind: Se2LaunchFailureKind.Se2AlreadyRunningWithoutPlugin));
        }

        var launchDllPaths = ResolveCoLaunchDllPaths(pluginDllPath, port);
        var startInfo = BuildProcessStartInfo(exePath, launchDllPaths, port, token);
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
                    ErrorMessage: msg,
                    FailureKind: Se2LaunchFailureKind.ProcessFailed));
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

            var peerCount = Math.Max(0, launchDllPaths.Count - 1);
            var statusMessage = peerCount > 0
                ? $"Launched Space Engineers 2 with Combat Director + {peerCount} companion plugin(s) ({string.Join(", ", launchDllPaths.Skip(1).Select(Path.GetFileName))}) on 127.0.0.1:{port}."
                : $"Launched Space Engineers 2 with Combat Director on 127.0.0.1:{port}.";

            return Task.FromResult(new Se2LaunchResult(
                Launched: true,
                Port: port,
                BearerToken: token,
                ExecutablePath: exePath,
                PluginDllPath: pluginDllPath,
                StatusMessage: statusMessage,
                LoadedPluginDllPaths: launchDllPaths));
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
                ErrorMessage: msg,
                FailureKind: Se2LaunchFailureKind.ProcessFailed));
        }
    }

    private bool TryRegisterResolvedPluginDll(string pluginDllPath, int port)
    {
        if (_companionPluginRegistry is null)
        {
            return false;
        }

        try
        {
            var existing = _companionPluginRegistry.GetRegisteredPlugins()
                .FirstOrDefault(p => string.Equals(p.PluginId, PluginRegistryId, StringComparison.OrdinalIgnoreCase));
            var preserveEnabled = existing?.Enabled ?? true;

            _companionPluginRegistry.RegisterOrUpdatePlugin(
                pluginId: PluginRegistryId,
                appName: CompanionAppName,
                dllPath: pluginDllPath,
                defaultPort: port,
                enabled: preserveEnabled);
            return true;
        }
        catch
        {
            // Non-fatal: registry access must never prevent launching SE2.
            return false;
        }
    }

    private IReadOnlyList<string> ResolveCoLaunchDllPaths(string primaryPluginDllPath, int primaryPort)
    {
        if (_companionPluginRegistry is not null)
        {
            try
            {
                var resolved = _companionPluginRegistry.ResolveLaunchPluginDllPaths(primaryPluginDllPath, primaryPort);
                if (resolved.Count > 0)
                {
                    return resolved;
                }
            }
            catch
            {
                // Fall back to primary plugin alone if the shared registry cannot be read.
            }
        }

        return [Path.GetFullPath(primaryPluginDllPath)];
    }

    private static IEnumerable<string> DiscoverDefaultSteamRootCandidates()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? path, List<string> sink)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var trimmed = path.TrimEnd('\\', '/');
            if (seen.Add(trimmed))
            {
                sink.Add(trimmed);
            }
        }

        var candidates = new List<string>();
        var pfX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(pfX86)) TryAdd(Path.Combine(pfX86, "Steam"), candidates);
        if (!string.IsNullOrWhiteSpace(pf)) TryAdd(Path.Combine(pf, "Steam"), candidates);
        TryAdd(@"C:\Program Files (x86)\Steam", candidates);
        TryAdd(@"C:\Program Files\Steam", candidates);

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed)
                {
                    continue;
                }

                var root = drive.RootDirectory.FullName;
                TryAdd(Path.Combine(root, "Steam"), candidates);
                TryAdd(Path.Combine(root, "SteamLibrary"), candidates);
                TryAdd(Path.Combine(root, "Games", "Steam"), candidates);
                TryAdd(Path.Combine(root, "Games", "SteamLibrary"), candidates);
                TryAdd(Path.Combine(root, "Program Files (x86)", "Steam"), candidates);
                TryAdd(Path.Combine(root, "Program Files", "Steam"), candidates);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return candidates;
    }

    private static string? TryReadSmallFileText(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > 512 * 1024)
            {
                return null;
            }

            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static ProcessStartInfo BuildProcessStartInfo(
        string executablePath,
        string pluginDllPath,
        int port,
        string bearerToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginDllPath);
        return BuildProcessStartInfo(executablePath, [pluginDllPath], port, bearerToken);
    }

    public static ProcessStartInfo BuildProcessStartInfo(
        string executablePath,
        IReadOnlyList<string> pluginDllPaths,
        int port,
        string bearerToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(pluginDllPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(bearerToken);

        var arguments = FileCompanionPluginRegistry.FormatSe2PluginsArgument(pluginDllPaths);
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            Arguments = arguments,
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
