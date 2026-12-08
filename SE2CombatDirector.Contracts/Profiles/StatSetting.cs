using System.Text.Json.Serialization;

namespace SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Represents an adjustable numeric gameplay setting that can either stay <see cref="StatSettingMode.Fixed"/>
/// or roll between <see cref="Min"/> and <see cref="Max"/> per NPC or per spawn (D7).
/// </summary>
public sealed record StatSetting
{
    public StatSettingMode Mode { get; init; } = StatSettingMode.Fixed;

    public double Value { get; init; }

    public double Min { get; init; }

    public double Max { get; init; }

    /// <summary>
    /// Representative single value used for deterministic UI summaries and threat rating evaluation.
    /// </summary>
    [JsonIgnore]
    public double RepresentativeValue => Mode == StatSettingMode.Random
        ? (Min + Max) * 0.5
        : Value;

    /// <summary>
    /// Creates a fixed-value <see cref="StatSetting"/> with matching min/max bounds.
    /// </summary>
    public static StatSetting Fixed(double value) => new()
    {
        Mode = StatSettingMode.Fixed,
        Value = value,
        Min = value,
        Max = value
    };

    /// <summary>
    /// Creates a randomized <see cref="StatSetting"/> spanning [<paramref name="min"/>, <paramref name="max"/>].
    /// </summary>
    public static StatSetting Random(double min, double max, double? value = null)
    {
        var low = Math.Min(min, max);
        var high = Math.Max(min, max);
        var center = value.HasValue
            ? Math.Clamp(value.Value, low, high)
            : (low + high) * 0.5;

        return new()
        {
            Mode = StatSettingMode.Random,
            Value = center,
            Min = low,
            Max = high
        };
    }

    /// <summary>
    /// Resolves a concrete value using <see cref="Value"/> when fixed, or a uniform roll within [<see cref="Min"/>, <see cref="Max"/>] when random.
    /// </summary>
    public double Resolve(Random? random = null)
    {
        if (Mode != StatSettingMode.Random)
        {
            return Value;
        }

        var low = Math.Min(Min, Max);
        var high = Math.Max(Min, Max);
        if (high - low <= 1e-9)
        {
            return low;
        }

        var rng = random ?? System.Random.Shared;
        return low + (rng.NextDouble() * (high - low));
    }
}
