namespace SE2CombatDirectorBridge.UI;

using Avalonia;
using Avalonia.Media;

/// <summary>
/// Semantic button accents for the SE2 Combat Director in-game tactical overlay.
/// </summary>
internal enum TacticalButtonTone
{
    Neutral,
    Primary,
    Success,
    Warning,
    Danger,
    ActiveTab,
    InactiveTab
}

/// <summary>
/// High-contrast Space Engineers 2 tactical dark theme palette, Terathon Slug vector typography scale,
/// and spacing constants calibrated to SE2's <c>1920x1080</c> design canvas (<c>FontSizes.axaml</c> /
/// <c>Dimensions.axaml</c>, where <c>Text-Size-Medium = 24</c> and <c>NotoSans</c> registers
/// <c>Regular</c> (<c>400</c>) and <c>Bold</c> (<c>700</c>)).
/// </summary>
internal static class InGameTheme
{
    /// <summary>
    /// SE2's native GPU vector Slug UI font family (<c>NotoSans_FontFamilyDefinition.def</c>).
    /// Note: only <see cref="FontWeight.Normal"/> and <see cref="FontWeight.Bold"/> are registered in vanilla content.
    /// </summary>
    public static readonly FontFamily UiFontFamily = new("NotoSans");

    // Typography scale matched to Keen's Game2.Client FontSizes.axaml (1920x1080 design units)
    public const double FontWindowTitle = 32.0;
    public const double FontCardTitle = 26.0;
    public const double FontTab = 23.0;
    public const double FontButton = 22.0;
    public const double FontButtonCompact = 21.0;
    public const double FontBody = 22.0;
    public const double FontValue = 22.0;
    public const double FontBadge = 20.0;
    public const double FontSubtitle = 19.0;

    // Control heights matched to Keen's Dimensions.axaml
    public const double TabButtonMinHeight = 52.0;
    public const double ButtonMinHeight = 48.0;
    public const double CompactButtonMinHeight = 44.0;
    public const double ComboBoxMinHeight = 48.0;
    public const double SliderMinHeight = 36.0;

    public static readonly IBrush DimmerBackdrop = new SolidColorBrush(Color.FromArgb(184, 5, 9, 15));
    public static readonly IBrush WindowBackground = new SolidColorBrush(Color.FromArgb(250, 12, 18, 27));
    public static readonly IBrush HeaderBackground = new SolidColorBrush(Color.FromArgb(255, 17, 26, 39));
    public static readonly IBrush CardBackground = new SolidColorBrush(Color.FromArgb(248, 19, 29, 43));
    public static readonly IBrush SubPanelBackground = new SolidColorBrush(Color.FromArgb(245, 14, 21, 32));
    public static readonly IBrush FooterBackground = new SolidColorBrush(Color.FromArgb(255, 14, 21, 31));

    public static readonly IBrush BorderSubtle = new SolidColorBrush(Color.FromArgb(255, 48, 68, 94));
    public static readonly IBrush BorderAccent = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));

    public static readonly IBrush TextPrimary = new SolidColorBrush(Color.FromArgb(255, 244, 248, 252));
    public static readonly IBrush TextSecondary = new SolidColorBrush(Color.FromArgb(255, 182, 200, 220));
    public static readonly IBrush TextMuted = new SolidColorBrush(Color.FromArgb(255, 148, 168, 192));

    public static readonly IBrush AccentCyan = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
    public static readonly IBrush AccentGreen = new SolidColorBrush(Color.FromArgb(255, 52, 211, 153));
    public static readonly IBrush AccentAmber = new SolidColorBrush(Color.FromArgb(255, 251, 191, 36));
    public static readonly IBrush AccentRed = new SolidColorBrush(Color.FromArgb(255, 248, 113, 113));

    public static readonly IBrush BtnNeutralBg = new SolidColorBrush(Color.FromArgb(255, 31, 45, 64));
    public static readonly IBrush BtnNeutralBorder = new SolidColorBrush(Color.FromArgb(255, 68, 94, 126));

    public static readonly IBrush BtnPrimaryBg = new SolidColorBrush(Color.FromArgb(255, 14, 116, 168));
    public static readonly IBrush BtnPrimaryBorder = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));

    public static readonly IBrush BtnSuccessBg = new SolidColorBrush(Color.FromArgb(255, 21, 128, 86));
    public static readonly IBrush BtnSuccessBorder = new SolidColorBrush(Color.FromArgb(255, 52, 211, 153));

    public static readonly IBrush BtnWarningBg = new SolidColorBrush(Color.FromArgb(255, 154, 94, 18));
    public static readonly IBrush BtnWarningBorder = new SolidColorBrush(Color.FromArgb(255, 251, 191, 36));

    public static readonly IBrush BtnDangerBg = new SolidColorBrush(Color.FromArgb(255, 153, 35, 45));
    public static readonly IBrush BtnDangerBorder = new SolidColorBrush(Color.FromArgb(255, 248, 113, 113));

    public static readonly IBrush TabActiveBg = new SolidColorBrush(Color.FromArgb(255, 22, 82, 124));
    public static readonly IBrush TabInactiveBg = new SolidColorBrush(Color.FromArgb(255, 22, 32, 46));

    public static readonly IBrush BadgeBgDark = new SolidColorBrush(Color.FromArgb(255, 24, 36, 52));
    public static readonly IBrush BadgeBgDanger = new SolidColorBrush(Color.FromArgb(255, 96, 24, 34));
    public static readonly IBrush BadgeBgSuccess = new SolidColorBrush(Color.FromArgb(255, 18, 80, 56));
    public static readonly IBrush BadgeBgWarning = new SolidColorBrush(Color.FromArgb(255, 96, 60, 14));

    public static readonly CornerRadius WindowCorner = new(10);
    public static readonly CornerRadius CardCorner = new(8);
    public static readonly CornerRadius ButtonCorner = new(6);
    public static readonly CornerRadius BadgeCorner = new(6);

    public static readonly Thickness OnePx = new(1);
    public static readonly Thickness TwoPx = new(2);
    public static readonly Thickness CardPadding = new(20, 16);
    public static readonly Thickness ButtonPadding = new(20, 10);
    public static readonly Thickness CompactButtonPadding = new(16, 8);
    public static readonly Thickness TabButtonPadding = new(24, 10);
}
