using System.Windows;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// Snapshot of window geometry used for DPI-aware work-area clamping.
/// Persisted together with desktop preferences in <c>ui-settings.json</c> via <see cref="Core.Storage.IAppUserSettingsStore"/>.
/// </summary>
public sealed record UiWindowSettings
{
    public double? Left { get; init; }

    public double? Top { get; init; }

    public double? Width { get; init; }

    public double? Height { get; init; }

    public bool IsMaximized { get; init; }
}

/// <summary>
/// Manages Windows 11 DWM dark title bars, Per-Monitor V2 DPI work-area clamping, and
/// unified window-bounds persistence via <see cref="Core.Storage.IAppUserSettingsStore"/>.
/// </summary>
public interface IWindowAppearanceService
{
    void Attach(Window window, Action<string>? onDpiScaleChanged = null);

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

    public void Attach(Window window, Action<string>? onDpiScaleChanged = null)
    {
    }

    public void HandleDpiChanged(Window window, DpiScale newDpi)
    {
    }

    public Rect ComputeClampedBounds(Rect workAreaDip, UiWindowSettings? saved, double minWidth, double minHeight) =>
        WpfWindowAppearanceService.ClampBoundsToWorkArea(workAreaDip, saved, minWidth, minHeight);
}
