using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.App.ViewModels;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Core.Bridge;
using SE2CombatDirector.Core.Launch;
using SE2CombatDirector.Tests.Infrastructure;
using Xunit;

namespace SE2CombatDirector.Tests;

[Collection(ProcessEnvironmentCollection.Name)]
public sealed class BridgeTokenRotationTests
{
    private sealed class MutableTokenReader(string? initialToken, DateTimeOffset? timestampUtc = null) : IBridgeSessionTokenReader
    {
        public string? CurrentToken { get; set; } = initialToken;
        public DateTimeOffset? TimestampUtc { get; set; } = timestampUtc;
        public int ReadCount { get; private set; }

        public string? TryReadSessionToken()
        {
            ReadCount++;
            return CurrentToken;
        }

        public DateTimeOffset? TryGetSessionTokenTimestampUtc() => TimestampUtc;
    }

    private sealed class InMemoryLaunchSessionStore : ILaunchSessionTokenStore
    {
        public BridgeLaunchHandoff? Stored { get; set; }
        public DateTimeOffset NowUtc { get; set; } = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);

        public string SessionFilePath => "memory://launch-session.json";

        public void SaveSession(int port, string bearerToken) =>
            Stored = new BridgeLaunchHandoff
            {
                Port = port,
                BearerToken = bearerToken,
                IssuedUtc = NowUtc
            };

        public BridgeLaunchHandoff? TryReadSession(int port) =>
            Stored is not null && Stored.Port == port ? Stored : null;

