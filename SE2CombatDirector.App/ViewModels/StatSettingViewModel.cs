using System.Collections;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Validation;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// ViewModel backing <c>StatRowControl</c> for a single <see cref="StatSetting"/>:
/// supports Fixed slider+text mode, a <c>Randomize</c> toggle revealing Min/Max sliders+textboxes,
/// technical safety validation via <see cref="INotifyDataErrorInfo"/>, and dynamic visual slider
/// bound expansion so Decision D7 uncapped user entries are never coerced down by WPF <c>Slider</c>.
/// </summary>
public sealed class StatSettingViewModel : ObservableObject, INotifyDataErrorInfo
{
    private readonly double _defaultSliderMin;
    private readonly double _defaultSliderMax;
    private readonly double _defaultValue;
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);

    private StatSettingMode _mode;
    private double _value;
    private double _min;
    private double _max;
    private double _effectiveSliderMin;
    private double _effectiveSliderMax;
    private string _valueText = string.Empty;
    private string _minText = string.Empty;
    private string _maxText = string.Empty;
    private bool _suppressNotify;

    public StatSettingViewModel(
        string label,
        string unit,
        string description,
        StatSetting initialSetting,
        double sliderMin,
        double sliderMax,
        double tickStep = 1.0,
        double hardMin = 0.0,
        double? hardMax = null,
        bool isInteger = false,
        int decimalPlaces = 2,
        bool allowRandomize = true)
    {
        Label = label;
        Unit = unit;
        Description = description;
        _defaultSliderMin = sliderMin;
        _defaultSliderMax = Math.Max(sliderMin, sliderMax);
        TickStep = tickStep > 0 ? tickStep : 1.0;
        HardMin = hardMin;
        HardMax = hardMax;
        IsInteger = isInteger;
        DecimalPlaces = isInteger ? 0 : Math.Clamp(decimalPlaces, 0, 4);
        AllowRandomize = allowRandomize;
        _defaultValue = initialSetting.Value;

        _effectiveSliderMin = _defaultSliderMin;
        _effectiveSliderMax = _defaultSliderMax;
        Load(initialSetting);
    }

    public event Action? Changed;

    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;

    public string Label { get; }

    public string Unit { get; }

    public string Description { get; }

    public double TickStep { get; }

    public double HardMin { get; }

    public double? HardMax { get; }

    public bool IsInteger { get; }

    public int DecimalPlaces { get; }

    public bool AllowRandomize { get; }

    public double EffectiveSliderMin => _effectiveSliderMin;

    public double EffectiveSliderMax => _effectiveSliderMax;

    public string BoundsHintText => HardMax.HasValue
        ? $"Technical range: {FormatNumber(HardMin)} – {FormatNumber(HardMax.Value)} {Unit}".Trim()
        : $"Technical min: {FormatNumber(HardMin)} {Unit} (no hard cap — type any higher value)".Trim();

    public string ToolTipText => string.IsNullOrWhiteSpace(Description)
        ? BoundsHintText
        : $"{Description}\n{BoundsHintText}";

    public bool IsRandomized
    {
        get => AllowRandomize && _mode == StatSettingMode.Random;
        set
        {
            var nextMode = AllowRandomize && value ? StatSettingMode.Random : StatSettingMode.Fixed;
            if (_mode == nextMode)
            {
                return;
            }

            _mode = nextMode;
            if (_mode == StatSettingMode.Random)
            {
                _min = Math.Min(_min, _value);
                _max = Math.Max(_max, _value);
                _value = Math.Clamp(_value, _min, _max);
            }

            RefreshBoundsAndTextProperties();
            OnPropertyChanged(nameof(IsRandomized));
            OnPropertyChanged(nameof(RangeSummaryText));
            RaiseChanged();
        }
    }

    public double Value
    {
        get => _value;
        set => ApplyNumericEdit(value, EditTarget.Value);
    }

    public double Min
    {
        get => _min;
        set => ApplyNumericEdit(value, EditTarget.Min);
    }

    public double Max
    {
        get => _max;
        set => ApplyNumericEdit(value, EditTarget.Max);
    }

    public string ValueText
    {
        get => _valueText;
        set => ApplyTextEdit(value, nameof(ValueText), EditTarget.Value);
    }

    public string MinText
    {
        get => _minText;
        set => ApplyTextEdit(value, nameof(MinText), EditTarget.Min);
    }

    public string MaxText
    {
        get => _maxText;
        set => ApplyTextEdit(value, nameof(MaxText), EditTarget.Max);
    }

    public string RangeSummaryText
    {
        get
        {
            var suffix = string.IsNullOrWhiteSpace(Unit) ? string.Empty : $" {Unit}";
            return IsRandomized
                ? $"{FormatNumber(_min)} – {FormatNumber(_max)}{suffix}"
                : $"{FormatNumber(_value)}{suffix}";
        }
    }

    public bool HasErrors => _errors.Count > 0;

    public IEnumerable GetErrors(string? propertyName)
    {
        if (string.IsNullOrEmpty(propertyName))
        {
            return _errors.Values.SelectMany(static list => list).ToArray();
        }

        return _errors.TryGetValue(propertyName, out var list)
            ? list
            : Array.Empty<string>();
    }

    public void Load(StatSetting? setting)
    {
        var sanitized = CombatProfileSanitizer.SanitizeStat(setting, _defaultValue, HardMin, HardMax);
        var prevSuppress = _suppressNotify;
        _suppressNotify = true;
        try
        {
            ClearAllTextErrors();
            _mode = AllowRandomize ? sanitized.Mode : StatSettingMode.Fixed;
            _value = NormalizePrecision(sanitized.Value);
            _min = NormalizePrecision(sanitized.Min);
            _max = NormalizePrecision(sanitized.Max);

            // Expand visual slider bounds BEFORE notifying Value/Min/Max so WPF RangeBase never coerces.
            UpdateEffectiveSliderBounds(notify: true);

            _valueText = FormatNumber(_value);
            _minText = FormatNumber(_min);
            _maxText = FormatNumber(_max);

            OnPropertyChanged(nameof(IsRandomized));
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(Min));
            OnPropertyChanged(nameof(Max));
            OnPropertyChanged(nameof(ValueText));
            OnPropertyChanged(nameof(MinText));
            OnPropertyChanged(nameof(MaxText));
            OnPropertyChanged(nameof(RangeSummaryText));
        }
        finally
        {
            _suppressNotify = prevSuppress;
        }
    }

    public StatSetting ToStatSetting() =>
        CombatProfileSanitizer.SanitizeStat(
            new StatSetting
            {
                Mode = _mode,
                Value = _value,
                Min = _min,
                Max = _max
            },
            _defaultValue,
            HardMin,
            HardMax);

    private void ApplyNumericEdit(double rawValue, EditTarget target)
    {
        if (!double.IsFinite(rawValue))
        {
            return;
        }

        var clamped = ClampToTechnicalDomain(NormalizePrecision(rawValue));
        switch (target)
        {
            case EditTarget.Value:
                if (Math.Abs(_value - clamped) <= 1e-9)
                {
                    SyncTextFromCurrentNumbers();
                    return;
                }

                _value = clamped;
                if (_mode == StatSettingMode.Fixed)
                {
                    _min = Math.Min(_min, _value);
                    _max = Math.Max(_max, _value);
                }
                else
                {
                    if (_value < _min) _min = _value;
                    if (_value > _max) _max = _value;
                }

                ClearError(nameof(ValueText));
                break;

            case EditTarget.Min:
                if (Math.Abs(_min - clamped) <= 1e-9)
                {
                    SyncTextFromCurrentNumbers();
                    return;
                }

                _min = clamped;
                if (_min > _max)
                {
                    _max = _min;
                }

                _value = Math.Clamp(_value, _min, _max);
                ClearError(nameof(MinText));
                break;

            case EditTarget.Max:
                if (Math.Abs(_max - clamped) <= 1e-9)
                {
                    SyncTextFromCurrentNumbers();
                    return;
                }

                _max = clamped;
                if (_max < _min)
                {
                    _min = _max;
                }

                _value = Math.Clamp(_value, _min, _max);
                ClearError(nameof(MaxText));
                break;
        }

        RefreshBoundsAndTextProperties();
        OnPropertyChanged(nameof(RangeSummaryText));
        RaiseChanged();
    }

    private void ApplyTextEdit(string? text, string propertyName, EditTarget target)
    {
        var raw = text ?? string.Empty;
        if (string.Equals(GetCurrentTextField(target), raw, StringComparison.Ordinal))
        {
            return;
        }

        SetCurrentTextField(target, raw);
        OnPropertyChanged(propertyName);

        var trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            SetError(propertyName, $"{Label} cannot be empty.");
            return;
        }

        if (!double.TryParse(trimmed, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out var parsed) &&
            !double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
        {
            SetError(propertyName, $"{Label}: enter a valid number.");
            return;
        }

        if (!double.IsFinite(parsed))
        {
            SetError(propertyName, $"{Label} must be finite.");
            return;
        }

        if (parsed < HardMin)
        {
            SetError(propertyName, $"{Label} must be at least {FormatNumber(HardMin)}.");
            return;
        }

        if (HardMax.HasValue && parsed > HardMax.Value)
        {
            SetError(propertyName, $"{Label} must be at most {FormatNumber(HardMax.Value)}.");
            return;
        }

        ClearError(propertyName);
        ApplyNumericEdit(parsed, target);
    }

    private void RefreshBoundsAndTextProperties()
    {
        UpdateEffectiveSliderBounds(notify: true);
        SyncTextFromCurrentNumbers();
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(Min));
        OnPropertyChanged(nameof(Max));
    }

    private void UpdateEffectiveSliderBounds(bool notify)
    {
        var neededMin = Math.Min(_defaultSliderMin, Math.Min(_value, _min));
        neededMin = Math.Max(HardMin, neededMin);

        var neededMax = Math.Max(_defaultSliderMax, Math.Max(_value, _max));
        if (HardMax.HasValue)
        {
            neededMax = Math.Min(HardMax.Value, neededMax);
        }

        if (neededMax <= neededMin)
        {
            neededMax = neededMin + TickStep;
        }

        if (Math.Abs(_effectiveSliderMin - neededMin) > 1e-9)
        {
            _effectiveSliderMin = neededMin;
            if (notify)
            {
                OnPropertyChanged(nameof(EffectiveSliderMin));
            }
        }

        if (Math.Abs(_effectiveSliderMax - neededMax) > 1e-9)
        {
            _effectiveSliderMax = neededMax;
            if (notify)
            {
                OnPropertyChanged(nameof(EffectiveSliderMax));
            }
        }
    }

    private void SyncTextFromCurrentNumbers()
    {
        SetTextPropertyIfChanged(ref _valueText, FormatNumber(_value), nameof(ValueText));
        SetTextPropertyIfChanged(ref _minText, FormatNumber(_min), nameof(MinText));
        SetTextPropertyIfChanged(ref _maxText, FormatNumber(_max), nameof(MaxText));
    }

    private void SetTextPropertyIfChanged(ref string field, string formatted, string propertyName)
    {
        if (string.Equals(field, formatted, StringComparison.Ordinal))
        {
            return;
        }

        field = formatted;
        OnPropertyChanged(propertyName);
    }

    private string GetCurrentTextField(EditTarget target) => target switch
    {
        EditTarget.Value => _valueText,
        EditTarget.Min => _minText,
        _ => _maxText
    };

    private void SetCurrentTextField(EditTarget target, string value)
    {
        switch (target)
        {
            case EditTarget.Value:
                _valueText = value;
                break;
            case EditTarget.Min:
                _minText = value;
                break;
            default:
                _maxText = value;
                break;
        }
    }

    private double ClampToTechnicalDomain(double value)
    {
        var result = Math.Max(HardMin, value);
        return HardMax.HasValue ? Math.Min(HardMax.Value, result) : result;
    }

    private double NormalizePrecision(double value) => IsInteger
        ? Math.Round(value, MidpointRounding.AwayFromZero)
        : Math.Round(value, DecimalPlaces, MidpointRounding.AwayFromZero);

    private string FormatNumber(double value)
    {
        if (IsInteger)
        {
            return Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.CurrentCulture);
        }

        var pattern = DecimalPlaces switch
        {
            0 => "0",
            1 => "0.#",
            2 => "0.##",
            3 => "0.###",
            _ => "0.####"
        };
        return value.ToString(pattern, CultureInfo.CurrentCulture);
    }

    private void SetError(string propertyName, string message)
    {
        _errors[propertyName] = [message];
        ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(propertyName));
    }

    private void ClearError(string propertyName)
    {
        if (_errors.Remove(propertyName))
        {
            ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(propertyName));
        }
    }

    private void ClearAllTextErrors()
    {
        if (_errors.Count == 0)
        {
            return;
        }

        var keys = _errors.Keys.ToArray();
        _errors.Clear();
        foreach (var key in keys)
        {
            ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(key));
        }
    }

    private void RaiseChanged()
    {
        if (!_suppressNotify)
        {
            Changed?.Invoke();
        }
    }

    private enum EditTarget
    {
        Value,
        Min,
        Max
    }
}
