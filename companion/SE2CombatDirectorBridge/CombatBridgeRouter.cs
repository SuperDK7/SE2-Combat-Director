namespace SE2CombatDirectorBridge;

using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Contracts.Serialization;

/// <summary>
/// Combat Director endpoint routing. HTTP framing, Host/Origin/Bearer/Content-Type enforcement, body limits and
/// connection lifetime are handled by <c>SE2-ProtoBridge-Core</c>'s <c>BridgeLoopbackServer</c>; this class only maps
/// already-authenticated requests to the plugin's delegates and shapes responses with <see cref="CombatJsonOptions.Compact"/>
/// so the wire contract the desktop app depends on is unchanged.
/// </summary>
internal sealed class CombatBridgeRouter
{
    private static readonly JsonSerializerOptions JsonOptions = CombatJsonOptions.Compact;

    private static bool IsSpikeEndpointEnabled()
    {
#if DEBUG
        return true;
#else
        var flag = Environment.GetEnvironmentVariable("SE2_COMBAT_DIRECTOR_ENABLE_SPIKE");
        return string.Equals(flag, "1", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase);
#endif
    }

    private readonly Func<BridgeHealthResponse> _getHealth;
    private readonly Func<CancellationToken, Task<BridgeProfileStateResponse>> _getProfileAsync;
    private readonly Func<CombatDirectorProfile, bool, CancellationToken, Task<BridgeOperationResponse>> _applyProfileAsync;
    private readonly Func<CancellationToken, Task<object>> _getTelemetryAsync;
    private readonly Func<CancellationToken, Task<BridgeCampaignStateResponse>>? _getCampaignAsync;
    private readonly Func<string, JsonElement?, CancellationToken, Task<object>> _runSpikeTestAsync;
    private readonly Func<CancellationToken, Task<object>> _resetAsync;

    public CombatBridgeRouter(
        Func<BridgeHealthResponse> getHealth,
        Func<CancellationToken, Task<BridgeProfileStateResponse>> getProfileAsync,
        Func<CombatDirectorProfile, bool, CancellationToken, Task<BridgeOperationResponse>> applyProfileAsync,
        Func<CancellationToken, Task<object>> getTelemetryAsync,
        Func<string, JsonElement?, CancellationToken, Task<object>> runSpikeTestAsync,
        Func<CancellationToken, Task<object>> resetAsync,
        Func<CancellationToken, Task<BridgeCampaignStateResponse>>? getCampaignAsync = null)
    {
        _getHealth = getHealth ?? throw new ArgumentNullException(nameof(getHealth));
        _getProfileAsync = getProfileAsync ?? throw new ArgumentNullException(nameof(getProfileAsync));
        _applyProfileAsync = applyProfileAsync ?? throw new ArgumentNullException(nameof(applyProfileAsync));
        _getTelemetryAsync = getTelemetryAsync ?? throw new ArgumentNullException(nameof(getTelemetryAsync));
        _runSpikeTestAsync = runSpikeTestAsync ?? throw new ArgumentNullException(nameof(runSpikeTestAsync));
        _resetAsync = resetAsync ?? throw new ArgumentNullException(nameof(resetAsync));
        _getCampaignAsync = getCampaignAsync;
    }

