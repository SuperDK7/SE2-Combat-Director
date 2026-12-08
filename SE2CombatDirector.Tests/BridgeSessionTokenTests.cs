using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Core.Bridge;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class FileBridgeSessionTokenReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SE2CD_tok_" + Guid.NewGuid().ToString("N"));
    private readonly FileBridgeSessionTokenReader _reader;

    public FileBridgeSessionTokenReaderTests()
    {
        Directory.CreateDirectory(_dir);
        _reader = new FileBridgeSessionTokenReader(_dir);
    }

    [Fact]
    public void Path_UsesBridgeTokenUnderTheRoot() =>
        Assert.Equal(Path.Combine(_dir, "bridge.token"), _reader.TokenFilePath);

    [Fact]
    public void ReturnsNull_WhenMissing() => Assert.Null(_reader.TryReadSessionToken());

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n  ")]
    public void ReturnsNull_WhenEmptyOrWhitespace(string content)
    {
        File.WriteAllText(_reader.TokenFilePath, content);
        Assert.Null(_reader.TryReadSessionToken());
    }

    [Fact]
    public void ReturnsNull_WhenLargerThanLimit()
    {
        File.WriteAllText(_reader.TokenFilePath, new string('a', BridgeProtocolConstants.MaxSessionTokenFileBytes + 1));
        Assert.Null(_reader.TryReadSessionToken());
    }

    [Fact]
    public void Accepts_ExactlyAtTheLimit()
    {
        var token = new string('a', BridgeProtocolConstants.MaxSessionTokenFileBytes);
        File.WriteAllText(_reader.TokenFilePath, token);
        Assert.Equal(token, _reader.TryReadSessionToken());
    }

    [Theory]
    [InlineData("abc def")]
    [InlineData("abc\u0001def")]
    [InlineData("abc\u00e9def")]
    public void ReturnsNull_WhenNotPrintableAscii(string content)
    {
        File.WriteAllText(_reader.TokenFilePath, content);
        Assert.Null(_reader.TryReadSessionToken());
    }

    [Fact]
    public void TrimsSurroundingWhitespace()
    {
        File.WriteAllText(_reader.TokenFilePath, "  deadbeef0123456789abcdef  \r\n");
        Assert.Equal("deadbeef0123456789abcdef", _reader.TryReadSessionToken());
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }
}

[Collection(ProcessEnvironmentCollection.Name)]
public sealed class CombatBridgeClientSessionTokenTests
{
    private const string HealthJson =
        """{"status":"ok","plugin":"SE2CombatDirectorBridge","phase":"Phase3Directors","version":"0.3.0-phase3","gameReady":true,"port":58422}""";

    private sealed class SequenceTokenReader(params string?[] tokens) : IBridgeSessionTokenReader
    {
        private int _index;

        public int Reads { get; private set; }

        public string? TryReadSessionToken()
        {
            Reads++;
            var i = Math.Min(_index, tokens.Length - 1);
            _index++;
            return tokens[i];
        }
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<string?> AuthHeaders { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            AuthHeaders.Add(request.Headers.Authorization?.ToString());
            return Task.FromResult(responder(request));
        }
    }

