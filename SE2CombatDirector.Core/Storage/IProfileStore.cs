using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.Core.Storage;

/// <summary>
/// Result returned by <see cref="IProfileStore.TryLoadActiveProfileAsync"/> indicating whether a fallback preset was used.
/// </summary>
public sealed record ProfileLoadOutcome(
    CombatDirectorProfile Profile,
    bool FileExisted,
    bool UsedFallback,
    string? WarningMessage = null);

/// <summary>
/// Persists the active Combat Director profile and custom user presets under <c>%LocalAppData%\SE2 Combat Director\</c> (D8).
/// </summary>
public interface IProfileStore
{
    string BaseDirectoryPath { get; }

    string ActiveProfilePath { get; }

    string PresetsDirectoryPath { get; }

    string LogsDirectoryPath { get; }

    Task<CombatDirectorProfile> LoadActiveProfileAsync(CancellationToken cancellationToken = default);

    Task<ProfileLoadOutcome> TryLoadActiveProfileAsync(CancellationToken cancellationToken = default);

    Task<CombatDirectorProfile> SaveActiveProfileAsync(
        CombatDirectorProfile profile,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CombatDirectorProfile>> ListCustomPresetsAsync(CancellationToken cancellationToken = default);

    Task<CombatDirectorProfile> SaveCustomPresetAsync(
        CombatDirectorProfile profile,
        string? presetSlug = null,
        CancellationToken cancellationToken = default);

    Task<CombatDirectorProfile?> LoadCustomPresetAsync(
        string presetIdOrSlug,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteCustomPresetAsync(
        string presetIdOrSlug,
        CancellationToken cancellationToken = default);
}
