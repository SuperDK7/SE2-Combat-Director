using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.App.ViewModels;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Core.Bridge;
using SE2CombatDirector.Core.Launch;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class CompanionPluginRegistryAndCoLaunchTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _registryDir;

    public CompanionPluginRegistryAndCoLaunchTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SE2CombatDirectorPluginRegTests_" + Guid.NewGuid().ToString("N"));
        _registryDir = Path.Combine(_tempDir, "SE2-ProtoBridge");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void Registry_CrudEnableToggleAndProtoBridgeJsonWireCompatibility()
    {
        var gdsDll = CreateDummyDll("SE2 Grid Design Studio", "SE2GridStudioBridge.dll");
        var combatDll = CreateDummyDll("SE2 Combat Director", "SE2CombatDirectorBridge.dll");

        // Pre-seed JSON written in SE2-ProtoBridge-Core's exact wire schema (schemaVersion: 1, camelCase)
        Directory.CreateDirectory(_registryDir);
        var registryFilePath = Path.Combine(_registryDir, "plugins.json");
        File.WriteAllText(registryFilePath, $$"""
        {
          "schemaVersion": 1,
          "plugins": [
            {
              "pluginId": "SE2GridStudioBridge",
              "appName": "SE2 Grid Design Studio",
              "dllPath": {{JsonSerializer.Serialize(gdsDll)}},
              "defaultPort": 58421,
              "enabled": true,
              "updatedUtc": "2026-12-10T07:00:00+00:00"
            }
          ]
        }
        """);

        var registry = new FileCompanionPluginRegistry(_registryDir);
        var registeredCombat = registry.RegisterOrUpdatePlugin(
            pluginId: Se2LauncherService.PluginRegistryId,
            appName: Se2LauncherService.CompanionAppName,
            dllPath: combatDll,
            defaultPort: 58422);

        Assert.True(registeredCombat.DllExists);
        Assert.Equal(58422, registeredCombat.DefaultPort);

        var all = registry.GetRegisteredPlugins();
        Assert.Equal(2, all.Count);
        Assert.Contains(all, p => p.PluginId == "SE2GridStudioBridge" && p.DefaultPort == 58421 && p.DllExists);
        Assert.Contains(all, p => p.PluginId == "SE2CombatDirectorBridge" && p.DefaultPort == 58422 && p.DllExists);

        // Primary is always placed first; enabled existing peers follow
        var resolved = registry.ResolveLaunchPluginDllPaths(combatDll, primaryPort: 58422);
        Assert.Equal([combatDll, gdsDll], resolved);
        Assert.Equal($"\"-plugins:{combatDll};{gdsDll}\"", FileCompanionPluginRegistry.FormatSe2PluginsArgument(resolved));

        // Disabling peer excludes it from co-launch without deleting its registration
        Assert.True(registry.SetPluginEnabled("SE2GridStudioBridge", enabled: false));
        Assert.Equal([combatDll], registry.ResolveLaunchPluginDllPaths(combatDll, primaryPort: 58422));

        // Re-enabling restores co-launch
        Assert.True(registry.SetPluginEnabled("SE2GridStudioBridge", enabled: true));
        Assert.Equal([combatDll, gdsDll], registry.ResolveLaunchPluginDllPaths(combatDll, primaryPort: 58422));

        // Unregister removes entry
        Assert.True(registry.UnregisterPlugin("SE2GridStudioBridge"));
        Assert.False(registry.UnregisterPlugin("SE2GridStudioBridge"));
        Assert.Single(registry.GetRegisteredPlugins());
    }

    [Fact]
    public void ResolveLaunchPluginDllPaths_SkipsMissingFilesDuplicatesAndPortCollisions()
    {
        var primaryDll = CreateDummyDll("Primary", "SE2CombatDirectorBridge.dll");
        var missingDll = Path.Combine(_tempDir, "Uninstalled", "MissingBridge.dll");
        var collidingPortDll = CreateDummyDll("CollidingPort", "CollidingBridge.dll");
        var duplicatePeerPortA = CreateDummyDll("PeerA", "PeerABridge.dll");
        var duplicatePeerPortB = CreateDummyDll("PeerB", "PeerBBridge.dll");

        var warnings = new List<string>();
        var registry = new FileCompanionPluginRegistry(_registryDir, warningSink: warnings.Add);

        registry.RegisterOrUpdatePlugin("SE2CombatDirectorBridge", "SE2 Combat Director", primaryDll, defaultPort: 58422);
        registry.RegisterOrUpdatePlugin("MissingBridge", "Uninstalled App", missingDll, defaultPort: 58423);
        registry.RegisterOrUpdatePlugin("CollidingBridge", "Colliding App", collidingPortDll, defaultPort: 58422);
        registry.RegisterOrUpdatePlugin("PeerABridge", "Peer A", duplicatePeerPortA, defaultPort: 58425);
        registry.RegisterOrUpdatePlugin("PeerBBridge", "Peer B", duplicatePeerPortB, defaultPort: 58425);

        var resolved = registry.ResolveLaunchPluginDllPaths(primaryDll, primaryPort: 58422);

        Assert.Equal([primaryDll, duplicatePeerPortA], resolved);
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("CollidingBridge", StringComparison.Ordinal) && w.Contains("58422", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("PeerBBridge", StringComparison.Ordinal) && w.Contains("58425", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"relative\Plugin.dll")]
    [InlineData(@"C:\Tools\..\Plugin.dll")]
    [InlineData(@"C:\Tools\.\Plugin.dll")]
    [InlineData(@"\\server\share\Plugin.dll")]
    [InlineData(@"C:\Tools\Plugin.exe")]
    [InlineData(@"C:\Tools\Bad;Injected.dll")]
    [InlineData("C:\\Tools\\Bad\"Quote.dll")]
    [InlineData("C:\\Tools\\Bad\nLine.dll")]
    [InlineData(@"C:\Tools\Plugin.dll:ads.dll")]
    [InlineData(@"C:\Tools\CON.dll")]
    public void ValidateAndNormalizeDllPath_RejectsUnsafeOrMalformedPaths(string badPath)
    {
        Assert.Throws<ArgumentException>(() => FileCompanionPluginRegistry.ValidateAndNormalizeDllPath(badPath));
    }

    [Fact]
    public void Registry_RecoversCleanlyFromCorruptOrOversizedJson()
    {
        var primaryDll = CreateDummyDll("Primary", "SE2CombatDirectorBridge.dll");
        Directory.CreateDirectory(_registryDir);
        var registryPath = Path.Combine(_registryDir, "plugins.json");

        var warnings = new List<string>();
        var registry = new FileCompanionPluginRegistry(_registryDir, warningSink: warnings.Add);

        File.WriteAllText(registryPath, "{ malformed json");
        Assert.Empty(registry.GetRegisteredPlugins());
        Assert.Equal([primaryDll], registry.ResolveLaunchPluginDllPaths(primaryDll, primaryPort: 58422));

        // Oversized (> 64 KB) guard
        File.WriteAllText(registryPath, new string('x', FileCompanionPluginRegistry.MaxRegistryFileBytes + 128));
        Assert.Empty(registry.GetRegisteredPlugins());
        Assert.Equal([primaryDll], registry.ResolveLaunchPluginDllPaths(primaryDll, primaryPort: 58422));
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public async Task Registry_ConcurrentRegistrations_PreserveAllEntriesAndUserOnlyDacl()
    {
        var registry = new FileCompanionPluginRegistry(_registryDir);
        var dllPaths = Enumerable.Range(1, 8)
            .Select(i => (Id: $"Plugin{i}", Name: $"App {i}", Port: 58430 + i, Dll: CreateDummyDll($"App{i}", $"Plugin{i}.dll")))
            .ToArray();

        await Task.WhenAll(dllPaths.Select(item => Task.Run(() =>
            registry.RegisterOrUpdatePlugin(item.Id, item.Name, item.Dll, item.Port))));

        var all = registry.GetRegisteredPlugins();
        Assert.Equal(8, all.Count);

        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var currentSid = identity.User;
            Assert.NotNull(currentSid);

            var security = new FileInfo(registry.RegistryFilePath).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .ToList();
            Assert.Single(rules);
            Assert.Equal(currentSid, rules[0].IdentityReference);
            Assert.Equal(AccessControlType.Allow, rules[0].AccessControlType);
        }
    }

    [Fact]
    public async Task Se2LauncherService_CoLaunchesRegisteredPeersAndPreservesDisabledSelfPreference()
    {
        var fakeExe = Path.Combine(_tempDir, "Game2", "SpaceEngineers2.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(fakeExe)!);
        File.WriteAllText(fakeExe, "stub");

        var combatDll = CreateDummyDll("CombatDirector", "SE2CombatDirectorBridge.dll");
        var gdsDll = CreateDummyDll("GridDesignStudio", "SE2GridStudioBridge.dll");

        var registry = new FileCompanionPluginRegistry(_registryDir);
        registry.RegisterOrUpdatePlugin("SE2GridStudioBridge", "SE2 Grid Design Studio", gdsDll, defaultPort: 58421);

        var processStarter = new RecordingProcessStarter();
        var detector = new MutableSe2ProcessDetector { IsRunning = false };
        var launcher = new Se2LauncherService(
            processStarter,
            companionPluginRegistry: registry,
            processDetector: detector);

        var launchResult = await launcher.LaunchAsync(new Se2LaunchRequest(
            Port: 58422,
            Se2InstallDirOverride: _tempDir,
            PluginDllPathOverride: combatDll));

        Assert.True(launchResult.Launched);
        Assert.Equal([combatDll, gdsDll], launchResult.LoadedPluginDllPaths);
        Assert.NotNull(processStarter.LastStartInfo);
        Assert.Equal($"\"-plugins:{combatDll};{gdsDll}\"", processStarter.LastStartInfo.Arguments);
        Assert.Contains("SE2GridStudioBridge.dll", launchResult.StatusMessage, StringComparison.Ordinal);

        // If the user explicitly disables Combat Director co-launch in plugins.json, re-registering preserves Enabled=false
        Assert.True(registry.SetPluginEnabled(Se2LauncherService.PluginRegistryId, enabled: false));
        Assert.True(launcher.TryRegisterCompanionPlugin(combatDll, defaultPort: 58422));
        var entry = Assert.Single(registry.GetRegisteredPlugins(), p => p.PluginId == Se2LauncherService.PluginRegistryId);
        Assert.False(entry.Enabled);
    }

    [Fact]
    public async Task Se2LauncherService_AndViewModel_DetectRunningSe2WithoutPluginAndPromptRestart()
    {
        var fakeExe = Path.Combine(_tempDir, "Game2", "SpaceEngineers2.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(fakeExe)!);
        File.WriteAllText(fakeExe, "stub");
        var combatDll = CreateDummyDll("CombatDirector", "SE2CombatDirectorBridge.dll");

        var registry = new FileCompanionPluginRegistry(_registryDir);
        var processStarter = new RecordingProcessStarter();
        var handoffStore = new FileBridgeLaunchHandoffStore(rootDirectoryOverride: _tempDir);
        var detector = new MutableSe2ProcessDetector { IsRunning = true };

        var launcher = new Se2LauncherService(
            processStarter,
            appBaseDirectoryOverride: Path.GetDirectoryName(combatDll),
            handoffStore: handoffStore,
            companionPluginRegistry: registry,
            processDetector: detector);

        var dialogs = new RecordingErrorDialogService();
        using var bridgeVm = new BridgeConnectionViewModel(
            new OfflineBridgeClient(),
            launcher,
            ImmediateDispatcher.Instance,
            dialogs,
            NullShellService.Instance);

        bridgeVm.Se2InstallDirOverride = _tempDir;
        bridgeVm.PluginDllPathOverride = combatDll;

        // 1. Startup silent probe registers plugin in plugins.json and flags running SE2
        await bridgeVm.ProbeHealthSilentAsync();

        Assert.Contains(registry.GetRegisteredPlugins(), p => p.PluginId == Se2LauncherService.PluginRegistryId);
        Assert.True(bridgeVm.IsSe2RunningWithoutBridge);
        Assert.Equal("Restart SE2 Needed", bridgeVm.ConnectionBadgeText);
        Assert.Equal("Warning", bridgeVm.ConnectionStateKind);
        Assert.Contains("already running without SE2CombatDirectorBridge", bridgeVm.BridgeSummaryText, StringComparison.Ordinal);

        // 2. Clicking Launch Proto SE2 while SE2 is still open does NOT spawn a 2nd process or write handoff; warns clearly
        await bridgeVm.LaunchSe2Command.ExecuteAsync(null);

        Assert.Null(processStarter.LastStartInfo);
        Assert.False(File.Exists(handoffStore.HandoffFilePath));
        Assert.Equal("Restart Space Engineers 2 Required", dialogs.LastWarningTitle);
        Assert.Contains("registered in the shared ProtoBridge plugin list", dialogs.LastWarningMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BridgeConnectionViewModel_CoLaunchToggle_UpdatesSharedRegistryWithoutBlockingDirectLaunch()
    {
        var fakeExe = Path.Combine(_tempDir, "Game2", "SpaceEngineers2.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(fakeExe)!);
        File.WriteAllText(fakeExe, "stub");
        var combatDll = CreateDummyDll("CombatDirector", "SE2CombatDirectorBridge.dll");
        var gdsDll = CreateDummyDll("GridDesignStudio", "SE2GridStudioBridge.dll");

        var registry = new FileCompanionPluginRegistry(_registryDir);
        registry.RegisterOrUpdatePlugin("SE2GridStudioBridge", "SE2 Grid Design Studio", gdsDll, defaultPort: 58421);

        var processStarter = new RecordingProcessStarter();
        var detector = new MutableSe2ProcessDetector { IsRunning = false };
        var launcher = new Se2LauncherService(
            processStarter,
            appBaseDirectoryOverride: Path.GetDirectoryName(combatDll),
            companionPluginRegistry: registry,
            processDetector: detector);

        using var bridgeVm = new BridgeConnectionViewModel(
            new OfflineBridgeClient(),
            launcher,
            ImmediateDispatcher.Instance,
            new RecordingErrorDialogService(),
            NullShellService.Instance);

        bridgeVm.Se2InstallDirOverride = _tempDir;
        bridgeVm.PluginDllPathOverride = combatDll;

        // Enabled by default -> peer app (Grid Designer) resolves both plugins.
        Assert.True(bridgeVm.CoLaunchWithOtherAppsEnabled);
        Assert.Equal([gdsDll, combatDll], registry.ResolveLaunchPluginDllPaths(gdsDll, primaryPort: 58421));

        // Disabling co-launch updates plugins.json so Grid Designer no longer loads Combat Director.
        bridgeVm.CoLaunchWithOtherAppsEnabled = false;
        Assert.Equal([gdsDll], registry.ResolveLaunchPluginDllPaths(gdsDll, primaryPort: 58421));
        Assert.Contains("disabled", bridgeVm.CoLaunchPluginsSummaryText, StringComparison.OrdinalIgnoreCase);

        // Launching directly from Combat Director still loads Combat Director itself.
        var launch = await launcher.LaunchAsync(new Se2LaunchRequest(
            Port: 58422,
            Se2InstallDirOverride: _tempDir,
            PluginDllPathOverride: combatDll));
        Assert.True(launch.Launched);
        Assert.Contains(combatDll, launch.LoadedPluginDllPaths!);

        // Re-enabling restores peer co-launch.
        bridgeVm.CoLaunchWithOtherAppsEnabled = true;
        Assert.Equal([gdsDll, combatDll], registry.ResolveLaunchPluginDllPaths(gdsDll, primaryPort: 58421));
        Assert.Contains("Standby-safe", bridgeVm.CoLaunchPluginsSummaryText, StringComparison.OrdinalIgnoreCase);
    }

    private string CreateDummyDll(string folderName, string fileName)
    {
        var dir = Path.Combine(_tempDir, folderName);
        Directory.CreateDirectory(dir);
        var fullPath = Path.Combine(dir, fileName);
        File.WriteAllBytes(fullPath, [0x4D, 0x5A]);
        return fullPath;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class RecordingProcessStarter : IProcessLauncher
    {
        public ProcessStartInfo? LastStartInfo { get; private set; }

        public bool Start(ProcessStartInfo startInfo)
        {
            LastStartInfo = startInfo;
            return true;
        }
    }

    private sealed class MutableSe2ProcessDetector : ISe2ProcessDetector
    {
        public bool IsRunning { get; set; }

        public bool IsSpaceEngineers2Running() => IsRunning;
    }

    private sealed class RecordingErrorDialogService : IErrorDialogService
    {
        public string? LastWarningTitle { get; private set; }
        public string? LastWarningMessage { get; private set; }

        public void ShowError(string title, string message, string? details = null) { }

        public void ShowWarning(string title, string message, string? details = null)
        {
            LastWarningTitle = title;
            LastWarningMessage = message;
        }

        public bool Confirm(string title, string message) => true;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public static readonly ImmediateDispatcher Instance = new();

        public bool CheckAccess() => true;

        public void InvokeOrPost(Action action) => action();

        public void Post(Action action) => action();

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }

    private sealed class OfflineBridgeClient : ICombatBridgeClient
    {
        public CombatBridgeClientOptions CurrentOptions { get; private set; } = new();

        public bool HasExplicitBearerTokenOverride => false;

        public void Configure(CombatBridgeClientOptions options) => CurrentOptions = options;

        public void SetLaunchSessionToken(string? bearerToken) { }

        public Task<BridgeHealthCheckResult> ProbeHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeHealthCheckResult(false, false, null, null, null, null, null, "Connection refused"));

        public Task<BridgeTelemetryResult> GetTelemetryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeTelemetryResult(false, null, null, "Offline"));

        public Task<BridgeCampaignStateResponse> GetCampaignStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeCampaignStateResponse { Ok = false, Error = "Offline" });

        public Task<BridgeProfileStateResponse> GetActiveBridgeProfileAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeProfileStateResponse { Ok = false, Error = "Offline" });

        public Task<BridgeOperationResponse> ApplyProfileAsync(CombatDirectorProfile profile, bool persistToDisk = true, CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeOperationResponse { Ok = false, Error = "Offline" });

        public Task<BridgeOperationResponse> ResetToVanillaAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeOperationResponse { Ok = false, Error = "Offline" });

        public Task<BridgeActionResponse> InvokeActionAsync(string actionName, object? parameters = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeActionResponse { Ok = false, Action = actionName, Error = "Offline" });

        public Task<BridgeActionResponse> RunSpikeProbeAsync(string testId, object? parameters = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeActionResponse { Ok = false, Action = testId, Error = "Offline" });
    }
}