    private static HttpResponseMessage Ok() => new(HttpStatusCode.OK)
    {
        Content = new StringContent(HealthJson, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage Unauthorized() => new(HttpStatusCode.Unauthorized)
    {
        Content = new StringContent("""{"ok":false,"error":"Unauthorized."}""", Encoding.UTF8, "application/json")
    };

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

    [Fact]
    public void DefaultOptions_FallBackToSessionTokenFile_WhenEnvTokenAbsent()
    {
        var opts = WithCleanEnvironment(() => CombatBridgeClient.BuildDefaultOptionsFromEnvironment(new SequenceTokenReader("file-token")));
        Assert.Equal("file-token", opts.BearerToken);
    }

    [Fact]
    public void DefaultOptions_PreferEnvironmentToken_OverSessionTokenFile()
    {
        var prev = Environment.GetEnvironmentVariable(BridgeProtocolConstants.TokenEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.TokenEnvironmentVariable, "env-token");
            var opts = CombatBridgeClient.BuildDefaultOptionsFromEnvironment(new SequenceTokenReader("file-token"));
            Assert.Equal("env-token", opts.BearerToken);
        }
        finally
        {
            Environment.SetEnvironmentVariable(BridgeProtocolConstants.TokenEnvironmentVariable, prev);
        }
    }

    [Fact]
    public void DefaultOptions_WithoutReader_HaveNoTokenWhenEnvAbsent()
    {
        var opts = WithCleanEnvironment(() => CombatBridgeClient.BuildDefaultOptionsFromEnvironment());
        Assert.Null(opts.BearerToken);
    }

    [Fact]
    public async Task Client_AdoptsRotatedFileToken_AfterA401_WhenItsTokenCameFromTheFile()
    {
        // The plugin restarted and minted a new bridge.token: the first token (read at construction) is stale.
        var reader = new SequenceTokenReader("stale-token", "stale-token", "fresh-token");
        var handler = new RecordingHandler(req =>
            req.Headers.Authorization?.Parameter == "fresh-token" ? Ok() : Unauthorized());

        using var http = new HttpClient(handler);
        using var client = WithCleanEnvironment(() => new CombatBridgeClient(initialOptions: null, http, reader));
        Assert.Equal("stale-token", client.CurrentOptions.BearerToken);

        var result = await client.ProbeHealthAsync();

        Assert.True(result.IsReachable);
        Assert.Equal(2, handler.AuthHeaders.Count);
        Assert.Equal("Bearer stale-token", handler.AuthHeaders[0]);
        Assert.Equal("Bearer fresh-token", handler.AuthHeaders[1]);
        Assert.Equal("fresh-token", client.CurrentOptions.BearerToken);
    }

    [Fact]
    public async Task Client_AdoptsFileToken_WhenNoTokenIsConfigured()
    {
        var reader = new SequenceTokenReader("file-token");
        var handler = new RecordingHandler(req =>
            req.Headers.Authorization?.Parameter == "file-token" ? Ok() : Unauthorized());

        using var http = new HttpClient(handler);
        using var client = new CombatBridgeClient(new CombatBridgeClientOptions(), http, reader);

        var result = await client.ProbeHealthAsync();

        Assert.True(result.IsReachable);
        Assert.Equal(new string?[] { null, "Bearer file-token" }, handler.AuthHeaders);
    }

    [Fact]
    public async Task Client_NeverOverridesAnExplicitToken()
    {
        var reader = new SequenceTokenReader("file-token");
        var handler = new RecordingHandler(_ => Unauthorized());

        using var http = new HttpClient(handler);
        using var client = new CombatBridgeClient(
            new CombatBridgeClientOptions(BearerToken: "explicit-token"), http, reader);

        var result = await client.ProbeHealthAsync();

        Assert.False(result.IsReachable);
        Assert.Equal(401, result.StatusCode);
        Assert.Single(handler.AuthHeaders);
        Assert.Equal("explicit-token", client.CurrentOptions.BearerToken);
        Assert.Equal(0, reader.Reads);
    }

    [Fact]
    public async Task Client_RetriesAtMostOnce_WhenTheFileTokenIsAlsoRejected()
    {
        var reader = new SequenceTokenReader("file-token");
        var handler = new RecordingHandler(_ => Unauthorized());

        using var http = new HttpClient(handler);
        using var client = new CombatBridgeClient(new CombatBridgeClientOptions(), http, reader);

        var result = await client.ProbeHealthAsync();

        Assert.False(result.IsReachable);
        Assert.Equal(401, result.StatusCode);
        Assert.Equal(2, handler.AuthHeaders.Count);
    }

    [Fact]
    public async Task Client_WithoutReader_DoesNotRetry()
    {
        var handler = new RecordingHandler(_ => Unauthorized());

        using var http = new HttpClient(handler);
        using var client = new CombatBridgeClient(new CombatBridgeClientOptions(), http);

        var result = await client.ProbeHealthAsync();

        Assert.False(result.IsReachable);
        Assert.Single(handler.AuthHeaders);
    }

    [Fact]
    public async Task Client_DoesNotRetry_WhenTheFileHoldsTheSameToken()
    {
        var reader = new SequenceTokenReader("same-token");
        var handler = new RecordingHandler(_ => Unauthorized());

        using var http = new HttpClient(handler);
        using var client = new CombatBridgeClient(new CombatBridgeClientOptions(BearerToken: "same-token"), http, reader);

        // The configured token equals the file token but was supplied explicitly -> never replaced, single attempt.
        var result = await client.ProbeHealthAsync();
        Assert.Equal(401, result.StatusCode);
        Assert.Single(handler.AuthHeaders);
    }

    [Fact]
    public async Task Client_SetLaunchSessionToken_SendsLaunchToken_AndRotatesToBridgeTokenOn401()
    {
        var reader = new SequenceTokenReader("standalone-token");
        var expected = "launch-token";
        var handler = new RecordingHandler(req =>
            req.Headers.Authorization?.Parameter == expected ? Ok() : Unauthorized());

        using var http = new HttpClient(handler);
        using var client = WithCleanEnvironment(() => new CombatBridgeClient(initialOptions: null, http, reader));

        client.SetLaunchSessionToken("launch-token");
        Assert.False(client.HasExplicitBearerTokenOverride);
        Assert.Equal("launch-token", client.CurrentOptions.BearerToken);

        var first = await client.ProbeHealthAsync();
        Assert.True(first.IsReachable);
        Assert.Equal(["Bearer launch-token"], handler.AuthHeaders);

        // Configure with null BearerToken (as BridgeConnectionViewModel.TryApplyEndpointConfig does) preserves launch token
        client.Configure(new CombatBridgeClientOptions(BearerToken: null));
        Assert.False(client.HasExplicitBearerTokenOverride);
        Assert.Equal("launch-token", client.CurrentOptions.BearerToken);

        // Standalone restart invalidates launch-token and writes standalone-token into bridge.token
        expected = "standalone-token";
        var rotated = await client.ProbeHealthAsync();
        Assert.True(rotated.IsReachable);
        Assert.Equal(
            ["Bearer launch-token", "Bearer launch-token", "Bearer standalone-token"],
            handler.AuthHeaders);
        Assert.Equal("standalone-token", client.CurrentOptions.BearerToken);

        // Subsequent Configure(BearerToken: null) + probe keeps using standalone-token without a 401
        client.Configure(new CombatBridgeClientOptions(BearerToken: null));
        var secondProbe = await client.ProbeHealthAsync();
        Assert.True(secondProbe.IsReachable);
        Assert.Equal(4, handler.AuthHeaders.Count);
        Assert.Equal("Bearer standalone-token", handler.AuthHeaders[3]);
    }

    [Fact]
    public async Task Client_SetLaunchSessionToken_RejectsInvalidTokens_AndIsClearedByExplicitOverride()
    {
        var reader = new SequenceTokenReader("file-token");
        var handler = new RecordingHandler(_ => Unauthorized());

        using var http = new HttpClient(handler);
        using var client = new CombatBridgeClient(new CombatBridgeClientOptions(), http, reader);

        Assert.Throws<ArgumentException>(() => client.SetLaunchSessionToken("bad token"));
        Assert.Throws<ArgumentException>(() => client.SetLaunchSessionToken("bad\ntoken"));

        client.SetLaunchSessionToken("launch-token");
        Assert.Equal("launch-token", client.CurrentOptions.BearerToken);
        Assert.False(client.HasExplicitBearerTokenOverride);

        // Clearing via null/whitespace resets back to no token
        client.SetLaunchSessionToken("   ");
        Assert.Null(client.CurrentOptions.BearerToken);

        client.SetLaunchSessionToken("launch-token");
        Assert.Equal("launch-token", client.CurrentOptions.BearerToken);

        // Explicit manual override supersedes and clears the launch session token
        client.Configure(new CombatBridgeClientOptions(BearerToken: "manual-override"));
        Assert.True(client.HasExplicitBearerTokenOverride);
        Assert.Equal("manual-override", client.CurrentOptions.BearerToken);

        var rejected = await client.ProbeHealthAsync();
        Assert.Equal(401, rejected.StatusCode);
        Assert.Single(handler.AuthHeaders);
        Assert.Equal(0, reader.Reads);

        // Clearing manual override does not resurrect the superseded launch token
        client.Configure(new CombatBridgeClientOptions(BearerToken: null));
        Assert.False(client.HasExplicitBearerTokenOverride);
        Assert.Null(client.CurrentOptions.BearerToken);
    }
}
