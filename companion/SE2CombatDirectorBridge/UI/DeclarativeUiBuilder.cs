namespace SE2CombatDirectorBridge.UI;

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

/// <summary>
/// Data-driven pure-C# Avalonia <c>10.1.11</c> widget builder for the in-game tactical menu.
/// Calibrated to Space Engineers 2's <c>1920x1080</c> UI design canvas and native <c>NotoSans</c> GPU vector font.
/// </summary>
internal static class DeclarativeUiBuilder
{
    public sealed record SliderHandle(
        Grid Row,
        Slider Slider,
        TextBlock ValueText,
        Func<double, string> Formatter)
    {
        public void SetValueSilently(double value)
        {
            var clamped = Math.Clamp(value, Slider.Minimum, Slider.Maximum);
            Slider.Value = clamped;
            var formatted = Formatter(clamped);
            if (!string.Equals(ValueText.Text, formatted, StringComparison.Ordinal))
            {
                ValueText.Text = formatted;
            }
        }
    }

    public sealed record ActionButtonSpec(
        string Label,
        Action OnClick,
        TacticalButtonTone Tone = TacticalButtonTone.Neutral,
        string? Tooltip = null);

    public static Border CreateCard(string title, string? subtitle, Control body, IBrush? titleAccent = null)
    {
        var stack = new StackPanel
        {
            Spacing = 12
        };

        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = InGameTheme.UiFontFamily,
            FontSize = InGameTheme.FontCardTitle,
            FontWeight = FontWeight.Bold,
            Foreground = titleAccent ?? InGameTheme.AccentCyan,
            TextWrapping = TextWrapping.Wrap
        });

        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            header.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontFamily = InGameTheme.UiFontFamily,
                FontSize = InGameTheme.FontSubtitle,
                FontWeight = FontWeight.Normal,
                Foreground = InGameTheme.TextSecondary,
                TextWrapping = TextWrapping.Wrap
            });
        }

        stack.Children.Add(header);
        stack.Children.Add(new Border
        {
            Height = 1,
            Background = InGameTheme.BorderSubtle,
            Margin = new Thickness(0, 2, 0, 4)
        });
        stack.Children.Add(body);

        return new Border
        {
            Background = InGameTheme.CardBackground,
            BorderBrush = InGameTheme.BorderSubtle,
            BorderThickness = InGameTheme.OnePx,
            CornerRadius = InGameTheme.CardCorner,
            Padding = InGameTheme.CardPadding,
            Child = stack
        };
    }

    public static Button CreateButton(
        string label,
        Action onClick,
        TacticalButtonTone tone = TacticalButtonTone.Neutral,
        bool compact = false,
        double? minWidth = null)
    {
        var isTab = tone is TacticalButtonTone.ActiveTab or TacticalButtonTone.InactiveTab;
        var btn = new Button
        {
            // Keep Content as a plain string so SE2's native Button template (PART_ContentPresenter)
            // cleanly swaps Foreground on :pointerover / :pressed without contrast clashes.
            Content = label,
            FontFamily = InGameTheme.UiFontFamily,
            FontSize = isTab
                ? InGameTheme.FontTab
                : compact
                    ? InGameTheme.FontButtonCompact
                    : InGameTheme.FontButton,
            FontWeight = FontWeight.Bold,
            Foreground = InGameTheme.TextPrimary,
            MinHeight = isTab
                ? InGameTheme.TabButtonMinHeight
                : compact
                    ? InGameTheme.CompactButtonMinHeight
                    : InGameTheme.ButtonMinHeight,
            Padding = isTab
                ? InGameTheme.TabButtonPadding
                : compact
                    ? InGameTheme.CompactButtonPadding
                    : InGameTheme.ButtonPadding,
            CornerRadius = InGameTheme.ButtonCorner,
            BorderThickness = isTab ? InGameTheme.TwoPx : InGameTheme.OnePx,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        if (minWidth.HasValue)
        {
            btn.MinWidth = minWidth.Value;
        }

        ApplyButtonTone(btn, tone);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    public static void SetButtonText(Button button, string text)
    {
        if (button.Content is TextBlock tb)
        {
            if (!string.Equals(tb.Text, text, StringComparison.Ordinal))
            {
                tb.Text = text;
            }
        }
        else if (!string.Equals(button.Content as string, text, StringComparison.Ordinal))
        {
            button.Content = text;
        }
    }

    public static void ApplyButtonTone(Button button, TacticalButtonTone tone)
    {
        switch (tone)
        {
            case TacticalButtonTone.Primary:
                button.Background = InGameTheme.BtnPrimaryBg;
                button.BorderBrush = InGameTheme.BtnPrimaryBorder;
                break;
            case TacticalButtonTone.Success:
                button.Background = InGameTheme.BtnSuccessBg;
                button.BorderBrush = InGameTheme.BtnSuccessBorder;
                break;
            case TacticalButtonTone.Warning:
                button.Background = InGameTheme.BtnWarningBg;
                button.BorderBrush = InGameTheme.BtnWarningBorder;
                break;
            case TacticalButtonTone.Danger:
                button.Background = InGameTheme.BtnDangerBg;
                button.BorderBrush = InGameTheme.BtnDangerBorder;
                break;
            case TacticalButtonTone.ActiveTab:
                button.Background = InGameTheme.TabActiveBg;
                button.BorderBrush = InGameTheme.AccentCyan;
                break;
            case TacticalButtonTone.InactiveTab:
                button.Background = InGameTheme.TabInactiveBg;
                button.BorderBrush = InGameTheme.BorderSubtle;
                break;
            default:
                button.Background = InGameTheme.BtnNeutralBg;
                button.BorderBrush = InGameTheme.BtnNeutralBorder;
                break;
        }
    }

    public static Border CreateBadge(string initialText, IBrush background, IBrush foreground, out TextBlock textBlock)
    {
        textBlock = new TextBlock
        {
            Text = initialText,
            FontFamily = InGameTheme.UiFontFamily,
            FontSize = InGameTheme.FontBadge,
            FontWeight = FontWeight.Bold,
            Foreground = foreground,
            VerticalAlignment = VerticalAlignment.Center
        };

        return new Border
        {
            Background = background,
            BorderBrush = InGameTheme.BorderSubtle,
            BorderThickness = InGameTheme.OnePx,
            CornerRadius = InGameTheme.BadgeCorner,
            Padding = new Thickness(14, 6),
            VerticalAlignment = VerticalAlignment.Center,
            Child = textBlock
        };
    }

    public static CheckBox CreateCheckBox(
        string label,
        bool initialValue,
        Action<bool> onChanged,
        Func<bool> isSyncing)
    {
        var cb = new CheckBox
        {
            Content = new TextBlock
            {
                Text = label,
                FontFamily = InGameTheme.UiFontFamily,
                FontSize = InGameTheme.FontBody,
                FontWeight = FontWeight.Normal,
                Foreground = InGameTheme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            },
            FontFamily = InGameTheme.UiFontFamily,
            FontSize = InGameTheme.FontBody,
            IsChecked = initialValue,
            Foreground = InGameTheme.TextPrimary,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 5)
        };

        cb.IsCheckedChanged += (_, _) =>
        {
            if (isSyncing())
            {
                return;
            }

            onChanged(cb.IsChecked == true);
        };

        return cb;
    }

    public static SliderHandle CreateSliderRow(
        string label,
        double min,
        double max,
        double step,
        double initialValue,
        Func<double, string> formatter,
        Action<double> onChanged,
        Func<bool> isSyncing)
    {
        var clamped = Math.Clamp(initialValue, min, max);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            Margin = new Thickness(0, 4)
        };

        var labelText = new TextBlock
        {
            Text = label,
            FontFamily = InGameTheme.UiFontFamily,
            FontSize = InGameTheme.FontBody,
            FontWeight = FontWeight.Normal,
            Foreground = InGameTheme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetRow(labelText, 0);
        Grid.SetColumn(labelText, 0);

        var valueText = new TextBlock
        {
            Text = formatter(clamped),
            FontFamily = InGameTheme.UiFontFamily,
            FontSize = InGameTheme.FontValue,
            FontWeight = FontWeight.Bold,
            Foreground = InGameTheme.AccentCyan,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        Grid.SetRow(valueText, 0);
        Grid.SetColumn(valueText, 1);

        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            SmallChange = step,
            LargeChange = step * 2.0,
            TickFrequency = step,
            IsSnapToTickEnabled = true,
            Value = clamped,
            MinHeight = InGameTheme.SliderMinHeight,
            Margin = new Thickness(0, 4, 0, 6)
        };
        Grid.SetRow(slider, 1);
        Grid.SetColumnSpan(slider, 2);

        slider.ValueChanged += (_, args) =>
        {
            var snapped = step > 0
                ? Math.Round(args.NewValue / step) * step
                : args.NewValue;
            snapped = Math.Clamp(snapped, min, max);
            var formatted = formatter(snapped);
            if (!string.Equals(valueText.Text, formatted, StringComparison.Ordinal))
            {
                valueText.Text = formatted;
            }

            if (isSyncing())
            {
                return;
            }

            onChanged(snapped);
        };

        grid.Children.Add(labelText);
        grid.Children.Add(valueText);
        grid.Children.Add(slider);

        return new SliderHandle(grid, slider, valueText, formatter);
    }

    public static WrapPanel CreateActionWrap(IEnumerable<ActionButtonSpec> specs, bool compact = true)
    {
        var wrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal
        };

        foreach (var spec in specs)
        {
            var btn = CreateButton(spec.Label, spec.OnClick, spec.Tone, compact: compact);
            btn.Margin = new Thickness(0, 0, 12, 12);
            if (!string.IsNullOrWhiteSpace(spec.Tooltip))
            {
                ToolTip.SetTip(btn, spec.Tooltip);
            }

            wrap.Children.Add(btn);
        }

        return wrap;
    }
}
