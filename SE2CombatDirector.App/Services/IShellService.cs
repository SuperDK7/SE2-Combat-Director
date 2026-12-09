using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// Encapsulates OS shell actions (opening folders, creating a Windows Desktop shortcut) so ViewModels stay
/// decoupled from <see cref="Process"/>, COM, and filesystem APIs (<c>R-07</c>).
/// </summary>
public interface IShellService
{
    bool TryOpenFolder(string folderPath, out string? errorMessage);

    bool TryCreateDesktopShortcut(
        string shortcutName,
        string targetExePath,
        string description,
        out string? createdShortcutPath,
        out string? errorMessage);
}

/// <summary>
/// Windows File Explorer &amp; native COM <c>IShellLinkW</c> implementation of <see cref="IShellService"/>
/// (zero child PowerShell processes spawned).
/// </summary>
public sealed class WpfShellService : IShellService
{
    public bool TryOpenFolder(string folderPath, out string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            errorMessage = "Folder path is empty.";
            return false;
        }

        try
        {
            Directory.CreateDirectory(folderPath);
            Process.Start(new ProcessStartInfo
            {
                FileName = folderPath,
                UseShellExecute = true
            });
            errorMessage = null;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public bool TryCreateDesktopShortcut(
        string shortcutName,
        string targetExePath,
        string description,
        out string? createdShortcutPath,
        out string? errorMessage)
    {
        createdShortcutPath = null;
        if (string.IsNullOrWhiteSpace(shortcutName) || string.IsNullOrWhiteSpace(targetExePath) || !File.Exists(targetExePath))
        {
            errorMessage = "Application executable could not be found to create a Desktop shortcut.";
            return false;
        }

        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrWhiteSpace(desktop) || !Directory.Exists(desktop))
            {
                errorMessage = "Could not locate your Windows Desktop folder.";
                return false;
            }

            var safeName = shortcutName.Trim();
            if (!safeName.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                safeName += ".lnk";
            }

            var linkPath = Path.Combine(desktop, safeName);
            var workingDir = Path.GetDirectoryName(targetExePath) ?? string.Empty;

            var shellLink = (IShellLinkW)(object)new ShellLinkCoClass();
            try
            {
                shellLink.SetPath(targetExePath);
                shellLink.SetWorkingDirectory(workingDir);
                shellLink.SetDescription(description ?? string.Empty);
                shellLink.SetIconLocation(targetExePath, 0);

                var persistFile = (IPersistFile)shellLink;
                persistFile.Save(linkPath, true);
            }
            finally
            {
                Marshal.FinalReleaseComObject(shellLink);
            }

            createdShortcutPath = linkPath;
            errorMessage = null;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private sealed class ShellLinkCoClass
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}

/// <summary>
/// No-op shell implementation for unit tests and <c>--smoke-test</c> runs.
/// </summary>
public sealed class NullShellService : IShellService
{
    public static NullShellService Instance { get; } = new();

    public bool TryOpenFolder(string folderPath, out string? errorMessage)
    {
        errorMessage = null;
        return !string.IsNullOrWhiteSpace(folderPath);
    }

    public bool TryCreateDesktopShortcut(
        string shortcutName,
        string targetExePath,
        string description,
        out string? createdShortcutPath,
        out string? errorMessage)
    {
        createdShortcutPath = string.IsNullOrWhiteSpace(shortcutName) ? null : $"{shortcutName}.lnk";
        errorMessage = null;
        return !string.IsNullOrWhiteSpace(shortcutName);
    }
}
