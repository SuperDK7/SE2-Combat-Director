using System.Text;
using System.Text.Json;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Contracts.Serialization;

namespace SE2CombatDirector.Core.Launch;

/// <summary>
/// Atomic file-backed implementation of <see cref="IBridgeLaunchHandoffStore"/> storing
/// <c>bridge-session.json</c> under <c>%LocalAppData%\SE2 Combat Director\</c> (Decision D8).
/// </summary>
public sealed class FileBridgeLaunchHandoffStore : IBridgeLaunchHandoffStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly TimeProvider _timeProvider;
    private readonly int _maxAgeSeconds;

    public FileBridgeLaunchHandoffStore(
        TimeProvider? timeProvider = null,
        string? rootDirectoryOverride = null,
        int maxAgeSeconds = BridgeProtocolConstants.LaunchHandoffMaxAgeSeconds)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _maxAgeSeconds = Math.Max(1, maxAgeSeconds);

        var rootDir = string.IsNullOrWhiteSpace(rootDirectoryOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                BridgeProtocolConstants.AppDataFolderName)
            : Path.GetFullPath(rootDirectoryOverride);

        HandoffFilePath = Path.Combine(rootDir, BridgeProtocolConstants.LaunchHandoffFileName);
    }

    public string HandoffFilePath { get; }

    public void WriteHandoff(int port, string bearerToken)
    {
        if (port is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be between 1 and 65535.");
        }

        if (!BridgeLaunchHandoff.IsValidTokenFormat(bearerToken))
        {
            throw new ArgumentException("Bearer token must contain only printable ASCII non-whitespace characters.", nameof(bearerToken));
        }

        var dir = Path.GetDirectoryName(HandoffFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var handoff = new BridgeLaunchHandoff
        {
            Port = port,
            BearerToken = bearerToken.Trim(),
            IssuedUtc = _timeProvider.GetUtcNow()
        };

        var json = JsonSerializer.Serialize(handoff, CombatJsonOptions.Default);
        var tempPath = $"{HandoffFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, HandoffFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                }
            }
        }
    }

    public BridgeLaunchHandoff? TryConsumeFreshHandoff()
    {
        if (!File.Exists(HandoffFilePath))
        {
            return null;
        }

        BridgeLaunchHandoff? handoff = null;
        try
        {
            var json = File.ReadAllText(HandoffFilePath, Utf8NoBom);
            handoff = JsonSerializer.Deserialize<BridgeLaunchHandoff>(json, CombatJsonOptions.Compact);
        }
        catch
        {
            handoff = null;
        }
        finally
        {
            ClearHandoff();
        }

        if (handoff is null || !handoff.IsFreshAndValid(_timeProvider.GetUtcNow(), _maxAgeSeconds))
        {
            return null;
        }

        return handoff with { BearerToken = handoff.BearerToken.Trim() };
    }

    public void ClearHandoff()
    {
        try
        {
            if (File.Exists(HandoffFilePath))
            {
                File.Delete(HandoffFilePath);
            }
        }
        catch
        {
        }
    }
}
