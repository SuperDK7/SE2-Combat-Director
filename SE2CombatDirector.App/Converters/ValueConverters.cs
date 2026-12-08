using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using SE2CombatDirector.Contracts.Protocol;

namespace SE2CombatDirector.App.Converters;

/// <summary>
/// Inverts a boolean value for bindings such as disabling buttons while busy.
/// </summary>
public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : DependencyProperty.UnsetValue;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : DependencyProperty.UnsetValue;
}

/// <summary>
/// Maps <c>false</c> to <see cref="Visibility.Visible"/> and <c>true</c> to <see cref="Visibility.Collapsed"/>.
/// </summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility vis ? vis != Visibility.Visible : DependencyProperty.UnsetValue;
}

/// <summary>
/// Maps non-empty strings to <see cref="Visibility.Visible"/> and null/whitespace strings to <see cref="Visibility.Collapsed"/>.
/// </summary>
public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string s && !string.IsNullOrWhiteSpace(s) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>
/// Resolves a resource key (such as <c>"IconCrosshair"</c>) from application resources into a <see cref="Geometry"/>.
/// </summary>
public sealed class ResourceKeyToGeometryConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string key && !string.IsNullOrWhiteSpace(key))
        {
            return Application.Current?.TryFindResource(key) as Geometry;
        }

        return null;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>
/// Formats an <see cref="ActiveNpcTelemetryDto"/> into a concise health readout preferring virtual effective HP.
/// </summary>
public sealed class ActiveNpcHealthSummaryConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not ActiveNpcTelemetryDto npc)
        {
            return "--";
        }

        var hp = npc.VirtualHealth ?? npc.Health;
        var maxHp = npc.VirtualMaxHealth ?? npc.MaxHealth;
        if (hp.HasValue && maxHp.HasValue)
        {
            return $"{Math.Round(hp.Value):0} / {Math.Round(maxHp.Value):0} HP";
        }

        if (hp.HasValue)
        {
            return $"{Math.Round(hp.Value):0} HP";
        }

        return "--";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
