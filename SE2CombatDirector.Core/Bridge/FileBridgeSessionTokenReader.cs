using System.Text;
using SE2CombatDirector.Contracts;

namespace SE2CombatDirector.Core.Bridge;

/// <summary>
/// File-backed <see cref="IBridgeSessionTokenReader"/>. Applies the same guards as the SE2-ProtoBridge-Core plugin side:
/// the file must exist, be non-empty and at most <see cref="BridgeProtocolConstants.MaxSessionTokenFileBytes"/> bytes,
/// and contain only printable ASCII (no whitespace) after trimming. The token itself is never logged.
/// </summary>
public sealed class FileBridgeSessionTokenReader : IBridgeSessionTokenReader
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public FileBridgeSessionTokenReader(string? rootDirectoryOverride = null)
    {
        var rootDir = string.IsNullOrWhiteSpace(rootDirectoryOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                BridgeProtocolConstants.AppDataFolderName)
            : Path.GetFullPath(rootDirectoryOverride);

        TokenFilePath = Path.Combine(rootDir, BridgeProtocolConstants.SessionTokenFileName);
    }

    public string TokenFilePath { get; }

    public string? TryReadSessionToken()
    {
        try
        {
            var info = new FileInfo(TokenFilePath);
            if (!info.Exists || info.Length <= 0 || info.Length > BridgeProtocolConstants.MaxSessionTokenFileBytes)
            {
                return null;
            }

            var trimmed = File.ReadAllText(TokenFilePath, Utf8NoBom).Trim();
            if (trimmed.Length == 0)
            {
                return null;
            }

            foreach (var ch in trimmed)
            {
                if (ch <= 0x20 || ch >= 0x7F)
                {
                    return null;
                }
            }

            return trimmed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public DateTimeOffset? TryGetSessionTokenTimestampUtc()
    {
        try
        {
            var info = new FileInfo(TokenFilePath);
            return info.Exists ? new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
