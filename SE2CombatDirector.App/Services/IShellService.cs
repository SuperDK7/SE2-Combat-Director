using System.Diagnostics;
using System.IO;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// Encapsulates OS shell actions (such as opening folders in File Explorer) so ViewModels stay
/// decoupled from <see cref="Process"/> and filesystem APIs.
/// </summary>
public interface IShellService
{
    bool TryOpenFolder(string folderPath, out string? errorMessage);
}

/// <summary>
/// Windows File Explorer implementation of <see cref="IShellService"/>.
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
}
