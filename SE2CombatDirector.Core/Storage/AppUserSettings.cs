using System.Text;
using System.Text.Json;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Serialization;

namespace SE2CombatDirector.Core.Storage;

/// <summary>
/// Persisted non-secret desktop UI preferences stored in <c>%LocalAppData%\SE2 Combat Director\ui-settings.json</c> (<c>A-05</c>).
/// Intentionally excludes <c>BearerToken</c> so manual override tokens are never written to disk.
/// </summary>
public sealed record AppUserSettings
{
    public int Port { get; init; } = BridgeProtocolConstants.DefaultPort;

    public string? Se2InstallDirOverride { get; init; }

    public string? PluginDllPathOverride { get; init; }

    public bool AutoPollTelemetry { get; init; } = true;

    public bool IsLiveDrawerOpen { get; init; }

    public bool ApplyCountdownEnabled { get; init; }

    public int ApplyCountdownSeconds { get; init; } = 30;

    public double? Left { get; init; }

    public double? Top { get; init; }

    public double? Width { get; init; }

    public double? Height { get; init; }

    public bool IsMaximized { get; init; }
}

/// <summary>
/// Persistence abstraction for <see cref="AppUserSettings"/>.
/// </summary>
public interface IAppUserSettingsStore
{
    string SettingsFilePath { get; }

    AppUserSettings Load();

    void Save(AppUserSettings settings);
}

/// <summary>
/// Atomic JSON file store for <c>ui-settings.json</c> under <c>%LocalAppData%\SE2 Combat Director\</c>.
/// </summary>
public sealed class FileAppUserSettingsStore : IAppUserSettingsStore
{
    private const int MaxSettingsFileBytes = 64 * 1024;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public FileAppUserSettingsStore(string? baseDirectoryOverride = null)
    {
        var baseDir = string.IsNullOrWhiteSpace(baseDirectoryOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                BridgeProtocolConstants.AppDataFolderName)
            : Path.GetFullPath(baseDirectoryOverride.Trim());

        SettingsFilePath = Path.Combine(baseDir, BridgeProtocolConstants.UiSettingsFileName);
    }

    public string SettingsFilePath { get; }

    public AppUserSettings Load()
    {
        try
        {
            var info = new FileInfo(SettingsFilePath);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxSettingsFileBytes)
            {
                return new AppUserSettings();
            }

            var json = File.ReadAllText(SettingsFilePath, Utf8NoBom);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new AppUserSettings();
            }

            var parsed = JsonSerializer.Deserialize<AppUserSettings>(json, CombatJsonOptions.Default);
            return Normalize(parsed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return new AppUserSettings();
        }
    }

    public void Save(AppUserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = Normalize(settings);

        var dir = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(normalized, CombatJsonOptions.Default);
        var tempPath = $"{SettingsFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, SettingsFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Non-fatal: UI preferences must never block app execution.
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

    private static AppUserSettings Normalize(AppUserSettings? raw)
    {
        var src = raw ?? new AppUserSettings();
        return src with
        {
            Port = src.Port is > 0 and <= 65535 ? src.Port : BridgeProtocolConstants.DefaultPort,
            Se2InstallDirOverride = string.IsNullOrWhiteSpace(src.Se2InstallDirOverride) ? null : src.Se2InstallDirOverride.Trim(),
            PluginDllPathOverride = string.IsNullOrWhiteSpace(src.PluginDllPathOverride) ? null : src.PluginDllPathOverride.Trim(),
            ApplyCountdownSeconds = Math.Clamp(src.ApplyCountdownSeconds, 0, 120),
            Left = src.Left is { } l && double.IsFinite(l) ? l : null,
            Top = src.Top is { } t && double.IsFinite(t) ? t : null,
            Width = src.Width is { } w && double.IsFinite(w) && w > 0 ? w : null,
            Height = src.Height is { } h && double.IsFinite(h) && h > 0 ? h : null
        };
    }
}
