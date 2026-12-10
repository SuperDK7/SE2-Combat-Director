using System.ComponentModel;
using System.Diagnostics;

namespace SE2CombatDirector.Core.Launch;

/// <summary>
/// Detects whether <c>SpaceEngineers2.exe</c> is currently running on the local machine so the desktop app can warn
/// the user when SE2 was started before this plugin was registered or without <c>-plugins:</c>.
/// </summary>
public interface ISe2ProcessDetector
{
    bool IsSpaceEngineers2Running();
}

/// <summary>
/// Production <see cref="ISe2ProcessDetector"/> backed by <see cref="Process.GetProcessesByName(string)"/>.
/// Disposes all returned <see cref="Process"/> handles immediately.
/// </summary>
public sealed class SystemSe2ProcessDetector : ISe2ProcessDetector
{
    public const string Se2ProcessName = "SpaceEngineers2";

    public bool IsSpaceEngineers2Running()
    {
        Process[]? processes = null;
        try
        {
            processes = Process.GetProcessesByName(Se2ProcessName);
            return processes.Length > 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or PlatformNotSupportedException)
        {
            return false;
        }
        finally
        {
            if (processes is not null)
            {
                foreach (var proc in processes)
                {
                    try
                    {
                        proc.Dispose();
                    }
                    catch
                    {
                    }
                }
            }
        }
    }
}

/// <summary>
/// Inert <see cref="ISe2ProcessDetector"/> used in isolated smoke tests and unit tests.
/// </summary>
public sealed class NullSe2ProcessDetector : ISe2ProcessDetector
{
    public static readonly NullSe2ProcessDetector Instance = new();

    private NullSe2ProcessDetector()
    {
    }

    public bool IsSpaceEngineers2Running() => false;
}
