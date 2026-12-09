using System.Text;
using System.Text.Json;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Serialization;
using SE2CombatDirector.Contracts.Validation;

namespace SE2CombatDirector.Core.Storage;

/// <summary>
/// Atomic JSON file store for <c>active-profile.json</c> and custom user presets under
/// <c>%LocalAppData%\SE2 Combat Director\</c> (Decision D8). Never touches SE2's AppData or GameData.
/// </summary>
public sealed class ProfileStore : IProfileStore
{
    private const int MaxSlugLength = 64;
    private static readonly HashSet<string> WindowsReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly TimeProvider _timeProvider;

    public ProfileStore(TimeProvider? timeProvider = null, string? baseDirectoryOverride = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        BaseDirectoryPath = ResolveBaseDirectory(baseDirectoryOverride);
        ActiveProfilePath = Path.Combine(BaseDirectoryPath, BridgeProtocolConstants.ActiveProfileFileName);
        PresetsDirectoryPath = Path.Combine(BaseDirectoryPath, BridgeProtocolConstants.PresetsFolderName);
        LogsDirectoryPath = Path.Combine(BaseDirectoryPath, BridgeProtocolConstants.LogsFolderName);
    }

    public string BaseDirectoryPath { get; }

    public string ActiveProfilePath { get; }

    public string PresetsDirectoryPath { get; }

    public string LogsDirectoryPath { get; }

