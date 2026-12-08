namespace SE2CombatDirector.Core.Bridge;

/// <summary>
/// Reads the plugin-owned session Bearer token (<c>%LocalAppData%\SE2 Combat Director\bridge.token</c>) that
/// <c>SE2CombatDirectorBridge</c> generates when SE2 is launched without a launcher-supplied token
/// (standalone <c>-Mode Direct</c> launches, or a Steam relaunch whose handoff was lost).
/// </summary>
public interface IBridgeSessionTokenReader
{
    /// <summary>Returns the current session token, or <c>null</c> when the file is missing, empty, oversized or malformed.</summary>
    string? TryReadSessionToken();

    /// <summary>Returns the UTC last-modified timestamp of the session token source when available.</summary>
    DateTimeOffset? TryGetSessionTokenTimestampUtc() => null;
}
