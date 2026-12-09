using System.IO;
using System.Text;
using SE2CombatDirector.Contracts;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// Rolling diagnostic logger for the desktop WPF application (<c>logs\app.log</c>, <c>R-02</c>).
/// </summary>
public interface IAppLogger
{
    string LogFilePath { get; }

    void Info(string category, string message);

    void Warn(string category, string message, Exception? exception = null);

    void Error(string category, string message, Exception? exception = null);
}

/// <summary>
/// Thread-safe rolling file logger bounded to 2 MB under <c>%LocalAppData%\SE2 Combat Director\logs\app.log</c>.
/// </summary>
public sealed class FileAppLogger : IAppLogger
{
    private const long MaxLogBytes = 2 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly object _gate = new();

    public FileAppLogger(string? logsDirectoryOverride = null)
    {
        var logsDir = string.IsNullOrWhiteSpace(logsDirectoryOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                BridgeProtocolConstants.AppDataFolderName,
                BridgeProtocolConstants.LogsFolderName)
            : Path.GetFullPath(logsDirectoryOverride.Trim());

        LogFilePath = Path.Combine(logsDir, BridgeProtocolConstants.DefaultAppLogFileName);
    }

    public string LogFilePath { get; }

    public void Info(string category, string message) => WriteEntry("INFO", category, message, null);

    public void Warn(string category, string message, Exception? exception = null) => WriteEntry("WARN", category, message, exception);

    public void Error(string category, string message, Exception? exception = null) => WriteEntry("ERROR", category, message, exception);

    private void WriteEntry(string level, string category, string message, Exception? exception)
    {
        lock (_gate)
        {
            try
            {
                var dir = Path.GetDirectoryName(LogFilePath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var info = new FileInfo(LogFilePath);
                if (info.Exists && info.Length >= MaxLogBytes)
                {
                    var backupPath = LogFilePath + ".old";
                    File.Move(LogFilePath, backupPath, overwrite: true);
                }

                var sb = new StringBuilder(256);
                sb.Append(DateTimeOffset.UtcNow.ToString("O"));
                sb.Append(" [").Append(level).Append("] [").Append(category).Append("] ").AppendLine(message);
                if (exception is not null)
                {
                    sb.AppendLine(exception.ToString());
                }

                File.AppendAllText(LogFilePath, sb.ToString(), Utf8NoBom);
            }
            catch
            {
                // Diagnostics logging must never throw into UI or shutdown paths.
            }
        }
    }
}

/// <summary>
/// No-op logger for unit tests and <c>--smoke-test</c> runs.
/// </summary>
public sealed class NullAppLogger : IAppLogger
{
    public static NullAppLogger Instance { get; } = new();

    public string LogFilePath => string.Empty;

    public void Info(string category, string message) { }

    public void Warn(string category, string message, Exception? exception = null) { }

    public void Error(string category, string message, Exception? exception = null) { }
}
