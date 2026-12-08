using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Contracts.Serialization;
using SE2CombatDirector.Contracts.Validation;
using SE2CombatDirector.Core.Launch;

namespace SE2CombatDirector.Core.Bridge;

/// <summary>
/// Pure .NET 10 loopback-only HTTP client for <c>SE2CombatDirectorBridge</c> (<c>127.0.0.1:58422</c>).
/// Enforces loopback-only endpoints (prevents SSRF), printable ASCII Bearer tokens, disabled redirects/proxies,
/// and graceful degradation whenever Space Engineers 2 is not running.
/// </summary>
public sealed class CombatBridgeClient : ICombatBridgeClient, IDisposable
{
    private enum AdoptedTokenSource
    {
        None,
        SessionTokenFile,
        PersistedLaunchSession
    }

    private readonly Lock _stateLock = new();
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private volatile CombatBridgeClientOptions _options;
    private readonly IBridgeSessionTokenReader? _sessionTokenReader;
    private readonly ILaunchSessionTokenStore? _launchSessionTokenStore;
    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly bool _allowEnvironmentTokenFallback;
    private bool _hasExplicitBearerTokenOverride;
    private string? _launchSessionToken;
    private string? _adoptedToken;
    private AdoptedTokenSource _adoptedTokenSource;
    private int _disposed;