    public async Task<BridgeHttpResponse> HandleAsync(BridgeHttpRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var path = request.Path;
        var isGet = request.Method == "GET";
        var isPost = request.Method == "POST";

        if (isGet && path.Equals(BridgeProtocolConstants.Routes.Health, StringComparison.OrdinalIgnoreCase))
        {
            return Ok(_getHealth());
        }

        if (isGet && path.Equals(BridgeProtocolConstants.Routes.Profile, StringComparison.OrdinalIgnoreCase))
        {
            return Ok(await _getProfileAsync(ct).ConfigureAwait(false));
        }

        if (isPost && path.Equals(BridgeProtocolConstants.Routes.Profile, StringComparison.OrdinalIgnoreCase))
        {
            if (!TryParseApplyProfileBody(request.Body, out var profile, out var persistToDisk, out var parseError))
            {
                return BridgeHttpResponse.Json(
                    400,
                    "Bad Request",
                    new BridgeOperationResponse { Ok = false, Error = parseError },
                    JsonOptions);
            }

            return Ok(await _applyProfileAsync(profile!, persistToDisk, ct).ConfigureAwait(false));
        }

        if (isGet &&
            (path.Equals(BridgeProtocolConstants.Routes.Telemetry, StringComparison.OrdinalIgnoreCase) ||
             (IsSpikeEndpointEnabled() && path.Equals(BridgeProtocolConstants.Routes.SpikeStatus, StringComparison.OrdinalIgnoreCase))))
        {
            return Ok(await _getTelemetryAsync(ct).ConfigureAwait(false));
        }

        if (isGet && path.Equals(BridgeProtocolConstants.Routes.Campaign, StringComparison.OrdinalIgnoreCase) && _getCampaignAsync is not null)
        {
            return Ok(await _getCampaignAsync(ct).ConfigureAwait(false));
        }

        if (isPost && path.Equals(BridgeProtocolConstants.Routes.Reset, StringComparison.OrdinalIgnoreCase))
        {
            return Ok(await _resetAsync(ct).ConfigureAwait(false));
        }

        if (isPost &&
            ((IsSpikeEndpointEnabled() && path.Equals(BridgeProtocolConstants.Routes.SpikeRun, StringComparison.OrdinalIgnoreCase)) ||
             path.StartsWith(BridgeProtocolConstants.Routes.ActionsPrefix, StringComparison.OrdinalIgnoreCase)))
        {
            return await HandleActionAsync(path, request.Body, ct).ConfigureAwait(false);
        }

        return new BridgeHttpResponse(404, "Not Found", """{"ok":false,"error":"Unknown Combat Director bridge endpoint."}""");
    }

    private async Task<BridgeHttpResponse> HandleActionAsync(string path, string body, CancellationToken ct)
    {
        string testId;
        JsonElement? parameters = null;

        if (path.StartsWith(BridgeProtocolConstants.Routes.ActionsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            testId = path[BridgeProtocolConstants.Routes.ActionsPrefix.Length..].Trim('/');
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    parameters = doc.RootElement.Clone();
                }
                catch (JsonException)
                {
                    return MalformedJson();
                }
            }
        }
        else
        {
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                testId = doc.RootElement.TryGetProperty("test", out var testProp) && testProp.ValueKind == JsonValueKind.String
                    ? (testProp.GetString() ?? string.Empty).Trim()
                    : string.Empty;
                parameters = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                return MalformedJson();
            }
        }

        if (string.IsNullOrWhiteSpace(testId))
        {
            return new BridgeHttpResponse(
                400,
                "Bad Request",
                """{"ok":false,"error":"Missing 'test' identifier (e.g. P0-1..P0-15)."}""");
        }

        return Ok(await _runSpikeTestAsync(testId, parameters, ct).ConfigureAwait(false));
    }

    private static BridgeHttpResponse Ok(object payload) =>
        BridgeHttpResponse.Json(200, "OK", payload, JsonOptions);

    private static BridgeHttpResponse MalformedJson() =>
        new(400, "Bad Request", """{"ok":false,"error":"Malformed JSON payload."}""");

    private static bool TryParseApplyProfileBody(
        string? body,
        out CombatDirectorProfile? profile,
        out bool persistToDisk,
        out string error)
    {
        profile = null;
        persistToDisk = true;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(body))
        {
            error = "Missing profile payload.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Profile request payload must be a JSON object.";
                return false;
            }

            if (doc.RootElement.TryGetProperty("profile", out _))
            {
                var req = JsonSerializer.Deserialize<ApplyProfileRequest>(body, JsonOptions);
                if (req?.Profile is null)
                {
                    error = "Invalid ApplyProfileRequest payload.";
                    return false;
                }

                profile = req.Profile;
                persistToDisk = req.PersistToDisk;
                return true;
            }

            profile = JsonSerializer.Deserialize<CombatDirectorProfile>(body, JsonOptions);
            if (profile is null)
            {
                error = "Invalid CombatDirectorProfile payload.";
                return false;
            }

            return true;
        }
        catch (JsonException ex)
        {
            error = $"Malformed profile JSON payload: {ex.Message}";
            return false;
        }
    }
}
