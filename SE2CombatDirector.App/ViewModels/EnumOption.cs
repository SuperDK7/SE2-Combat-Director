namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// Display-friendly dropdown option pairing an enum value with a human-readable label.
/// </summary>
public sealed record EnumOption<TEnum>(TEnum Value, string DisplayName, string? Description = null)
    where TEnum : struct, Enum;
