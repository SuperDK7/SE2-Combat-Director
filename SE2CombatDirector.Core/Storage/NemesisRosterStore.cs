using System.Text;
using System.Text.Json;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Campaign;
using SE2CombatDirector.Contracts.Serialization;

namespace SE2CombatDirector.Core.Storage;

/// <summary>
/// Atomic JSON file store for <c>nemesis-roster.json</c> under
/// <c>%LocalAppData%\SE2 Combat Director\</c> with corruption fallback.
/// </summary>
public sealed class NemesisRosterStore : INemesisRosterStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public NemesisRosterStore(string? baseDirectoryOverride = null)
    {
        var baseDir = string.IsNullOrWhiteSpace(baseDirectoryOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                BridgeProtocolConstants.AppDataFolderName)
            : Path.GetFullPath(baseDirectoryOverride);

        RosterFilePath = Path.Combine(baseDir, BridgeProtocolConstants.NemesisRosterFileName);
    }

    public string RosterFilePath { get; }

    public async Task<NemesisRosterDocument> LoadRosterAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(RosterFilePath))
        {
            return new NemesisRosterDocument();
        }

        try
        {
            var info = new FileInfo(RosterFilePath);
            if (!info.Exists || info.Length <= 0 || info.Length > BridgeProtocolConstants.MaxProfileFileBytes)
            {
                return new NemesisRosterDocument();
            }

            var json = await File.ReadAllTextAsync(RosterFilePath, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new NemesisRosterDocument();
            }

            var doc = CombatJsonOptions.DeserializeNemesisRoster(json);
            return doc ?? new NemesisRosterDocument();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new NemesisRosterDocument();
        }
    }

    public async Task<NemesisRosterDocument> SaveRosterAsync(
        NemesisRosterDocument roster,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roster);

        var dir = Path.GetDirectoryName(RosterFilePath)
            ?? throw new InvalidOperationException("Roster file directory could not be resolved.");
        Directory.CreateDirectory(dir);

        var tempPath = Path.Combine(dir, $"{Path.GetFileName(RosterFilePath)}.{Guid.NewGuid():N}.tmp");
        var normalized = roster with
        {
            SchemaVersion = NemesisRosterDocument.CurrentSchemaVersion,
            RequisitionPoints = Math.Max(0, roster.RequisitionPoints),
            Rivals = roster.Rivals ?? [],
            ChronicleEntries = roster.ChronicleEntries ?? []
        };

        var json = CombatJsonOptions.SerializeNemesisRoster(normalized, indented: true);
        try
        {
            await File.WriteAllTextAsync(tempPath, json, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, RosterFilePath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
            }
        }

        return normalized;
    }

    public Task<NemesisRosterDocument> ResetRosterAsync(CancellationToken cancellationToken = default) =>
        SaveRosterAsync(new NemesisRosterDocument(), cancellationToken);
}