    public async Task<CombatDirectorProfile> LoadActiveProfileAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ActiveProfilePath))
        {
            return BuiltInCombatPresets.VanillaStandard;
        }

        var json = await ReadBoundedJsonFileAsync(ActiveProfilePath, cancellationToken).ConfigureAwait(false);
        return ParseAndSanitizeProfile(json, ActiveProfilePath);
    }

    public async Task<ProfileLoadOutcome> TryLoadActiveProfileAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ActiveProfilePath))
        {
            return new ProfileLoadOutcome(
                Profile: BuiltInCombatPresets.VanillaStandard,
                FileExisted: false,
                UsedFallback: false);
        }

        try
        {
            var profile = await LoadActiveProfileAsync(cancellationToken).ConfigureAwait(false);
            return new ProfileLoadOutcome(
                Profile: profile,
                FileExisted: true,
                UsedFallback: false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        {
            return new ProfileLoadOutcome(
                Profile: BuiltInCombatPresets.VanillaStandard,
                FileExisted: true,
                UsedFallback: true,
                WarningMessage: $"Failed to read '{ActiveProfilePath}' ({ex.Message}); falling back to Vanilla Standard.");
        }
    }

    public async Task<CombatDirectorProfile> SaveActiveProfileAsync(
        CombatDirectorProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var stamped = CombatProfileSanitizer.Sanitize(profile) with
        {
            LastModifiedUtc = _timeProvider.GetUtcNow()
        };

        await WriteProfileAtomicallyAsync(ActiveProfilePath, stamped, cancellationToken).ConfigureAwait(false);
        return stamped;
    }

    public async Task<IReadOnlyList<CombatDirectorProfile>> ListCustomPresetsAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(PresetsDirectoryPath))
        {
            return [];
        }

        var files = Directory.GetFiles(PresetsDirectoryPath, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase);

        var presets = new List<CombatDirectorProfile>();
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var json = await ReadBoundedJsonFileAsync(file, cancellationToken).ConfigureAwait(false);
                presets.Add(ParseAndSanitizeProfile(json, file));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
            {
                // Skip unreadable user preset files instead of breaking preset listing.
            }
        }

        return presets;
    }

    public async Task<CombatDirectorProfile> SaveCustomPresetAsync(
        CombatDirectorProfile profile,
        string? presetSlug = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var slug = SanitizeSlug(string.IsNullOrWhiteSpace(presetSlug) ? profile.PresetId : presetSlug);
        var path = ResolveSafePresetPath(slug);

        var prepared = CombatProfileSanitizer.Sanitize(profile) with
        {
            PresetId = slug,
            LastModifiedUtc = _timeProvider.GetUtcNow()
        };

        await WriteProfileAtomicallyAsync(path, prepared, cancellationToken).ConfigureAwait(false);
        return prepared;
    }

    public async Task<CombatDirectorProfile?> LoadCustomPresetAsync(
        string presetIdOrSlug,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(presetIdOrSlug);

        var slug = SanitizeSlug(presetIdOrSlug);
        var path = ResolveSafePresetPath(slug);
        if (!File.Exists(path))
        {
            return null;
        }

        var json = await ReadBoundedJsonFileAsync(path, cancellationToken).ConfigureAwait(false);
        return ParseAndSanitizeProfile(json, path);
    }

    public Task<bool> DeleteCustomPresetAsync(string presetIdOrSlug, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(presetIdOrSlug);
        cancellationToken.ThrowIfCancellationRequested();

        var slug = SanitizeSlug(presetIdOrSlug);
        var path = ResolveSafePresetPath(slug);
        if (!File.Exists(path))
        {
            return Task.FromResult(false);
        }

        File.Delete(path);
        return Task.FromResult(true);
    }

    public static string SanitizeSlug(string rawSlug)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawSlug);

        var trimmed = rawSlug.Trim();
        if (trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\'))
        {
            throw new ArgumentException("Preset identifier must not contain path traversal or directory separator characters.", nameof(rawSlug));
        }

        var sb = new StringBuilder(trimmed.Length);
        var previousHyphen = false;
        foreach (var ch in trimmed.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch == '_')
            {
                sb.Append(ch);
                previousHyphen = false;
            }
            else if ((ch == '-' || char.IsWhiteSpace(ch)) && !previousHyphen && sb.Length > 0)
            {
                sb.Append('-');
                previousHyphen = true;
            }
        }

        var result = sb.ToString().Trim('-');
        if (result.Length > MaxSlugLength)
        {
            result = result[..MaxSlugLength].TrimEnd('-');
        }

        if (string.IsNullOrWhiteSpace(result))
        {
            throw new ArgumentException("Preset identifier produced an empty filename slug.", nameof(rawSlug));
        }

        if (WindowsReservedDeviceNames.Contains(result))
        {
            throw new ArgumentException($"Preset identifier '{result}' is a reserved Windows device name.", nameof(rawSlug));
        }

        return result;
    }

    private static async Task<string> ReadBoundedJsonFileAsync(string path, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException($"Profile file not found at '{path}'.", path);
        }

        if (info.Length <= 0)
        {
            throw new InvalidDataException($"Profile JSON file at '{path}' is empty.");
        }

        if (info.Length > BridgeProtocolConstants.MaxProfileFileBytes)
        {
            throw new InvalidDataException(
                $"Profile JSON file at '{path}' exceeds maximum allowed size ({BridgeProtocolConstants.MaxProfileFileBytes} bytes).");
        }

        var json = await File.ReadAllTextAsync(path, Utf8NoBom, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException($"Profile JSON file at '{path}' contains only whitespace.");
        }

        return json;
    }

    private string ResolveSafePresetPath(string sanitizedSlug)
    {
        var fullPresetsDir = Path.GetFullPath(PresetsDirectoryPath);
        if (!fullPresetsDir.EndsWith(Path.DirectorySeparatorChar))
        {
            fullPresetsDir += Path.DirectorySeparatorChar;
        }

        var candidatePath = Path.GetFullPath(Path.Combine(fullPresetsDir, sanitizedSlug + ".json"));
        if (!candidatePath.StartsWith(fullPresetsDir, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Resolved preset path escaped presets directory.", nameof(sanitizedSlug));
        }

        return candidatePath;
    }

    private static CombatDirectorProfile ParseAndSanitizeProfile(string json, string sourcePath)
    {
        try
        {
            var parsed = CombatJsonOptions.DeserializeProfile(json)
                ?? throw new InvalidDataException($"Profile JSON at '{sourcePath}' deserialized to null.");
            return CombatProfileSanitizer.Sanitize(parsed);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid Combat Director profile JSON in '{sourcePath}': {ex.Message}", ex);
        }
    }

    private static async Task WriteProfileAtomicallyAsync(
        string destinationPath,
        CombatDirectorProfile profile,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = CombatJsonOptions.SerializeProfile(profile, indented: true);
        var tempPath = destinationPath + $".{Guid.NewGuid():N}.tmp";

        try
        {
            await File.WriteAllTextAsync(tempPath, json, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    private static string ResolveBaseDirectory(string? baseDirectoryOverride)
    {
        if (!string.IsNullOrWhiteSpace(baseDirectoryOverride))
        {
            return Path.GetFullPath(baseDirectoryOverride.Trim());
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Path.GetTempPath();
        }

        return Path.Combine(localAppData, BridgeProtocolConstants.AppDataFolderName);
    }
}
