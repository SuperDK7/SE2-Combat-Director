using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Contracts.Serialization;

namespace SE2CombatDirector.Core.Launch;

/// <summary>
/// Atomic, user-ACL-protected file store for <c>launch-session.json</c> under
/// <c>%LocalAppData%\SE2 Combat Director\</c>. Unlike <c>bridge-session.json</c>, this record is
/// retained across app crashes/restarts and is not bounded by the 180 s Steam handoff TTL.
/// </summary>
public sealed class FileLaunchSessionTokenStore : ILaunchSessionTokenStore
{
    private const int MaxSessionFileBytes = 16 * 1024;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly TimeProvider _timeProvider;

    public FileLaunchSessionTokenStore(
        TimeProvider? timeProvider = null,
        string? rootDirectoryOverride = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;

        var rootDir = string.IsNullOrWhiteSpace(rootDirectoryOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                BridgeProtocolConstants.AppDataFolderName)
            : Path.GetFullPath(rootDirectoryOverride);

        SessionFilePath = Path.Combine(rootDir, BridgeProtocolConstants.LaunchSessionFileName);
    }

    public string SessionFilePath { get; }

    public void SaveSession(int port, string bearerToken)
    {
        if (port is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be between 1 and 65535.");
        }

        if (!BridgeLaunchHandoff.IsValidTokenFormat(bearerToken))
        {
            throw new ArgumentException("Bearer token must contain only printable ASCII non-whitespace characters.", nameof(bearerToken));
        }

        var dir = Path.GetDirectoryName(SessionFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var payload = new BridgeLaunchHandoff
        {
            Port = port,
            BearerToken = bearerToken.Trim(),
            IssuedUtc = _timeProvider.GetUtcNow()
        };

        var json = JsonSerializer.Serialize(payload, CombatJsonOptions.Default);
        var tempPath = $"{SessionFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (OperatingSystem.IsWindows())
            {
                WriteProtectedWindowsFile(tempPath, json);
            }
            else
            {
                File.WriteAllText(tempPath, json, Utf8NoBom);
            }

            File.Move(tempPath, SessionFilePath, overwrite: true);
            if (OperatingSystem.IsWindows())
            {
                TryApplyUserOnlyAcl(SessionFilePath);
            }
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

    public BridgeLaunchHandoff? TryReadSession(int port)
    {
        if (port is <= 0 or > 65535)
        {
            return null;
        }

        try
        {
            var info = new FileInfo(SessionFilePath);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxSessionFileBytes)
            {
                return null;
            }

            var json = File.ReadAllText(SessionFilePath, Utf8NoBom);
            var payload = JsonSerializer.Deserialize<BridgeLaunchHandoff>(json, CombatJsonOptions.Compact);
            if (payload is null ||
                payload.Port != port ||
                payload.IssuedUtc == default ||
                !BridgeLaunchHandoff.IsValidTokenFormat(payload.BearerToken))
            {
                return null;
            }

            return payload with { BearerToken = payload.BearerToken.Trim() };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void ClearSession()
    {
        try
        {
            if (File.Exists(SessionFilePath))
            {
                File.Delete(SessionFilePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [SupportedOSPlatform("windows")]
    private static void WriteProtectedWindowsFile(string path, string content)
    {
        var security = CreateUserOnlySecurity();
        using var stream = new FileInfo(path).Create(
            FileMode.CreateNew,
            FileSystemRights.Write | FileSystemRights.ReadPermissions | FileSystemRights.ChangePermissions,
            FileShare.None,
            bufferSize: 4096,
            FileOptions.None,
            security);
        var bytes = Utf8NoBom.GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
    }

    [SupportedOSPlatform("windows")]
    private static void TryApplyUserOnlyAcl(string path)
    {
        try
        {
            new FileInfo(path).SetAccessControl(CreateUserOnlySecurity());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [SupportedOSPlatform("windows")]
    private static FileSecurity CreateUserOnlySecurity()
    {
        var user = WindowsIdentity.GetCurrent().User
                   ?? throw new InvalidOperationException("Unable to resolve current Windows user SID for token ACL.");

        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        return security;
    }
}
