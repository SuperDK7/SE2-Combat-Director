using System.Diagnostics;
using System.IO;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Core.Launch;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class Se2LauncherServiceTests
{
    [Fact]
    public async Task LaunchAsync_GeneratesRandomTokenAndPassesEnvAndPluginArgs()
    {
        var fakeExe = Path.Combine(@"C:\Games\SE2", @"Game2\SpaceEngineers2.exe");
        var fakeDll = Path.Combine(@"C:\Repo\companion\SE2CombatDirectorBridge\bin\Release\net9.0", "SE2CombatDirectorBridge.dll");
        var stubStarter = new RecordingProcessLauncher(returnResult: true);
        var service = new Se2LauncherService(
            stubStarter,
            fileExists: p => string.Equals(p, fakeExe, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(p, fakeDll, StringComparison.OrdinalIgnoreCase));

        var result = await service.LaunchAsync(new Se2LaunchRequest(
            Port: 58499,
            BearerToken: null,
            Se2InstallDirOverride: @"C:\Games\SE2",
            PluginDllPathOverride: fakeDll));

        Assert.True(result.Launched);
        Assert.Equal(58499, result.Port);
        Assert.Equal(64, result.BearerToken.Length);
        Assert.NotNull(stubStarter.LastStartInfo);
        Assert.Equal(fakeExe, stubStarter.LastStartInfo.FileName);
        Assert.Equal($"\"-plugins:{Path.GetFullPath(fakeDll)}\"", stubStarter.LastStartInfo.Arguments);
        Assert.Equal("58499", stubStarter.LastStartInfo.Environment[BridgeProtocolConstants.PortEnvironmentVariable]);
        Assert.Equal(result.BearerToken, stubStarter.LastStartInfo.Environment[BridgeProtocolConstants.TokenEnvironmentVariable]);
    }

    [Fact]
    public async Task LaunchAsync_ReturnsClearFailuresWhenExeOrPluginMissing()
    {
        var starter = new RecordingProcessLauncher(returnResult: true);
        var noFiles = new Se2LauncherService(starter, fileExists: _ => false);

        var missingExe = await noFiles.LaunchAsync(new Se2LaunchRequest());
        Assert.False(missingExe.Launched);
        Assert.Contains("SpaceEngineers2.exe", missingExe.ErrorMessage, StringComparison.Ordinal);
        Assert.Null(starter.LastStartInfo);

        var fakeExe = Path.Combine(Se2LauncherService.DefaultSteamInstallDirectory, @"Game2\SpaceEngineers2.exe");
        var onlyExe = new Se2LauncherService(
            starter,
            fileExists: p => string.Equals(p, fakeExe, StringComparison.OrdinalIgnoreCase));

        var missingDll = await onlyExe.LaunchAsync(new Se2LaunchRequest());
        Assert.False(missingDll.Launched);
        Assert.Contains("SE2CombatDirectorBridge.dll", missingDll.ErrorMessage, StringComparison.Ordinal);
        Assert.Null(starter.LastStartInfo);
    }

    [Fact]
    public async Task LaunchAsync_RejectsInvalidWhitespaceBearerToken()
    {
        var starter = new RecordingProcessLauncher(returnResult: true);
        var service = new Se2LauncherService(starter, fileExists: _ => true);

        var result = await service.LaunchAsync(new Se2LaunchRequest(BearerToken: "bad token"));
        Assert.False(result.Launched);
        Assert.Contains("printable ASCII", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Null(starter.LastStartInfo);
    }

    [Fact]
    public async Task LaunchAsync_WritesHandoffOnSuccessAndClearsOnFailure()
    {
        var fakeExe = Path.Combine(@"C:\Games\SE2", @"Game2\SpaceEngineers2.exe");
        var fakeDll = Path.Combine(@"C:\Repo\companion\SE2CombatDirectorBridge\bin\Release\net9.0", "SE2CombatDirectorBridge.dll");
        var handoffStore = new RecordingHandoffStore();

        var okService = new Se2LauncherService(
            new RecordingProcessLauncher(returnResult: true),
            fileExists: p => string.Equals(p, fakeExe, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(p, fakeDll, StringComparison.OrdinalIgnoreCase),
            handoffStore: handoffStore);

        var ok = await okService.LaunchAsync(new Se2LaunchRequest(
            Port: 58422,
            BearerToken: null,
            Se2InstallDirOverride: @"C:\Games\SE2",
            PluginDllPathOverride: fakeDll));

        Assert.True(ok.Launched);
        Assert.Equal(1, handoffStore.WriteCount);
        Assert.Equal(0, handoffStore.ClearCount);
        Assert.Equal(ok.Port, handoffStore.LastPort);
        Assert.Equal(ok.BearerToken, handoffStore.LastToken);

        var failService = new Se2LauncherService(
            new RecordingProcessLauncher(returnResult: false),
            fileExists: p => string.Equals(p, fakeExe, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(p, fakeDll, StringComparison.OrdinalIgnoreCase),
            handoffStore: handoffStore);

        var fail = await failService.LaunchAsync(new Se2LaunchRequest(
            Port: 58422,
            BearerToken: null,
            Se2InstallDirOverride: @"C:\Games\SE2",
            PluginDllPathOverride: fakeDll));

        Assert.False(fail.Launched);
        Assert.Equal(2, handoffStore.WriteCount);
        Assert.Equal(1, handoffStore.ClearCount);
    }

    [Fact]
    public async Task LaunchAsync_SavesLaunchSessionOnlyForSuccessfulAutoGeneratedLaunches()
    {
        var fakeExe = Path.Combine(@"C:\Games\SE2", @"Game2\SpaceEngineers2.exe");
        var fakeDll = Path.Combine(@"C:\Repo\companion\SE2CombatDirectorBridge\bin\Release\net9.0", "SE2CombatDirectorBridge.dll");
        var sessionStore = new RecordingLaunchSessionStore();

        var okService = new Se2LauncherService(
            new RecordingProcessLauncher(returnResult: true),
            fileExists: p => string.Equals(p, fakeExe, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(p, fakeDll, StringComparison.OrdinalIgnoreCase),
            launchSessionTokenStore: sessionStore);

        // Explicit token must not be persisted into launch-session.json
        var explicitLaunch = await okService.LaunchAsync(new Se2LaunchRequest(
            Port: 58422,
            BearerToken: "EXPLICIT_MANUAL_TOKEN",
            Se2InstallDirOverride: @"C:\Games\SE2",
            PluginDllPathOverride: fakeDll));
        Assert.True(explicitLaunch.Launched);
        Assert.Equal(0, sessionStore.SaveCount);

        // Failed process start must not save a launch session
        var failService = new Se2LauncherService(
            new RecordingProcessLauncher(returnResult: false),
            fileExists: p => string.Equals(p, fakeExe, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(p, fakeDll, StringComparison.OrdinalIgnoreCase),
            launchSessionTokenStore: sessionStore);
        var failedLaunch = await failService.LaunchAsync(new Se2LaunchRequest(
            Port: 58422,
            BearerToken: null,
            Se2InstallDirOverride: @"C:\Games\SE2",
            PluginDllPathOverride: fakeDll));
        Assert.False(failedLaunch.Launched);
        Assert.Equal(0, sessionStore.SaveCount);

        // Successful auto-generated launch persists port + token for crash recovery
        var autoLaunch = await okService.LaunchAsync(new Se2LaunchRequest(
            Port: 58422,
            BearerToken: null,
            Se2InstallDirOverride: @"C:\Games\SE2",
            PluginDllPathOverride: fakeDll));
        Assert.True(autoLaunch.Launched);
        Assert.Equal(1, sessionStore.SaveCount);
        Assert.Equal(58422, sessionStore.LastPort);
        Assert.Equal(autoLaunch.BearerToken, sessionStore.LastToken);
    }

    private sealed class RecordingLaunchSessionStore : ILaunchSessionTokenStore
    {
        public string SessionFilePath => "memory://launch-session.json";
        public int SaveCount { get; private set; }
        public int LastPort { get; private set; }
        public string? LastToken { get; private set; }

        public void SaveSession(int port, string bearerToken)
        {
            SaveCount++;
            LastPort = port;
            LastToken = bearerToken;
        }

        public SE2CombatDirector.Contracts.Protocol.BridgeLaunchHandoff? TryReadSession(int port) => null;

        public void ClearSession() { }
    }

    private sealed class RecordingHandoffStore : IBridgeLaunchHandoffStore
    {
        public string HandoffFilePath => "memory://bridge-session.json";
        public int WriteCount { get; private set; }
        public int ClearCount { get; private set; }
        public int LastPort { get; private set; }
        public string? LastToken { get; private set; }

        public void WriteHandoff(int port, string bearerToken)
        {
            WriteCount++;
            LastPort = port;
            LastToken = bearerToken;
        }

        public SE2CombatDirector.Contracts.Protocol.BridgeLaunchHandoff? TryConsumeFreshHandoff() => null;

        public void ClearHandoff() => ClearCount++;
    }

    private sealed class RecordingProcessLauncher(bool returnResult) : IProcessLauncher
    {
        public ProcessStartInfo? LastStartInfo { get; private set; }

        public bool Start(ProcessStartInfo startInfo)
        {
            LastStartInfo = startInfo;
            return returnResult;
        }
    }
}
