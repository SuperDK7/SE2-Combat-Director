using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// Represents a selectable built-in or user-saved preset in the header preset dropdown.
/// </summary>
public sealed record PresetItemViewModel(
    string PresetId,
    string DisplayName,
    string? Description,
    bool IsBuiltIn,
    CombatDirectorProfile Profile)
{
    public string PickerLabel => IsBuiltIn ? DisplayName : $"{DisplayName} [Custom]";
}
