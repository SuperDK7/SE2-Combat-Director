using System.Windows;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// Persisted window geometry and workspace drawer state stored in <c>%LocalAppData%\SE2 Combat Director\ui-settings.json</c>.
/// </summary>
public sealed record UiWindowSettings
{
    public double? Left { get; init; }

    public double? Top { get; init; }

    public double? Width { get; init; }

    public double? Height { get; init; }

    public bool IsMaximized { get; init; }

    public bool IsLiveDrawerOpen { get; init; }

    public bool ApplyCountdownEnabled { get; init; } = true;

    public int ApplyCountdownSeconds { get; init; } = 30;
}

/// <summary>
/// Manages Windows 11 DWM dark title bars, Per-Monitor V2 DPI work-area clamping, and atomic
/// persistence of <see cref="UiWindowSettings"/>.
/// </summary>
public interface IWindowAppearanceService
{
    void Attach(
        Window window,
        Action<string>? onDpiScaleChanged = null,
        Func<bool>? isLiveDrawerOpenGetter = null,
        Action<bool>? isLiveDrawerOpenSetter = null,
        Func<(bool Enabled, int Seconds)>? countdownGetter = null,
        Action<bool, int>? countdownSetter = null);

    void HandleDpiChanged(Window window, DpiScale newDpi);

    Rect ComputeClampedBounds(Rect workAreaDip, UiWindowSettings? saved, double minWidth, double minHeight);
}

/// <summary>
/// No-op window appearance service for headless STA tests and <c>--smoke-test</c> runs
/// so user <c>ui-settings.json</c> is never read or overwritten during automated runs.
/// </summary>
public sealed class NullWindowAppearanceService : IWindowAppearanceService
{
    public static NullWindowAppearanceService Instance { get; } = new();

    public void Attach(
        Window window,
        Action<string>? onDpiScaleChanged = null,
        Func<bool>? isLiveDrawerOpenGetter = null,
        Action<bool>? isLiveDrawerOpenSetter = null,
        Func<(bool Enabled, int Seconds)>? countdownGetter = null,
        Action<bool, int>? countdownSetter = null)
    {
    }

    public void HandleDpiChanged(Window window, DpiScale newDpi)
    {
    }

    public Rect ComputeClampedBounds(Rect workAreaDip, UiWindowSettings? saved, double minWidth, double minHeight) =>
        WpfWindowAppearanceService.ClampBoundsToWorkArea(workAreaDip, saved, minWidth, minHeight);
}
