using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace SE2CombatDirector.Core.Launch;

/// <summary>
/// Shared atomic writer applying a Windows current-user-only <see cref="FileSecurity"/> ACL to sensitive loopback
/// token and handoff files (<c>A-07</c>).
/// </summary>
internal static class WindowsUserOnlyFileAcl
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void WriteAtomicallyWithUserOnlyAcl(string destinationPath, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(content);

        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (OperatingSystem.IsWindows())
            {
                WriteProtectedWindowsFile(tempPath, content);
            }
            else
            {
                File.WriteAllText(tempPath, content, Utf8NoBom);
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            if (OperatingSystem.IsWindows())
            {
                TryApplyUserOnlyAcl(destinationPath);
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
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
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
