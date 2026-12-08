using System.Windows;
using System.Windows.Controls;

namespace SE2CombatDirector.App.Controls;

/// <summary>
/// Adaptive masonry-balanced 2-column <see cref="Panel"/>: arranges visible cards in 2 equal-width
/// columns when available width meets or exceeds <see cref="TwoColumnMinWidth"/> (always placing each
/// card into the shorter column), and gracefully collapses into 1 column on narrower or high-DPI screens.
/// </summary>
public sealed class ResponsiveTwoColumnPanel : Panel
{
    public static readonly DependencyProperty TwoColumnMinWidthProperty =
        DependencyProperty.Register(
            nameof(TwoColumnMinWidth),
            typeof(double),
            typeof(ResponsiveTwoColumnPanel),
            new FrameworkPropertyMetadata(880.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ColumnGapProperty =
        DependencyProperty.Register(
            nameof(ColumnGap),
            typeof(double),
            typeof(ResponsiveTwoColumnPanel),
            new FrameworkPropertyMetadata(14.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty RowGapProperty =
        DependencyProperty.Register(
            nameof(RowGap),
            typeof(double),
            typeof(ResponsiveTwoColumnPanel),
            new FrameworkPropertyMetadata(14.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double TwoColumnMinWidth
    {
        get => (double)GetValue(TwoColumnMinWidthProperty);
        set => SetValue(TwoColumnMinWidthProperty, value);
    }

    public double ColumnGap
    {
        get => (double)GetValue(ColumnGapProperty);
        set => SetValue(ColumnGapProperty, value);
    }

    public double RowGap
    {
        get => (double)GetValue(RowGapProperty);
        set => SetValue(RowGapProperty, value);
    }

    /// <summary>
    /// Diagnostic indicator reporting the active column count (<c>1</c> or <c>2</c>) from the most recent layout pass.
    /// </summary>
    public int ActiveColumnCount { get; private set; } = 1;

    protected override Size MeasureOverride(Size availableSize)
    {
        var hasFiniteWidth = !double.IsInfinity(availableSize.Width) && !double.IsNaN(availableSize.Width);
        var useTwoColumns = hasFiniteWidth && availableSize.Width >= TwoColumnMinWidth;
        ActiveColumnCount = useTwoColumns ? 2 : 1;

        var rowGap = Math.Max(0.0, RowGap);
        var colGap = Math.Max(0.0, ColumnGap);

        if (!useTwoColumns)
        {
            var childConstraint = new Size(hasFiniteWidth ? availableSize.Width : double.PositiveInfinity, double.PositiveInfinity);
            var totalHeight = 0.0;
            var maxWidth = 0.0;
            var visibleIndex = 0;

            foreach (UIElement child in InternalChildren)
            {
                if (child.Visibility == Visibility.Collapsed)
                {
                    continue;
                }

                child.Measure(childConstraint);
                if (visibleIndex > 0)
                {
                    totalHeight += rowGap;
                }

                totalHeight += child.DesiredSize.Height;
                maxWidth = Math.Max(maxWidth, child.DesiredSize.Width);
                visibleIndex++;
            }

            return new Size(hasFiniteWidth ? availableSize.Width : maxWidth, totalHeight);
        }

        var columnWidth = Math.Max(0.0, (availableSize.Width - colGap) / 2.0);
        var colConstraint = new Size(columnWidth, double.PositiveInfinity);
        var col0Height = 0.0;
        var col1Height = 0.0;
        var col0Count = 0;
        var col1Count = 0;

        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            child.Measure(colConstraint);
            if (col0Height <= col1Height)
            {
                if (col0Count > 0)
                {
                    col0Height += rowGap;
                }

                col0Height += child.DesiredSize.Height;
                col0Count++;
            }
            else
            {
                if (col1Count > 0)
                {
                    col1Height += rowGap;
                }

                col1Height += child.DesiredSize.Height;
                col1Count++;
            }
        }

        return new Size(availableSize.Width, Math.Max(col0Height, col1Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var useTwoColumns = finalSize.Width >= TwoColumnMinWidth;
        ActiveColumnCount = useTwoColumns ? 2 : 1;

        var rowGap = Math.Max(0.0, RowGap);
        var colGap = Math.Max(0.0, ColumnGap);

        if (!useTwoColumns)
        {
            var y = 0.0;
            var visibleIndex = 0;
            foreach (UIElement child in InternalChildren)
            {
                if (child.Visibility == Visibility.Collapsed)
                {
                    continue;
                }

                if (visibleIndex > 0)
                {
                    y += rowGap;
                }

                var h = child.DesiredSize.Height;
                child.Arrange(new Rect(0.0, y, finalSize.Width, h));
                y += h;
                visibleIndex++;
            }

            return new Size(finalSize.Width, y);
        }

        var columnWidth = Math.Max(0.0, (finalSize.Width - colGap) / 2.0);
        var col0Y = 0.0;
        var col1Y = 0.0;
        var col0Count = 0;
        var col1Count = 0;

        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            var h = child.DesiredSize.Height;
            if (col0Y <= col1Y)
            {
                if (col0Count > 0)
                {
                    col0Y += rowGap;
                }

                child.Arrange(new Rect(0.0, col0Y, columnWidth, h));
                col0Y += h;
                col0Count++;
            }
            else
            {
                if (col1Count > 0)
                {
                    col1Y += rowGap;
                }

                child.Arrange(new Rect(columnWidth + colGap, col1Y, columnWidth, h));
                col1Y += h;
                col1Count++;
            }
        }

        return new Size(finalSize.Width, Math.Max(col0Y, col1Y));
    }
}
