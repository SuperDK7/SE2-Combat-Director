using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Core.Bridge;
using Xunit;

namespace SE2CombatDirector.Tests;

[Collection(ProcessEnvironmentCollection.Name)]
public sealed class CombatBridgeClientTests
{
    [Theory]
    [InlineData("http://example.com:58422")]
    [InlineData("http://192.168.1.50:58422")]
    [InlineData("ftp://127.0.0.1:58422")]
    [InlineData("http://user@127.0.0.1:58422")]
    [InlineData("http://127.0.0.1:58422?foo=bar")]
    [InlineData("http://127.0.0.1:58422#frag")]
    public void Configure_RejectsNonLoopbackOrMalformedBaseUrls(string invalidUrl)
    {
        using var client = new CombatBridgeClient(new CombatBridgeClientOptions());
        Assert.Throws<ArgumentException>(() => client.Configure(new CombatBridgeClientOptions(BaseUrl: invalidUrl)));
    }

    [Theory]
    [InlineData("http://127.0.0.1:58422")]
    [InlineData("http://localhost:58422")]
    [InlineData("http://[::1]:58422")]
    public void Configure_AcceptsLoopbackHosts(string validUrl)
    {
        using var client = new CombatBridgeClient(new CombatBridgeClientOptions());
        client.Configure(new CombatBridgeClientOptions(BaseUrl: validUrl, BearerToken: "ValidToken_123"));
        Assert.Equal(validUrl, client.CurrentOptions.BaseUrl);
    }

    [Fact]
    public void Configure_RejectsWhitespaceOrControlBearerToken()
    {
        using var client = new CombatBridgeClient(new CombatBridgeClientOptions());
        Assert.Throws<ArgumentException>(() =>
            client.Configure(new CombatBridgeClientOptions(BearerToken: "bad token with spaces")));
        Assert.Throws<ArgumentException>(() =>
            client.Configure(new CombatBridgeClientOptions(BearerToken: "bad\ntoken")));
    }

    [Fact]
    public void BuildDefaultOptionsFromEnvironment_ReadsPortAndToken()
    {
        var prevPort = Environment.GetEnvironmentVariable(BridgeProtocolConstants.PortEnvironmentVariable);
        var prevToken = Environment.GetEnvironmentVariable(BridgeProtocolConstants.TokenEnvironmentVariable);

        try
        {
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.PortEnvironmentVariable, "59123");
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.TokenEnvironmentVariable, "secret-token-xyz");