    public CombatBridgeClient(
        CombatBridgeClientOptions? initialOptions = null,
        HttpClient? httpClient = null,
        IBridgeSessionTokenReader? sessionTokenReader = null,
        Func<string, string?>? getEnvironmentVariable = null,
        ILaunchSessionTokenStore? launchSessionTokenStore = null)
    {
        _sessionTokenReader = sessionTokenReader;
        _launchSessionTokenStore = launchSessionTokenStore;
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        _allowEnvironmentTokenFallback = initialOptions is null;

        if (initialOptions is not null)
        {
            var validated = ValidateOptions(initialOptions);
            var explicitToken = string.IsNullOrWhiteSpace(validated.BearerToken)
                ? null
                : validated.BearerToken.Trim();
            _hasExplicitBearerTokenOverride = explicitToken is not null;
            _options = explicitToken is null
                ? validated
                : validated with { BearerToken = explicitToken };
        }
        else
        {
            var defaultOpts = BuildDefaultOptionsFromEnvironmentCore(
                sessionTokenReader,
                _getEnvironmentVariable,
                launchSessionTokenStore,
                out var adoptedSource);
            _options = ValidateOptions(defaultOpts);
            _hasExplicitBearerTokenOverride = false;

            if (adoptedSource == AdoptedTokenSource.SessionTokenFile &&
                sessionTokenReader is not null &&
                !string.IsNullOrWhiteSpace(_options.BearerToken))
            {
                var verifiedFileToken = TryReadValidFileToken(sessionTokenReader);
                if (verifiedFileToken is not null && !string.Equals(verifiedFileToken, _options.BearerToken, StringComparison.Ordinal))
                {
                    _options = _options with { BearerToken = verifiedFileToken };
                }

                _adoptedToken = string.Equals(verifiedFileToken, _options.BearerToken, StringComparison.Ordinal)
                    ? verifiedFileToken
                    : null;
                _adoptedTokenSource = _adoptedToken is not null ? AdoptedTokenSource.SessionTokenFile : AdoptedTokenSource.None;
            }
            else if (adoptedSource != AdoptedTokenSource.None && !string.IsNullOrWhiteSpace(_options.BearerToken))
            {
                _adoptedToken = _options.BearerToken;
                _adoptedTokenSource = adoptedSource;
            }
        }

        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false
        }, disposeHandler: true);
    }

    public CombatBridgeClientOptions CurrentOptions => _options;

    public bool HasExplicitBearerTokenOverride
    {
        get
        {
            lock (_stateLock)
            {
                return _hasExplicitBearerTokenOverride;
            }
        }
    }

    public void Configure(CombatBridgeClientOptions options)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var validated = ValidateOptions(options);
        var explicitOverride = string.IsNullOrWhiteSpace(validated.BearerToken)
            ? null
            : validated.BearerToken.Trim();

        lock (_stateLock)
        {
            if (explicitOverride is not null)
            {
                _hasExplicitBearerTokenOverride = true;
                _launchSessionToken = null;
                _options = validated with { BearerToken = explicitOverride };
            }
            else
            {
                _hasExplicitBearerTokenOverride = false;
                if (_adoptedTokenSource == AdoptedTokenSource.PersistedLaunchSession && _launchSessionTokenStore is not null)
                {
                    var port = TryGetEndpointPort(validated.BaseUrl);
                    var persisted = port is > 0
                        ? NormalizeValidTokenOrNull(_launchSessionTokenStore.TryReadSession(port.Value)?.BearerToken)
                        : null;
                    if (persisted is null)
                    {
                        _adoptedToken = null;
                        _adoptedTokenSource = AdoptedTokenSource.None;
                    }
                    else
                    {
                        _adoptedToken = persisted;
                    }
                }

                _options = validated with { BearerToken = ResolveNonOverrideTokenLocked() };
            }
        }
    }

    public void SetLaunchSessionToken(string? bearerToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        string? trimmed = null;
        if (!string.IsNullOrWhiteSpace(bearerToken))
        {
            trimmed = bearerToken.Trim();
            if (!IsPrintableAsciiToken(trimmed))
            {
                throw new ArgumentException(
                    "Combat Bridge BearerToken must contain only printable ASCII non-whitespace characters.",
                    nameof(bearerToken));
            }
        }

        lock (_stateLock)
        {
            _launchSessionToken = trimmed;
            if (!_hasExplicitBearerTokenOverride)
            {
                _options = _options with { BearerToken = ResolveNonOverrideTokenLocked() };
            }
        }
    }

    public Task<BridgeHealthCheckResult> ProbeHealthAsync(CancellationToken cancellationToken = default)
    {
        var opts = _options;
        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(opts.ProbeTimeoutMilliseconds, 250, 10_000));

        return SendJsonAsync(
            opts,
            HttpMethod.Get,
            BridgeProtocolConstants.Routes.Health,
            payload: null,
            timeout,
            onSuccess: (statusCode, body) =>
            {
                var health = JsonSerializer.Deserialize<BridgeHealthResponse>(body, CombatJsonOptions.Compact);
                if (health is null)
                {
                    return new BridgeHealthCheckResult(false, false, null, null, null, null, statusCode, "Empty health payload.");
                }

                var ok = string.Equals(health.Status, "ok", StringComparison.OrdinalIgnoreCase);
                return new BridgeHealthCheckResult(
                    IsReachable: ok,
                    GameReady: health.GameReady,
                    PluginVersion: health.Version,
                    Phase: health.Phase,
                    AppDataPath: health.AppDataPath,
                    LogPath: health.LogPath,
                    StatusCode: statusCode,
                    ErrorMessage: ok ? null : $"Unexpected health status '{health.Status}'.",
                    Capabilities: health.Capabilities);
            },
            onFailure: (statusCode, error) =>
                new BridgeHealthCheckResult(false, false, null, null, null, null, statusCode, error),
            cancellationToken);
    }

    public Task<BridgeTelemetryResult> GetTelemetryAsync(CancellationToken cancellationToken = default)
    {
        var opts = _options;
        return SendJsonAsync(
            opts,
            HttpMethod.Get,
            BridgeProtocolConstants.Routes.Telemetry,
            payload: null,
            GetStandardTimeout(opts),
            onSuccess: (statusCode, body) =>
            {
                var snapshot = JsonSerializer.Deserialize<CombatTelemetrySnapshot>(body, CombatJsonOptions.Compact);
                if (snapshot is null)
                {
                    return new BridgeTelemetryResult(false, null, statusCode, "Bridge returned an empty telemetry payload.");
                }

                return new BridgeTelemetryResult(
                    Succeeded: snapshot.Ok,
                    Snapshot: snapshot,
                    StatusCode: statusCode,
                    ErrorMessage: snapshot.Ok ? null : (snapshot.Error ?? "Telemetry returned ok=false."));
            },
            onFailure: (statusCode, error) => new BridgeTelemetryResult(false, null, statusCode, error),
            cancellationToken);
    }

    public Task<BridgeCampaignStateResponse> GetCampaignStateAsync(CancellationToken cancellationToken = default)
    {
        var opts = _options;
        return SendJsonAsync(
            opts,
            HttpMethod.Get,
            BridgeProtocolConstants.Routes.Campaign,
            payload: null,
            GetStandardTimeout(opts),
            onSuccess: (_, body) =>
            {
                var parsed = JsonSerializer.Deserialize<BridgeCampaignStateResponse>(body, CombatJsonOptions.Compact);
                return parsed ?? new BridgeCampaignStateResponse { Ok = false, Error = "Empty campaign response." };
            },
            onFailure: (_, error) => new BridgeCampaignStateResponse { Ok = false, Error = error },
            cancellationToken);
    }

    public Task<BridgeProfileStateResponse> GetActiveBridgeProfileAsync(CancellationToken cancellationToken = default)
    {
        var opts = _options;
        return SendJsonAsync(
            opts,
            HttpMethod.Get,
            BridgeProtocolConstants.Routes.Profile,
            payload: null,
            GetStandardTimeout(opts),
            onSuccess: (_, body) =>
            {
                var state = JsonSerializer.Deserialize<BridgeProfileStateResponse>(body, CombatJsonOptions.Compact);
                if (state is null)
                {
                    return new BridgeProfileStateResponse { Ok = false, Error = "Empty profile response." };
                }

                return state.Profile is null
                    ? state
                    : state with { Profile = CombatProfileSanitizer.Sanitize(state.Profile) };
            },
            onFailure: (_, error) => new BridgeProfileStateResponse { Ok = false, Error = error },
            cancellationToken);
    }

    public Task<BridgeOperationResponse> ApplyProfileAsync(
        CombatDirectorProfile profile,
        bool persistToDisk = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var sanitized = CombatProfileSanitizer.Sanitize(profile);
        var payload = new ApplyProfileRequest
        {
            Profile = sanitized,
            PersistToDisk = persistToDisk
        };

        return PostOperationAsync(BridgeProtocolConstants.Routes.Profile, payload, cancellationToken);
    }

    public Task<BridgeOperationResponse> ResetToVanillaAsync(CancellationToken cancellationToken = default) =>
        PostOperationAsync(BridgeProtocolConstants.Routes.Reset, payload: new { }, cancellationToken);

    public Task<BridgeActionResponse> InvokeActionAsync(
        string actionName,
        object? parameters = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionName);

        var cleaned = actionName.Trim().Trim('/');
        if (cleaned.Contains('/', StringComparison.Ordinal) ||
            cleaned.Contains('\\', StringComparison.Ordinal) ||
            cleaned.Contains('?', StringComparison.Ordinal) ||
            cleaned.Contains('#', StringComparison.Ordinal))
        {
            throw new ArgumentException("Action name must be a single path segment without separators or query delimiters.", nameof(actionName));
        }

        var route = BridgeProtocolConstants.Routes.ActionsPrefix + Uri.EscapeDataString(cleaned);
        return PostActionAsync(route, cleaned, parameters ?? new { }, cancellationToken);
    }

    public Task<BridgeActionResponse> RunSpikeProbeAsync(
        string testId,
        object? parameters = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(testId);

        var trimmedId = testId.Trim();
        var merged = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["test"] = trimmedId
        };

        if (parameters is not null)
        {
            var elem = JsonSerializer.SerializeToElement(parameters, CombatJsonOptions.Compact);
            if (elem.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in elem.EnumerateObject())
                {
                    if (!prop.Name.Equals("test", StringComparison.OrdinalIgnoreCase))
                    {
                        merged[prop.Name] = prop.Value;
                    }
                }
            }
        }

        return PostActionAsync(BridgeProtocolConstants.Routes.SpikeRun, trimmedId, merged, cancellationToken);
    }

    private Task<BridgeOperationResponse> PostOperationAsync(
        string route,
        object payload,
        CancellationToken cancellationToken)
    {
        var opts = _options;
        return SendJsonAsync(
            opts,
            HttpMethod.Post,
            route,
            payload,
            GetStandardTimeout(opts),
            onSuccess: (_, body) =>
            {
                var parsed = JsonSerializer.Deserialize<BridgeOperationResponse>(body, CombatJsonOptions.Compact);
                return parsed ?? new BridgeOperationResponse { Ok = false, Error = "Empty response from Combat Director bridge." };
            },
            onFailure: (_, error) => new BridgeOperationResponse { Ok = false, Error = error },
            cancellationToken);
    }

    private Task<BridgeActionResponse> PostActionAsync(
        string route,
        string actionName,
        object payload,
        CancellationToken cancellationToken)
    {
        var opts = _options;
        return SendJsonAsync(
            opts,
            HttpMethod.Post,
            route,
            payload,
            GetStandardTimeout(opts),
            onSuccess: (_, body) =>
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                var root = doc.RootElement.Clone();
                var ok = root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
                var msg = root.TryGetProperty("message", out var msgEl) ? msgEl.GetString() : null;
                var err = root.TryGetProperty("error", out var errEl) ? errEl.GetString() : null;

                return new BridgeActionResponse
                {
                    Ok = ok,
                    Action = actionName,
                    Message = msg,
                    Error = ok ? null : (err ?? "Bridge rejected action."),
                    RawPayload = root
                };
            },
            onFailure: (_, error) => new BridgeActionResponse
            {
                Ok = false,
                Action = actionName,
                Error = error
            },
            cancellationToken);
    }

    private async Task<TResult> SendJsonAsync<TResult>(
        CombatBridgeClientOptions opts,
        HttpMethod method,
        string route,
        object? payload,
        TimeSpan timeout,
        Func<int, string, TResult> onSuccess,
        Func<int?, string, TResult> onFailure,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        try
        {
            var (statusCode, reason, body) = await SendOnceAsync(opts, method, route, payload, cts.Token).ConfigureAwait(false);

            // The plugin mints a new bridge.token whenever it restarts without a launcher token. If the configured token is
            // the one we last read from that file (or none), re-read it once and retry once. Explicit user tokens are never replaced.
            if (statusCode == (int)HttpStatusCode.Unauthorized && TryAdoptRotatedSessionToken(opts, out var rotated))
            {
                (statusCode, reason, body) = await SendOnceAsync(rotated, method, route, payload, cts.Token).ConfigureAwait(false);
            }

            if (statusCode is < 200 or > 299)
            {
                var errorMessage = TryExtractError(body) ?? $"HTTP {statusCode} {reason}";
                return onFailure(statusCode, errorMessage);
            }

            return onSuccess(statusCode, body);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return onFailure(null, ex.Message);
        }
    }

    private async Task<(int StatusCode, string? Reason, string Body)> SendOnceAsync(
        CombatBridgeClientOptions opts,
        HttpMethod method,
        string route,
        object? payload,
        CancellationToken cancellationToken)
    {
        using var req = CreateRequest(method, opts, route);
        if (payload is not null)
        {
            var json = JsonSerializer.Serialize(payload, CombatJsonOptions.Compact);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ((int)resp.StatusCode, resp.ReasonPhrase, body);
    }

    private bool TryAdoptRotatedSessionToken(CombatBridgeClientOptions current, out CombatBridgeClientOptions rotated)
    {
        rotated = current;
        if (_sessionTokenReader is null && _launchSessionTokenStore is null)
        {
            return false;
        }

        string? configured;
        lock (_stateLock)
        {
            if (_hasExplicitBearerTokenOverride)
            {
                return false; // an explicit manual user override: never replace it
            }

            configured = string.IsNullOrWhiteSpace(current.BearerToken) ? null : current.BearerToken.Trim();
            var envToken = _allowEnvironmentTokenFallback ? ReadValidEnvToken(_getEnvironmentVariable) : null;
            if (envToken is not null && _launchSessionToken is null && string.Equals(configured, envToken, StringComparison.Ordinal))
            {
                return false; // an explicit environment token: never override with bridge.token or launch-session.json
            }

            // Only adopt/rotate when the failing token was absent, came from disk (bridge.token / launch-session.json), or came from SetLaunchSessionToken.
            if (configured is not null &&
                !string.Equals(configured, _adoptedToken, StringComparison.Ordinal) &&
                !string.Equals(configured, _launchSessionToken, StringComparison.Ordinal))
            {
                return false;
            }
        }

        var targetPort = TryGetEndpointPort(current.BaseUrl);
        var fileToken = _sessionTokenReader is null ? null : TryReadValidFileToken(_sessionTokenReader);
        var fileTimestamp = fileToken is null ? null : _sessionTokenReader?.TryGetSessionTokenTimestampUtc();
        var launchEntry = targetPort is > 0 && _launchSessionTokenStore is not null
            ? _launchSessionTokenStore.TryReadSession(targetPort.Value)
            : null;
        var launchToken = NormalizeValidTokenOrNull(launchEntry?.BearerToken);

        var (candidate, candidateSource) = SelectTokenCandidate(
            excludedToken: configured,
            fileToken,
            fileTimestamp,
            launchToken,
            launchEntry?.IssuedUtc);

        if (candidate is null || candidateSource == AdoptedTokenSource.None)
        {
            return false;
        }

        lock (_stateLock)
        {
            if (_hasExplicitBearerTokenOverride)
            {
                return false;
            }

            if (string.Equals(configured, _launchSessionToken, StringComparison.Ordinal))
            {
                _launchSessionToken = null;
            }

            _adoptedToken = candidate;
            _adoptedTokenSource = candidateSource;
            rotated = current with { BearerToken = candidate };
            _options = _options with { BearerToken = candidate };
            return true;
        }
    }

    private string? ResolveNonOverrideTokenLocked()
    {
        if (!string.IsNullOrWhiteSpace(_launchSessionToken))
        {
            return _launchSessionToken;
        }

        if (_allowEnvironmentTokenFallback)
        {
            var envToken = ReadValidEnvToken(_getEnvironmentVariable);
            if (envToken is not null)
            {
                return envToken;
            }
        }

        return _adoptedToken;
    }

    private static (string? Token, AdoptedTokenSource Source) SelectTokenCandidate(
        string? excludedToken,
        string? fileToken,
        DateTimeOffset? fileTimestampUtc,
        string? launchToken,
        DateTimeOffset? launchIssuedUtc)
    {
        var fileValid = fileToken is not null && !string.Equals(fileToken, excludedToken, StringComparison.Ordinal);
        var launchValid = launchToken is not null && !string.Equals(launchToken, excludedToken, StringComparison.Ordinal);

        if (fileValid && launchValid)
        {
            if (fileTimestampUtc is { } ft && launchIssuedUtc is { } lt && ft < lt)
            {
                return (launchToken, AdoptedTokenSource.PersistedLaunchSession);
            }

            return (fileToken, AdoptedTokenSource.SessionTokenFile);
        }

        if (fileValid)
        {
            return (fileToken, AdoptedTokenSource.SessionTokenFile);
        }

        if (launchValid)
        {
            return (launchToken, AdoptedTokenSource.PersistedLaunchSession);
        }

        return (null, AdoptedTokenSource.None);
    }

    private static int? TryGetEndpointPort(string? baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Port is > 0 and <= 65535
            ? uri.Port
            : null;

    private static string? ReadValidEnvToken(Func<string, string?> getEnvironmentVariable) =>
        NormalizeValidTokenOrNull(getEnvironmentVariable(BridgeProtocolConstants.TokenEnvironmentVariable));

    private static string? TryReadValidFileToken(IBridgeSessionTokenReader reader) =>
        NormalizeValidTokenOrNull(reader.TryReadSessionToken());

    private static string? NormalizeValidTokenOrNull(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        return IsPrintableAsciiToken(trimmed) ? trimmed : null;
    }

    private static bool IsPrintableAsciiToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (ch <= 0x20 || ch >= 0x7F)
            {
                return false;
            }
        }

        return true;
    }

    public static CombatBridgeClientOptions BuildDefaultOptionsFromEnvironment(
        IBridgeSessionTokenReader? sessionTokenReader = null) =>
        BuildDefaultOptionsFromEnvironment(sessionTokenReader, getEnvironmentVariable: null);

    public static CombatBridgeClientOptions BuildDefaultOptionsFromEnvironment(
        IBridgeSessionTokenReader? sessionTokenReader,
        Func<string, string?>? getEnvironmentVariable) =>
        BuildDefaultOptionsFromEnvironmentCore(sessionTokenReader, getEnvironmentVariable, launchSessionTokenStore: null, out _);

    private static CombatBridgeClientOptions BuildDefaultOptionsFromEnvironmentCore(
        IBridgeSessionTokenReader? sessionTokenReader,
        Func<string, string?>? getEnvironmentVariable,
        ILaunchSessionTokenStore? launchSessionTokenStore,
        out AdoptedTokenSource adoptedSource)
    {
        var getEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        var portRaw = getEnv(BridgeProtocolConstants.PortEnvironmentVariable);
        var port = int.TryParse(portRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                   parsed is > 0 and <= 65535
            ? parsed
            : BridgeProtocolConstants.DefaultPort;

        var envToken = ReadValidEnvToken(getEnv);
        if (envToken is not null)
        {
            adoptedSource = AdoptedTokenSource.None;
            return new CombatBridgeClientOptions(
                BaseUrl: $"http://{BridgeProtocolConstants.LoopbackHost}:{port}",
                BearerToken: envToken);
        }

        // Standalone launch vs launcher crash recovery: pick the newer valid token among bridge.token and launch-session.json.
        var fileToken = sessionTokenReader is null ? null : TryReadValidFileToken(sessionTokenReader);
        var fileTimestamp = fileToken is null ? null : sessionTokenReader?.TryGetSessionTokenTimestampUtc();
        var launchEntry = launchSessionTokenStore?.TryReadSession(port);
        var launchToken = NormalizeValidTokenOrNull(launchEntry?.BearerToken);

        var (token, source) = SelectTokenCandidate(
            excludedToken: null,
            fileToken,
            fileTimestamp,
            launchToken,
            launchEntry?.IssuedUtc);

        adoptedSource = source;
        return new CombatBridgeClientOptions(
            BaseUrl: $"http://{BridgeProtocolConstants.LoopbackHost}:{port}",
            BearerToken: token);
    }

    public static CombatBridgeClientOptions ValidateOptions(CombatBridgeClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !IsStrictLoopbackAuthorityHost(uri) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new ArgumentException(
                "Combat Bridge BaseUrl must be a loopback http(s) URI (127.0.0.1, [::1], or localhost) with no credentials, query, or fragment.",
                nameof(options));
        }

        if (!string.IsNullOrWhiteSpace(options.BearerToken) && !IsPrintableAsciiToken(options.BearerToken.Trim()))
        {
            throw new ArgumentException(
                "Combat Bridge BearerToken must contain only printable ASCII non-whitespace characters.",
                nameof(options));
        }

        return options;
    }

    private static bool IsStrictLoopbackAuthorityHost(Uri uri)
    {
        var orig = uri.OriginalString;
        var schemeEnd = orig.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
        {
            return false;
        }

        var afterScheme = orig[(schemeEnd + 3)..];
        var slashIdx = afterScheme.IndexOf('/');
        var authority = slashIdx >= 0 ? afterScheme[..slashIdx] : afterScheme;

        string rawHost;
        if (authority.StartsWith('['))
        {
            var close = authority.IndexOf(']');
            if (close <= 1)
            {
                return false;
            }

            rawHost = authority[1..close];
        }
        else
        {
            var colon = authority.IndexOf(':');
            rawHost = colon >= 0 ? authority[..colon] : authority;
        }

        if (rawHost.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(rawHost, out var ip) && IPAddress.IsLoopback(ip);
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, CombatBridgeClientOptions opts, string route)
    {
        var baseTrimmed = opts.BaseUrl.TrimEnd('/');
        var req = new HttpRequestMessage(method, $"{baseTrimmed}{route}");
        if (!string.IsNullOrWhiteSpace(opts.BearerToken))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", opts.BearerToken.Trim());
        }

        return req;
    }

    private static TimeSpan GetStandardTimeout(CombatBridgeClientOptions opts) =>
        TimeSpan.FromSeconds(Math.Clamp(opts.TimeoutSeconds, 1, 60));

    private static string? TryExtractError(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("error", out var errEl) &&
                errEl.ValueKind == JsonValueKind.String)
            {
                return errEl.GetString();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }
}
