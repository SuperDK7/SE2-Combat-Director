using System.Globalization;
using System.Windows.Controls;

namespace SE2CombatDirector.App.Validation;

public enum NumericValidationKind
{
    Double,
    Int32
}

/// <summary>
/// Validates floating-point or integer numeric inputs inside WPF bindings,
/// surfacing human-readable messages through <c>Validation.Errors</c>.
/// </summary>
public sealed class NumericRangeValidationRule : ValidationRule
{
    public NumericValidationKind Kind { get; set; } = NumericValidationKind.Double;

    public double MinValue { get; set; } = 0.0;

    public double MaxValue { get; set; } = double.PositiveInfinity;

    public string FieldLabel { get; set; } = "Value";

    public override ValidationResult Validate(object? value, CultureInfo cultureInfo)
    {
        var raw = value?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(raw))
        {
            return new ValidationResult(false, $"{FieldLabel} cannot be empty.");
        }

        if (Kind == NumericValidationKind.Int32)
        {
            if (!int.TryParse(raw, NumberStyles.Integer, cultureInfo, out var iVal) &&
                !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out iVal))
            {
                return new ValidationResult(false, $"{FieldLabel}: enter a whole number.");
            }

            var iMin = double.IsFinite(MinValue) ? (int)Math.Ceiling(Math.Max(int.MinValue, MinValue)) : int.MinValue;
            var iMax = double.IsFinite(MaxValue) ? (int)Math.Floor(Math.Min(int.MaxValue, Math.Max(iMin, MaxValue))) : int.MaxValue;
            return iVal >= iMin && iVal <= iMax
                ? ValidationResult.ValidResult
                : new ValidationResult(false, $"{FieldLabel} must be between {iMin} and {iMax}.");
        }

        if (!double.TryParse(raw, NumberStyles.Float | NumberStyles.AllowThousands, cultureInfo, out var dVal) &&
            !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out dVal))
        {
            return new ValidationResult(false, $"{FieldLabel}: enter a valid number.");
        }

        if (!double.IsFinite(dVal))
        {
            return new ValidationResult(false, $"{FieldLabel} must be a finite number.");
        }

        if (dVal < MinValue)
        {
            return new ValidationResult(false, $"{FieldLabel} must be at least {MinValue.ToString("0.###", cultureInfo)}.");
        }

        if (!double.IsPositiveInfinity(MaxValue) && dVal > MaxValue)
        {
            return new ValidationResult(false, $"{FieldLabel} must be at most {MaxValue.ToString("0.###", cultureInfo)}.");
        }

        return ValidationResult.ValidResult;
    }
}
