using SE2CombatDirector.Contracts.Campaign;

namespace SE2CombatDirector.Core.Storage;

/// <summary>
/// Atomic JSON store for <c>%LocalAppData%\SE2 Combat Director\nemesis-roster.json</c> (Decision D7-6).
/// </summary>
public interface INemesisRosterStore
{
    string RosterFilePath { get; }

    Task<NemesisRosterDocument> LoadRosterAsync(CancellationToken cancellationToken = default);

    Task<NemesisRosterDocument> SaveRosterAsync(NemesisRosterDocument roster, CancellationToken cancellationToken = default);

    Task<NemesisRosterDocument> ResetRosterAsync(CancellationToken cancellationToken = default);
}
