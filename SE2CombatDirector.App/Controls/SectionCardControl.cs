using System.Windows;
using System.Windows.Controls;

namespace SE2CombatDirector.App.Controls;

/// <summary>
/// Reusable dark card <see cref="ContentControl"/> with vector icon, title, optional subtitle,
/// and optional right-hand header slot (such as a master-enable toggle switch).
/// Styled via implicit <c>Style</c> in <c>Styles\Controls.Containers.xaml</c>.
/// </summary>
public sealed class SectionCardControl : ContentControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(SectionCardControl), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SubtitleProperty =
        DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(SectionCardControl), new PropertyMetadata(null));

    public static readonly DependencyProperty IconKeyProperty =
        DependencyProperty.Register(nameof(IconKey), typeof(string), typeof(SectionCardControl), new PropertyMetadata(null));

    public static readonly DependencyProperty HeaderRightContentProperty =
        DependencyProperty.Register(nameof(HeaderRightContent), typeof(object), typeof(SectionCardControl), new PropertyMetadata(null));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public string? IconKey
    {
        get => (string?)GetValue(IconKeyProperty);
        set => SetValue(IconKeyProperty, value);
    }

    public object? HeaderRightContent
    {
        get => GetValue(HeaderRightContentProperty);
        set => SetValue(HeaderRightContentProperty, value);
    }
}
