using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Serialization;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// Applies Windows 11 DWM immersive dark title bars, computes DPI-safe work-area clamped bounds
/// across Per-Monitor V2 displays, and atomically persists <c>ui-settings.json</c>.
/// </summary>
public sealed class WpfWindowAppearanceService : IWindowAppearanceService
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private const double DefaultTargetWidthDip = 1280.0;
    private const double DefaultTargetHeightDip = 820.0;
    private const string SettingsFileName = "ui-settings.json";

    private readonly string _settingsFilePath;

    public WpfWindowAppearanceService()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            BridgeProtocolConstants.AppDataFolderName,
            SettingsFileName))
    {
    }

    public WpfWindowAppearanceService(string settingsFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsFilePath);
        _settingsFilePath = settingsFilePath;
    }

    public void Attach(
        Window window,
        Action<string>? onDpiScaleChanged = null,
        Func<bool>? isLiveDrawerOpenGetter = null,
        Action<bool>? isLiveDrawerOpenSetter = null,
        Func<(bool Enabled, int Seconds)>? countdownGetter = null,
        Action<bool, int>? countdownSetter = null)
    {
        ArgumentNullException.ThrowIfNull(window);

        var saved = TryLoadSettings();
        if (saved is not null)
        {
            isLiveDrawerOpenSetter?.Invoke(saved.IsLiveDrawerOpen);
            countdownSetter?.Invoke(saved.ApplyCountdownEnabled, Math.Clamp(saved.ApplyCountdownSeconds, 0, 120));
        }

        // Apply initial startup bounds before Show() using the primary work area.
        var initialWorkArea = SystemParameters.WorkArea;
        if (initialWorkArea.Width > 0 && initialWorkArea.Height > 0)
        {
            var clamped = ClampBoundsToWorkArea(initialWorkArea, saved, window.MinWidth, window.MinHeight);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = clamped.Left;
            window.Top = clamped.Top;
            window.Width = clamped.Width;
            window.Height = clamped.Height;
            if (saved?.IsMaximized == true)
            {
                window.WindowState = WindowState.Maximized;
            }
        }

        window.SourceInitialized += (_, _) =>
        {
            TryEnableImmersiveDarkTitleBar(window);
            var dpi = VisualTreeHelper.GetDpi(window);
            onDpiScaleChanged?.Invoke(FormatDpiScale(dpi));

            var monitorWorkArea = GetMonitorWorkAreaDip(window, dpi);
            if (window.WindowState != WindowState.Maximized)
            {
                var current = new UiWindowSettings
                {
                    Left = window.Left,
                    Top = window.Top,
                    Width = window.Width,
                    Height = window.Height,
                    IsMaximized = false
                };
                var clamped = ClampBoundsToWorkArea(monitorWorkArea, current, window.MinWidth, window.MinHeight);
                window.Left = clamped.Left;
                window.Top = clamped.Top;
                window.Width = clamped.Width;
                window.Height = clamped.Height;
            }
        };

        window.Closing += (_, e) =>
        {
            if (e.Cancel)
            {
                return;
            }

            var bounds = window.WindowState == WindowState.Maximized
                ? window.RestoreBounds
                : new Rect(window.Left, window.Top, window.Width, window.Height);

            var countdown = countdownGetter?.Invoke() ?? (true, 30);
            var snapshot = new UiWindowSettings
            {
                Left = double.IsFinite(bounds.Left) ? Math.Round(bounds.Left, 1) : null,
                Top = double.IsFinite(bounds.Top) ? Math.Round(bounds.Top, 1) : null,
                Width = double.IsFinite(bounds.Width) && bounds.Width > 0 ? Math.Round(bounds.Width, 1) : null,
                Height = double.IsFinite(bounds.Height) && bounds.Height > 0 ? Math.Round(bounds.Height, 1) : null,
                IsMaximized = window.WindowState == WindowState.Maximized,
                IsLiveDrawerOpen = isLiveDrawerOpenGetter?.Invoke() ?? false,
                ApplyCountdownEnabled = countdown.Enabled,
                ApplyCountdownSeconds = Math.Clamp(countdown.Seconds, 0, 120)
            };
            TrySaveSettings(snapshot);
        };
    }

    public void HandleDpiChanged(Window window, DpiScale newDpi)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.WindowState == WindowState.Maximized)
        {
            return;
        }

        var workArea = GetMonitorWorkAreaDip(window, newDpi);
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            return;
        }

        var current = new UiWindowSettings
        {
            Left = window.Left,
            Top = window.Top,
            Width = window.Width,
            Height = window.Height,
            IsMaximized = false
        };

        var clamped = ClampBoundsToWorkArea(workArea, current, window.MinWidth, window.MinHeight);
        window.Left = clamped.Left;
        window.Top = clamped.Top;
        window.Width = clamped.Width;
        window.Height = clamped.Height;
    }

    public Rect ComputeClampedBounds(Rect workAreaDip, UiWindowSettings? saved, double minWidth, double minHeight) =>
        ClampBoundsToWorkArea(workAreaDip, saved, minWidth, minHeight);

    public static string FormatDpiScale(DpiScale dpi)
    {
        var pct = (int)Math.Round(Math.Max(0.5, dpi.DpiScaleX) * 100.0, MidpointRounding.AwayFromZero);
        return $"{pct}% DPI";
    }

    /// <summary>
    /// Pure DPI-aware work-area clamping math: ensures startup and restored window bounds always fit
    /// cleanly inside <paramref name="workAreaDip"/> across 100%/125%/150%/175%+ displays.
    /// </summary>
    public static Rect ClampBoundsToWorkArea(Rect workAreaDip, UiWindowSettings? saved, double minWidth, double minHeight)
    {
        var safeWorkWidth = workAreaDip.Width > 0 && double.IsFinite(workAreaDip.Width) ? workAreaDip.Width : DefaultTargetWidthDip;
        var safeWorkHeight = workAreaDip.Height > 0 && double.IsFinite(workAreaDip.Height) ? workAreaDip.Height : DefaultTargetHeightDip;
        var workLeft = double.IsFinite(workAreaDip.Left) ? workAreaDip.Left : 0.0;
        var workTop = double.IsFinite(workAreaDip.Top) ? workAreaDip.Top : 0.0;

        var effectiveMinW = Math.Min(Math.Max(0.0, minWidth), safeWorkWidth);
        var effectiveMinH = Math.Min(Math.Max(0.0, minHeight), safeWorkHeight);

        var targetWidth = saved?.Width is { } sw && double.IsFinite(sw) && sw > 0
            ? sw
            : Math.Min(DefaultTargetWidthDip, safeWorkWidth * 0.92);

        var targetHeight = saved?.Height is { } sh && double.IsFinite(sh) && sh > 0
            ? sh
            : Math.Min(DefaultTargetHeightDip, safeWorkHeight * 0.90);

        var width = Math.Clamp(Math.Round(targetWidth), effectiveMinW, safeWorkWidth);
        var height = Math.Clamp(Math.Round(targetHeight), effectiveMinH, safeWorkHeight);

        var defaultLeft = workLeft + Math.Max(0.0, (safeWorkWidth - width) / 2.0);
        var defaultTop = workTop + Math.Max(0.0, (safeWorkHeight - height) / 2.0);

        var desiredLeft = saved?.Left is { } sl && double.IsFinite(sl) ? sl : defaultLeft;
        var desiredTop = saved?.Top is { } st && double.IsFinite(st) ? st : defaultTop;

        var maxLeft = workLeft + Math.Max(0.0, safeWorkWidth - width);
        var maxTop = workTop + Math.Max(0.0, safeWorkHeight - height);

        var left = Math.Clamp(Math.Round(desiredLeft), workLeft, maxLeft);
        var top = Math.Clamp(Math.Round(desiredTop), workTop, maxTop);

        return new Rect(left, top, width, height);
    }

    public UiWindowSettings? TryLoadSettings()
    {
        try
        {
            if (!File.Exists(_settingsFilePath))
            {
                return null;
            }

            var json = File.ReadAllText(_settingsFilePath);
            return JsonSerializer.Deserialize<UiWindowSettings>(json, CombatJsonOptions.Default);
        }
        catch
        {
            return null;
        }
    }

    public void TrySaveSettings(UiWindowSettings settings)
    {
        try
        {
            var dir = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(settings, CombatJsonOptions.Default);
            var tempPath = $"{_settingsFilePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsFilePath, overwrite: true);
        }
        catch
        {
        }
    }

    private static void TryEnableImmersiveDarkTitleBar(Window window)
    {
        try
        {
            if (PresentationSource.FromVisual(window) is not HwndSource hwndSource || hwndSource.Handle == IntPtr.Zero)
            {
                return;
            }

            var useDarkMode = 1;
            var hr = DwmSetWindowAttribute(hwndSource.Handle, DwmwaUseImmersiveDarkMode, ref useDarkMode, sizeof(int));
            if (hr != 0)
            {
                _ = DwmSetWindowAttribute(hwndSource.Handle, DwmwaUseImmersiveDarkModeBefore20H1, ref useDarkMode, sizeof(int));
            }
        }
        catch
        {
        }
    }

    private static Rect GetMonitorWorkAreaDip(Window window, DpiScale dpi)
    {
        try
        {
            if (PresentationSource.FromVisual(window) is HwndSource hwndSource && hwndSource.Handle != IntPtr.Zero)
            {
                var monitor = MonitorFromWindow(hwndSource.Handle, MonitorDefaultToNearest);
                if (monitor != IntPtr.Zero)
                {
                    var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                    if (GetMonitorInfo(monitor, ref info))
                    {
                        var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                        var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
                        var rc = info.rcWork;
                        return new Rect(
                            rc.Left / scaleX,
                            rc.Top / scaleY,
                            Math.Max(0, rc.Right - rc.Left) / scaleX,
                            Math.Max(0, rc.Bottom - rc.Top) / scaleY);
                    }
                }
            }
        }
        catch
        {
        }

        return SystemParameters.WorkArea;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }
}