            var opts = CombatBridgeClient.BuildDefaultOptionsFromEnvironment();
            Assert.Equal("http://127.0.0.1:59123", opts.BaseUrl);
            Assert.Equal("secret-token-xyz", opts.BearerToken);
        }
        finally
        {
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.PortEnvironmentVariable, prevPort);
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.TokenEnvironmentVariable, prevToken);
        }
    }

    [Fact]
    public async Task ClientMethods_SerializeRequestsWithBearerAndParseResponses()
    {
        string? capturedProfileRequestBody = null;
        string? capturedAuthHeader = null;
        var seenPaths = new List<string>();

        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            seenPaths.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            capturedAuthHeader = req.Headers.Authorization?.ToString();

            if (req.Method == HttpMethod.Get && req.RequestUri.AbsolutePath == BridgeProtocolConstants.Routes.Health)
            {
                return JsonResponse("""
                    {"status":"ok","plugin":"SE2CombatDirectorBridge","phase":"Phase1","version":"1.0.0","gameReady":true,"port":58422,"capabilities":{"profileSync":true,"telemetry":true,"actions":true,"nativeKeenGrenadesDetected":false,"npcFragSubstituteSupported":false}}
                    """);
            }

            if (req.Method == HttpMethod.Get && req.RequestUri.AbsolutePath == BridgeProtocolConstants.Routes.Telemetry)
            {
                return JsonResponse("""
                    {"ok":true,"inWorld":true,"hasClientSession":true,"hasServerSession":true,"hasDefinitionManager":true,"trackedSpikeNpcs":4,"hostilesAlive":6,"boatmenAlive":2,"currentWaveNumber":3,"nearestGridBlockCount":650,"nearestGridMultiplier":1.75}
                    """);
            }

            if (req.Method == HttpMethod.Get && req.RequestUri.AbsolutePath == BridgeProtocolConstants.Routes.Profile)
            {
                return JsonResponse("""
                    {"ok":true,"threatScore":49,"threatCodename":"Deadeye Overwatch","profile":{"presetId":"ghost-recon-overwatch","profileName":"Ghost Recon & Overwatch","grenades":{"enableNpcFragSubstitute":true}}}
                    """);
            }

            if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath == BridgeProtocolConstants.Routes.Profile)
            {
                capturedProfileRequestBody = await req.Content!.ReadAsStringAsync(ct);
                return JsonResponse("""{"ok":true,"message":"Applied profile.","mutatedFieldsSnapshotted":14}""");
            }

            if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath == BridgeProtocolConstants.Routes.Reset)
            {
                return JsonResponse("""{"ok":true,"restoredFields":14,"despawnedNpcs":4,"removedSmoke":1}""");
            }

            if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath == "/api/v1/actions/spawn-wave")
            {
                return JsonResponse("""{"ok":true,"message":"Spawned 5 hostiles."}""");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        using var client = new CombatBridgeClient(
            new CombatBridgeClientOptions("http://127.0.0.1:58422", "TokenABC123"),
            http);

        var health = await client.ProbeHealthAsync();
        Assert.True(health.IsReachable);
        Assert.True(health.GameReady);
        Assert.Equal("1.0.0", health.PluginVersion);
        Assert.True(health.Capabilities?.ProfileSync);
        Assert.False(health.Capabilities?.NpcFragSubstituteSupported);
        Assert.Equal("Bearer TokenABC123", capturedAuthHeader);

        var telemetry = await client.GetTelemetryAsync();
        Assert.True(telemetry.Succeeded);
        Assert.NotNull(telemetry.Snapshot);
        Assert.Equal(4, telemetry.Snapshot.EffectiveTrackedPluginNpcs);
        Assert.Equal(6, telemetry.Snapshot.HostilesAlive);
        Assert.Equal(2, telemetry.Snapshot.BoatmenAlive);
        Assert.Equal(1.75, telemetry.Snapshot.NearestGridMultiplier);

        var activeProfile = await client.GetActiveBridgeProfileAsync();
        Assert.True(activeProfile.Ok);
        Assert.NotNull(activeProfile.Profile);
        Assert.False(activeProfile.Profile.Grenades.EnableNpcFragSubstitute);

        var unsafeToApply = BuiltInCombatPresets.ProtocolRambo with
        {
            Grenades = new GrenadeSettings { EnableNpcFragSubstitute = true },
            Safety = new SafetyGuardSettings { MaxActivePluginNpcs = 999 }
        };

        var applyResult = await client.ApplyProfileAsync(unsafeToApply);
        Assert.True(applyResult.Ok);
        Assert.Equal(14, applyResult.MutatedFieldsSnapshotted);
        Assert.NotNull(capturedProfileRequestBody);

        using var sentDoc = JsonDocument.Parse(capturedProfileRequestBody);
        var sentProfile = sentDoc.RootElement.GetProperty("profile");
        Assert.False(sentProfile.GetProperty("grenades").GetProperty("enableNpcFragSubstitute").GetBoolean());
        Assert.Equal(60, sentProfile.GetProperty("safety").GetProperty("maxActivePluginNpcs").GetInt32());

        var resetResult = await client.ResetToVanillaAsync();
        Assert.True(resetResult.Ok);
        Assert.Equal(14, resetResult.RestoredFields);
        Assert.Equal(4, resetResult.DespawnedNpcs);

        var actionResult = await client.InvokeActionAsync(BridgeProtocolConstants.Actions.SpawnWave, new { count = 5 });
        Assert.True(actionResult.Ok);
        Assert.Equal("Spawned 5 hostiles.", actionResult.Message);

        Assert.Contains("GET /health", seenPaths);
        Assert.Contains("GET /api/v1/telemetry", seenPaths);
        Assert.Contains("POST /api/v1/profile", seenPaths);
        Assert.Contains("POST /api/v1/reset", seenPaths);
        Assert.Contains("POST /api/v1/actions/spawn-wave", seenPaths);
    }

    [Fact]
    public async Task RealLoopbackTcpListener_ValidatesHostAuthAndJsonOverSocket()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        const string expectedToken = "LoopbackTestToken_42";

        var serverTask = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                using var tcp = await listener.AcceptTcpClientAsync();
                await using var stream = tcp.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);

                var requestLine = await reader.ReadLineAsync();
                string? auth = null;
                string? host = null;
                while (await reader.ReadLineAsync() is { Length: > 0 } headerLine)
                {
                    if (headerLine.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                    {
                        auth = headerLine["Authorization:".Length..].Trim();
                    }
                    else if (headerLine.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                    {
                        host = headerLine["Host:".Length..].Trim();
                    }
                }

                var isAuthorized = string.Equals(auth, $"Bearer {expectedToken}", StringComparison.Ordinal) &&
                                   string.Equals(host, $"127.0.0.1:{port}", StringComparison.Ordinal);

                var payload = !isAuthorized
                    ? """{"ok":false,"error":"Unauthorized."}"""
                    : requestLine!.StartsWith("GET /health", StringComparison.Ordinal)
                        ? $$$"""{"status":"ok","gameReady":true,"port":{{{port}}}}"""
                        : """{"ok":true,"restoredFields":2}""";

                var status = isAuthorized ? "200 OK" : "401 Unauthorized";
                var bodyBytes = Encoding.UTF8.GetBytes(payload);
                var header = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header);
                await stream.WriteAsync(bodyBytes);
                await stream.FlushAsync();
            }
        });

        using var unauthorizedClient = new CombatBridgeClient(new CombatBridgeClientOptions($"http://127.0.0.1:{port}", "wrong-token"));
        var denied = await unauthorizedClient.ProbeHealthAsync();
        Assert.False(denied.IsReachable);
        Assert.Equal(401, denied.StatusCode);

        using var authorizedClient = new CombatBridgeClient(new CombatBridgeClientOptions($"http://127.0.0.1:{port}", expectedToken));
        var ok = await authorizedClient.ProbeHealthAsync();
        Assert.True(ok.IsReachable);
        Assert.True(ok.GameReady);

        await serverTask;
    }

    [Fact]
    public async Task InvokeActionAsync_RejectsPathTraversalActionNames()
    {
        using var client = new CombatBridgeClient(new CombatBridgeClientOptions());
        await Assert.ThrowsAsync<ArgumentException>(() => client.InvokeActionAsync("../reset"));
        await Assert.ThrowsAsync<ArgumentException>(() => client.InvokeActionAsync("spawn?bad=1"));
    }

    [Fact]
    public async Task RunSpikeProbeAsync_And_ErrorHandling_WorkGracefully()
    {
        string? capturedSpikeBody = null;
        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == BridgeProtocolConstants.Routes.SpikeRun)
            {
                capturedSpikeBody = await req.Content!.ReadAsStringAsync(ct);
                return JsonResponse("""{"ok":true,"test":"P0-1","entityId":"123"}""");
            }

            if (req.RequestUri.AbsolutePath == BridgeProtocolConstants.Routes.Telemetry)
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("""{"ok":false,"error":"SE2 runtime not ready."}""", Encoding.UTF8, "application/json")
                };
            }

            throw new HttpRequestException("Connection refused");
        });

        using var http = new HttpClient(handler);
        using var client = new CombatBridgeClient(new CombatBridgeClientOptions(), http);

        var spike = await client.RunSpikeProbeAsync("P0-1", new { distance = 30, hostile = true });
        Assert.True(spike.Ok);
        Assert.NotNull(capturedSpikeBody);
        using var spikeDoc = JsonDocument.Parse(capturedSpikeBody);
        Assert.Equal("P0-1", spikeDoc.RootElement.GetProperty("test").GetString());
        Assert.Equal(30, spikeDoc.RootElement.GetProperty("distance").GetInt32());

        var failedTelemetry = await client.GetTelemetryAsync();
        Assert.False(failedTelemetry.Succeeded);
        Assert.Equal(500, failedTelemetry.StatusCode);
        Assert.Equal("SE2 runtime not ready.", failedTelemetry.ErrorMessage);

        var offlineHealth = await client.ProbeHealthAsync();
        Assert.False(offlineHealth.IsReachable);
        Assert.Contains("Connection refused", offlineHealth.ErrorMessage, StringComparison.Ordinal);
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }
}