        public void ClearSession() => Stored = null;
    }

    private sealed class AuthEnforcingHandler(Func<string?> getExpectedToken) : HttpMessageHandler
    {
        public List<string?> SeenAuthHeaders { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var auth = request.Headers.Authorization?.ToString();
            SeenAuthHeaders.Add(auth);

            var expected = getExpectedToken();
            if (!string.Equals(auth, $"Bearer {expected}", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("""{"ok":false,"error":"Unauthorized."}""", Encoding.UTF8, "application/json")
                });
            }

            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.Equals(BridgeProtocolConstants.Routes.Telemetry, StringComparison.OrdinalIgnoreCase))
            {
                const string telemetryJson = """{"ok":true,"inWorld":true,"hasClientSession":true,"hasServerSession":true,"hasDefinitionManager":true,"hostilesAlive":2,"currentWaveNumber":1}""";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(telemetryJson, Encoding.UTF8, "application/json")
                });
            }

            if (path.Equals(BridgeProtocolConstants.Routes.Profile, StringComparison.OrdinalIgnoreCase))
            {
                const string profileJson = """{"ok":true,"threatScore":8,"threatCodename":"Sector Cadets","profile":{"presetId":"vanilla-standard","profileName":"Vanilla Standard"}}""";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(profileJson, Encoding.UTF8, "application/json")
                });
            }

            const string healthJson = """{"status":"ok","plugin":"SE2CombatDirectorBridge","phase":"Phase3Directors","version":"0.3.0-phase3","gameReady":true,"port":58422}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(healthJson, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class ConditionalOfflineHandler(Func<bool> isOnline, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!isOnline())
            {
                throw new HttpRequestException("Connection refused");
            }

            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class RecordingLauncher : ISe2LauncherService
    {
        public Se2LaunchRequest? LastRequest { get; private set; }
        public string GeneratedToken { get; set; } = "LAUNCH_GENERATED_TOKEN_11111111";

        public string? TryResolveSe2ExecutablePath(string? installDirOverride = null) => @"C:\Fake\SpaceEngineers2.exe";

        public string? TryResolvePluginDllPath(string? pluginDllPathOverride = null, string buildConfiguration = "Release") =>
            @"C:\Fake\SE2CombatDirectorBridge.dll";

        public Task<Se2LaunchResult> LaunchAsync(Se2LaunchRequest? request = null, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            var port = request?.Port ?? BridgeProtocolConstants.DefaultPort;
            var effectiveToken = string.IsNullOrWhiteSpace(request?.BearerToken) ? GeneratedToken : request.BearerToken.Trim();
            return Task.FromResult(new Se2LaunchResult(
                Launched: true,
                Port: port,
                BearerToken: effectiveToken,
                ExecutablePath: @"C:\Fake\SpaceEngineers2.exe",
                PluginDllPath: @"C:\Fake\SE2CombatDirectorBridge.dll",
                StatusMessage: $"Launched SE2 on {port}."));
        }
    }

    private static T WithCleanEnvironment<T>(Func<T> action)
    {
        var prevPort = Environment.GetEnvironmentVariable(BridgeProtocolConstants.PortEnvironmentVariable);
        var prevToken = Environment.GetEnvironmentVariable(BridgeProtocolConstants.TokenEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.PortEnvironmentVariable, null);
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.TokenEnvironmentVariable, null);
            return action();
        }
        finally
        {
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.PortEnvironmentVariable, prevPort);
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.TokenEnvironmentVariable, prevToken);
        }
    }

    private static BridgeConnectionViewModel CreateViewModel(
        ICombatBridgeClient client,
        ISe2LauncherService? launcher = null) =>
        new(
            client,
            launcher ?? new RecordingLauncher(),
            new ImmediateUiDispatcher(),
            NullErrorDialogService.Instance,
            NullShellService.Instance);

    [Fact]
    public async Task BridgeConnectionViewModel_RotatesBridgeTokenAcrossRestart_OnFirstSecondAndThirdProbes_WithoutPollutingOverrideBox()
    {
        var activeServerToken = "TOKEN_SESSION_1_AAAAAAAAAAAAAAAA";
        var tokenReader = new MutableTokenReader(activeServerToken);
        using var handler = new AuthEnforcingHandler(() => activeServerToken);
        using var http = new HttpClient(handler);

        using var client = WithCleanEnvironment(() => new CombatBridgeClient(initialOptions: null, http, tokenReader));
        using var vm = CreateViewModel(client);
        vm.AutoPollTelemetry = false;

        // User-override textbox must start empty even when bridge.token exists on disk
        Assert.Equal(string.Empty, vm.BearerToken);

        // Probe #1 against SE2 Session #1 -> 200 OK
        await vm.ProbeHealthCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal(string.Empty, vm.BearerToken);

        // SE2 restarts standalone and mints a brand-new bridge.token
        activeServerToken = "TOKEN_SESSION_2_BBBBBBBBBBBBBBBB";
        tokenReader.CurrentToken = activeServerToken;

        // 1st probe after rotation: 401 on stale TOKEN_1, re-reads TOKEN_2, retries once -> 200 OK
        await vm.ProbeHealthCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal(string.Empty, vm.BearerToken);
        Assert.Equal($"Bearer {activeServerToken}", handler.SeenAuthHeaders[^1]);

        // 2nd probe after rotation (the ViewModel stale-override 401 bug!): must succeed immediately with TOKEN_2 (health + telemetry)
        var authCountBeforeSecondProbe = handler.SeenAuthHeaders.Count;
        await vm.ProbeHealthCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal(string.Empty, vm.BearerToken);
        Assert.Equal(authCountBeforeSecondProbe + 2, handler.SeenAuthHeaders.Count);
        Assert.Equal($"Bearer {activeServerToken}", handler.SeenAuthHeaders[^2]);
        Assert.Equal($"Bearer {activeServerToken}", handler.SeenAuthHeaders[^1]);

        // 3rd probe via RefreshTelemetry + subsequent non-health endpoint also use rotated TOKEN_2 cleanly
        var authCountBeforeThirdProbe = handler.SeenAuthHeaders.Count;
        await vm.RefreshTelemetryCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal(authCountBeforeThirdProbe + 2, handler.SeenAuthHeaders.Count);

        var profile = await client.GetActiveBridgeProfileAsync();
        Assert.True(profile.Ok);
        Assert.Equal($"Bearer {activeServerToken}", handler.SeenAuthHeaders[^1]);
    }

    [Fact]
    public async Task BridgeConnectionViewModel_ExplicitUserOverride_IsNotOverriddenByBridgeTokenFile_UntilCleared()
    {
        const string serverToken = "TOKEN_STANDALONE_CCCCCCCCCCCCCCCC";
        var tokenReader = new MutableTokenReader(serverToken);
        using var handler = new AuthEnforcingHandler(() => serverToken);
        using var http = new HttpClient(handler);

        using var client = WithCleanEnvironment(() => new CombatBridgeClient(initialOptions: null, http, tokenReader));
        using var vm = CreateViewModel(client);
        vm.AutoPollTelemetry = false;

        // User explicitly enters a wrong token -> must NOT silently fall back to bridge.token
        vm.BearerToken = "wrong-user-typed-token";
        await vm.ProbeHealthCommand.ExecuteAsync(null);
        Assert.False(vm.IsConnected);
        Assert.Equal("Auth Required", vm.ConnectionBadgeText);
        Assert.Single(handler.SeenAuthHeaders);
        Assert.Equal("Bearer wrong-user-typed-token", handler.SeenAuthHeaders[0]);

        // Clearing the user override restores automatic bridge.token discovery
        vm.BearerToken = string.Empty;
        await vm.ProbeHealthCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal($"Bearer {serverToken}", handler.SeenAuthHeaders[^1]);

        // Next probe sends serverToken directly without a 401 round-trip
        var countBefore = handler.SeenAuthHeaders.Count;
        await vm.ProbeHealthCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal(countBefore + 2, handler.SeenAuthHeaders.Count);
    }

    [Fact]
    public async Task BridgeConnectionViewModel_LaunchSe2_KeepsOverrideBoxEmpty_AndRotatesIfSe2LaterRestartsStandalone()
    {
        string? activeServerToken = "NOT_RUNNING_YET";
        var tokenReader = new MutableTokenReader(null);
        var launcher = new RecordingLauncher();
        var serverOnline = false;

        using var handler = new AuthEnforcingHandler(() => activeServerToken);
        using var switchingHandler = new ConditionalOfflineHandler(() => serverOnline, handler);
        using var http = new HttpClient(switchingHandler);

        using var client = WithCleanEnvironment(() => new CombatBridgeClient(initialOptions: null, http, tokenReader));
        using var vm = CreateViewModel(client, launcher);
        vm.AutoPollTelemetry = false;

        // Launch with empty override box -> mints per-launch token WITHOUT polluting BearerToken textbox
        await vm.LaunchSe2Command.ExecuteAsync(null);
        Assert.NotNull(launcher.LastRequest);
        Assert.Null(launcher.LastRequest!.BearerToken);
        var launchToken = launcher.GeneratedToken;
        Assert.Equal(string.Empty, vm.BearerToken);

        // Launched SE2 comes online using launchToken (via env or bridge-session.json handoff)
        activeServerToken = launchToken;
        serverOnline = true;
        await vm.ProbeHealthCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal($"Bearer {launchToken}", handler.SeenAuthHeaders[^1]);

        // Later user closes SE2 and opens SE2 standalone (minting bridge.token = TOKEN_STANDALONE)
        activeServerToken = "TOKEN_STANDALONE_DDDDDDDDDDDDDDDD";
        tokenReader.CurrentToken = activeServerToken;

        await vm.ProbeHealthCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal(string.Empty, vm.BearerToken);
        Assert.Equal($"Bearer {activeServerToken}", handler.SeenAuthHeaders[^1]);

        // 2nd probe after standalone restart also succeeds cleanly with zero 401s
        var countBeforeSecondProbe = handler.SeenAuthHeaders.Count;
        await vm.ProbeHealthCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal(countBeforeSecondProbe + 2, handler.SeenAuthHeaders.Count);
    }

    [Fact]
    public async Task CombatBridgeClient_EnvTokenTakesPrecedenceOverBridgeTokenFile_EvenThroughViewModelProbe()
    {
        const string envToken = "ENV_TOKEN_EEEEEEEEEEEEEEEE";
        var tokenReader = new MutableTokenReader("FILE_TOKEN_FFFFFFFFFFFFFFFF");
        using var handler = new AuthEnforcingHandler(() => envToken);
        using var http = new HttpClient(handler);

        var prevPort = Environment.GetEnvironmentVariable(BridgeProtocolConstants.PortEnvironmentVariable);
        var prevToken = Environment.GetEnvironmentVariable(BridgeProtocolConstants.TokenEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.PortEnvironmentVariable, null);
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.TokenEnvironmentVariable, envToken);

            using var client = new CombatBridgeClient(initialOptions: null, http, tokenReader);
            using var vm = CreateViewModel(client);
            vm.AutoPollTelemetry = false;

            Assert.Equal(string.Empty, vm.BearerToken);

            await vm.ProbeHealthCommand.ExecuteAsync(null);
            Assert.True(vm.IsConnected);
            Assert.Equal(new[] { $"Bearer {envToken}", $"Bearer {envToken}" }, handler.SeenAuthHeaders);
            Assert.Equal(0, tokenReader.ReadCount);
        }
        finally
        {
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.PortEnvironmentVariable, prevPort);
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.TokenEnvironmentVariable, prevToken);
        }
    }

    [Fact]
    public async Task BridgeConnectionViewModel_AppCrashAndRestartAfterLaunchSe2_ReconnectsWithoutAuthRequired()
    {
        var activeServerToken = "NOT_RUNNING_YET";
        var tokenReader = new MutableTokenReader(null); // Steam relaunch deleted bridge-session.json and did not write bridge.token
        var launchSessionStore = new InMemoryLaunchSessionStore();
        var launcher = new RecordingLauncher();
        var serverOnline = false;

        using var handler = new AuthEnforcingHandler(() => activeServerToken);
        using var switchingHandler = new ConditionalOfflineHandler(() => serverOnline, handler);
        using var http = new HttpClient(switchingHandler);

        // Session 1: user launches SE2 from Combat Director (persists launch-session.json alongside bridge-session.json)
        using (var client1 = WithCleanEnvironment(() =>
                   new CombatBridgeClient(initialOptions: null, http, tokenReader, launchSessionTokenStore: launchSessionStore)))
        using (var vm1 = CreateViewModel(client1, launcher))
        {
            vm1.AutoPollTelemetry = false;
            await vm1.LaunchSe2Command.ExecuteAsync(null);
            launchSessionStore.SaveSession(BridgeProtocolConstants.DefaultPort, launcher.GeneratedToken);

            activeServerToken = launcher.GeneratedToken;
            serverOnline = true;

            await vm1.ProbeHealthCommand.ExecuteAsync(null);
            Assert.True(vm1.IsConnected);
        }

        // Session 2: Combat Director crashed and restarted while SE2 is still running (hours later, with bridge-session.json gone)
        launchSessionStore.NowUtc = launchSessionStore.NowUtc.AddHours(3);
        using var client2 = WithCleanEnvironment(() =>
            new CombatBridgeClient(initialOptions: null, http, tokenReader, launchSessionTokenStore: launchSessionStore));
        using var vm2 = CreateViewModel(client2, launcher);
        vm2.AutoPollTelemetry = false;

        Assert.Equal(string.Empty, vm2.BearerToken);
        Assert.False(client2.HasExplicitBearerTokenOverride);

        await vm2.ProbeHealthSilentAsync();
        Assert.True(vm2.IsConnected);
        Assert.NotEqual("Auth Required", vm2.ConnectionBadgeText);
        Assert.Equal($"Bearer {launcher.GeneratedToken}", handler.SeenAuthHeaders[^1]);

        // Subsequent probes keep authenticating cleanly
        await vm2.ProbeHealthCommand.ExecuteAsync(null);
        Assert.True(vm2.IsConnected);
        Assert.Equal(string.Empty, vm2.BearerToken);
    }

    [Fact]
    public async Task BridgeConnectionViewModel_AppRestartPrefersNewerLaunchSession_OverStaleBridgeTokenFile_AndRotatesIfStandaloneRestartedLater()
    {
        var t0 = new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
        var activeServerToken = "LAUNCH_SESSION_TOKEN_NEW";
        // Stale bridge.token left on disk from an older standalone crash
        var tokenReader = new MutableTokenReader("STALE_BRIDGE_TOKEN_OLD", timestampUtc: t0);
        var launchSessionStore = new InMemoryLaunchSessionStore { NowUtc = t0.AddMinutes(30) };
        launchSessionStore.SaveSession(BridgeProtocolConstants.DefaultPort, activeServerToken);

        using var handler = new AuthEnforcingHandler(() => activeServerToken);
        using var http = new HttpClient(handler);

        using var client = WithCleanEnvironment(() =>
            new CombatBridgeClient(initialOptions: null, http, tokenReader, launchSessionTokenStore: launchSessionStore));
        using var vm = CreateViewModel(client);
        vm.AutoPollTelemetry = false;

        // Picks newer launch-session.json immediately on first probe (zero 401s)
        await vm.ProbeHealthCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal($"Bearer {activeServerToken}", handler.SeenAuthHeaders[0]);

        // Later SE2 restarts standalone and writes a newer bridge.token -> 401 rotates to bridge.token
        activeServerToken = "STANDALONE_TOKEN_NEWEST";
        tokenReader.CurrentToken = activeServerToken;
        tokenReader.TimestampUtc = t0.AddHours(1);

        await vm.ProbeHealthCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal($"Bearer {activeServerToken}", handler.SeenAuthHeaders[^1]);

        // 2nd probe after standalone rotation succeeds without 401
        var countBefore = handler.SeenAuthHeaders.Count;
        await vm.ProbeHealthCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal(countBefore + 2, handler.SeenAuthHeaders.Count);
    }

    [Fact]
    public async Task CombatBridgeClient_FallsBackOn401FromStaleBridgeToken_ToPersistedLaunchSession_WhenTimestampsUnavailable()
    {
        const string launchToken = "PERSISTED_LAUNCH_TOKEN_XYZ";
        // Stub reader returns null timestamp (simulating unknown timestamp) and stale bridge.token
        var tokenReader = new MutableTokenReader("STALE_BRIDGE_TOKEN", timestampUtc: null);
        var launchSessionStore = new InMemoryLaunchSessionStore();
        launchSessionStore.SaveSession(BridgeProtocolConstants.DefaultPort, launchToken);

        using var handler = new AuthEnforcingHandler(() => launchToken);
        using var http = new HttpClient(handler);

        using var client = WithCleanEnvironment(() =>
            new CombatBridgeClient(initialOptions: null, http, tokenReader, launchSessionTokenStore: launchSessionStore));

        var health = await client.ProbeHealthAsync();
        Assert.True(health.IsReachable);
        Assert.Equal(new string?[] { "Bearer STALE_BRIDGE_TOKEN", $"Bearer {launchToken}" }, handler.SeenAuthHeaders);

        // Next call uses adopted launchToken directly
        var health2 = await client.ProbeHealthAsync();
        Assert.True(health2.IsReachable);
        Assert.Equal(3, handler.SeenAuthHeaders.Count);
        Assert.Equal($"Bearer {launchToken}", handler.SeenAuthHeaders[^1]);
    }

    [Fact]
    public async Task CombatBridgeClient_PersistedLaunchSession_DoesNotApplyToDifferentPort_AndNeverOverridesExplicitToken()
    {
        var launchSessionStore = new InMemoryLaunchSessionStore();
        launchSessionStore.SaveSession(58422, "TOKEN_FOR_58422");

        using var handler = new AuthEnforcingHandler(() => "TOKEN_FOR_58499");
        using var http = new HttpClient(handler);

        // Port 58499 must not send 58422's persisted launch token
        using var clientOtherPort = new CombatBridgeClient(
            new CombatBridgeClientOptions(BaseUrl: "http://127.0.0.1:58499", BearerToken: null),
            http,
            launchSessionTokenStore: launchSessionStore);
        var otherPortHealth = await clientOtherPort.ProbeHealthAsync();
        Assert.False(otherPortHealth.IsReachable);
        Assert.Equal(401, otherPortHealth.StatusCode);
        Assert.Equal(new string?[] { null }, handler.SeenAuthHeaders);

        // Explicit user override on port 58422 must never be replaced by persisted launch token
        using var handler58422 = new AuthEnforcingHandler(() => "TOKEN_FOR_58422");
        using var http58422 = new HttpClient(handler58422);
        using var clientExplicit = new CombatBridgeClient(
            new CombatBridgeClientOptions(BaseUrl: "http://127.0.0.1:58422", BearerToken: "WRONG_USER_OVERRIDE"),
            http58422,
            launchSessionTokenStore: launchSessionStore);
        var explicitHealth = await clientExplicit.ProbeHealthAsync();
        Assert.False(explicitHealth.IsReachable);
        Assert.Equal(401, explicitHealth.StatusCode);
        Assert.Single(handler58422.SeenAuthHeaders);
        Assert.Equal("Bearer WRONG_USER_OVERRIDE", handler58422.SeenAuthHeaders[0]);
    }
}
