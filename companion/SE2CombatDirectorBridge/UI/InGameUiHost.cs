namespace SE2CombatDirectorBridge.UI;

using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Platform;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using Keen.VRage.UI.EngineComponents;
using Keen.VRage.UI.Screens;

/// <summary>
/// Isolated SE2 <c>VRage.UI</c> adapter that hosts pure-C# Avalonia <see cref="Control"/> content
/// inside Space Engineers 2's native <see cref="ScreenManager"/> using <see cref="ScreenView"/> and
/// <see cref="InputExclusiveScreenViewModel"/>.
/// <para>
/// This is the <b>only</b> file in the in-game UI layer that touches <c>Keen.VRage.UI.*</c>, keeping
/// all tactical views decoupled from Keen UI internals and easy to maintain across SE2 updates.
/// </para>
/// <para>
/// <b>CRITICAL LIFECYCLE INVARIANTS:</b>
/// <list type="number">
/// <item>Never touch <see cref="Dispatcher.UIThread"/> (or construct <see cref="DispatcherTimer"/>) before
/// <see cref="UIEngineComponent"/> has initialized <c>AvaloniaApp</c> (<c>uiEngine.ScreenManager is ScreenManager</c>),
/// otherwise <c>Dispatcher.s_uiThread</c> permanently caches <c>NullDispatcherImpl</c> and blanks SE2's entire GUI.</item>
/// <item>Always instantiate <see cref="ScreenView"/> subclasses via <see cref="ScreenManager.CreateAdvancedScreen"/>
/// so <c>ScreenViewInitializer</c> populates pending screen data.</item>
/// <item>Screens opened directly on <see cref="ScreenManager"/> bypass <c>SharedUIComponent.CreateScreen</c>, so
/// explicitly enable <see cref="IPlatformWindow.ShowCursor"/> (and release <see cref="IPlatformWindow.CaptureCursor"/>)
/// on open and restore the saved cursor state on close (matching Keen's <c>DebugMenuSessionComponent</c> and
/// <c>VoxelHandSettingsPanelScreenViewModel</c>).</item>
/// </list>
/// </para>
/// </summary>
internal sealed class InGameUiHost : IDisposable
{
    private readonly Func<Control> _contentFactory;
    private CombatDirectorScreenView? _activeScreen;
    private bool _hasSavedCursorState;
    private bool _savedShowCursor;
    private bool _savedCaptureCursor;
    private bool _disposed;

    public InGameUiHost(Func<Control> contentFactory)
    {
        _contentFactory = contentFactory ?? throw new ArgumentNullException(nameof(contentFactory));
    }

    public bool IsOpen => _activeScreen is not null && !_disposed;

    public event Action? Opened;

    public event Action? Closed;

    public bool Toggle()
    {
        if (_disposed)
        {
            return false;
        }

        if (IsOpen)
        {
            Close();
            return false;
        }

        return Open();
    }

    public bool Open()
    {
        if (_disposed)
        {
            return false;
        }

        if (IsOpen)
        {
            return true;
        }

        try
        {
            // Verify UIEngineComponent & ScreenManager exist BEFORE touching Dispatcher.UIThread so we can
            // never poison Dispatcher.s_uiThread with NullDispatcherImpl prior to AvaloniaApp.Initialize.
            var uiEngine = EngineComponent.TryGet<UIEngineComponent>();
            if (uiEngine?.ScreenManager is not ScreenManager)
            {
                BridgeDiagnosticsLogger.Warn("InGameUI", "UIEngineComponent / ScreenManager is not ready yet.");
                return false;
            }

            if (Dispatcher.UIThread.CheckAccess())
            {
                return OpenOnUiThread();
            }

            Dispatcher.UIThread.Post(() => OpenOnUiThread(), DispatcherPriority.Normal);
            return true;
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("InGameUI", "Failed to open in-game tactical menu.", ex);
            return false;
        }
    }

    public void Close()
    {
        if (_activeScreen is null)
        {
            return;
        }

        try
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                CloseOnUiThread();
            }
            else
            {
                Dispatcher.UIThread.Post(CloseOnUiThread, DispatcherPriority.Normal);
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("InGameUI", "Failed to close in-game tactical menu cleanly.", ex);
            _activeScreen = null;
            RestorePlatformCursorState();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Close();
    }

    /// <summary>
    /// Re-asserts platform arrow cursor visibility while the tactical menu remains open,
    /// protecting against background vanilla screens closing and hiding <see cref="IPlatformWindow.ShowCursor"/>.
    /// </summary>
    public void EnsureCursorVisibleWhileOpen()
    {
        if (!IsOpen)
        {
            return;
        }

        try
        {
            var window = TryGetPlatformWindow();
            if (window is null)
            {
                return;
            }

            if (window.CaptureCursor)
            {
                window.CaptureCursor = false;
            }

            if (!window.ShowCursor)
            {
                window.ShowCursor = true;
                window.SetCursor(StandardPlatformCursor.Arrow);
            }
        }
        catch
        {
        }
    }

    private bool OpenOnUiThread()
    {
        if (_disposed || _activeScreen is not null)
        {
            return _activeScreen is not null;
        }

        var uiEngine = EngineComponent.TryGet<UIEngineComponent>();
        if (uiEngine?.ScreenManager is not ScreenManager screenManager)
        {
            BridgeDiagnosticsLogger.Warn("InGameUI", "UIEngineComponent / ScreenManager is not ready yet.");
            return false;
        }

        var content = _contentFactory();
        CombatDirectorScreenView? screen = null;
        var viewModel = new CombatDirectorScreenViewModel(() => NotifyScreenClosedByEngine(screen));

        var created = screenManager.CreateAdvancedScreen(
            typeof(CombatDirectorScreenView),
            viewModel,
            ScreenLayer.Top);
        if (created is not CombatDirectorScreenView typedScreen)
        {
            BridgeDiagnosticsLogger.Warn("InGameUI", "ScreenManager.CreateAdvancedScreen did not return CombatDirectorScreenView.");
            return false;
        }

        screen = typedScreen;
        screen.SkipResourcePinning = true;
        screen.Configure(content, CloseOnUiThread);
        screen.OnDisposing += OnScreenDisposed;
        screen.OnDisposed += OnScreenDisposed;

        _activeScreen = screen;
        try
        {
            screen.Open(waitForResources: false, skipTransition: true);
            EnablePlatformCursorForMenu();
            screen.Focus();
            Opened?.Invoke();
            BridgeDiagnosticsLogger.Info("InGameUI", "Opened in-game Combat Director tactical menu.");
            return true;
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("InGameUI", "ScreenManager failed while opening tactical menu.", ex);
            screen.OnDisposing -= OnScreenDisposed;
            screen.OnDisposed -= OnScreenDisposed;
            _activeScreen = null;
            RestorePlatformCursorState();
            try
            {
                screen.Dispose();
            }
            catch
            {
            }

            return false;
        }
    }

    private void CloseOnUiThread()
    {
        var screen = _activeScreen;
        if (screen is null)
        {
            return;
        }

        _activeScreen = null;
        screen.OnDisposing -= OnScreenDisposed;
        screen.OnDisposed -= OnScreenDisposed;

        try
        {
            EngineComponent.TryGet<UIEngineComponent>()?.ClearKeyboardFocus();
        }
        catch
        {
        }

        try
        {
            screen.Terminate();
        }
        catch
        {
            try
            {
                screen.Dispose();
            }
            catch
            {
            }
        }

        RestorePlatformCursorState();
        Closed?.Invoke();
        BridgeDiagnosticsLogger.Info("InGameUI", "Closed in-game Combat Director tactical menu.");
    }

    private void OnScreenDisposed(IObservableDisposable sender)
    {
        NotifyScreenClosedByEngine(sender as CombatDirectorScreenView);
    }

    private void NotifyScreenClosedByEngine(CombatDirectorScreenView? screen)
    {
        if (screen is null || !ReferenceEquals(_activeScreen, screen))
        {
            return;
        }

        _activeScreen = null;
        screen.OnDisposing -= OnScreenDisposed;
        screen.OnDisposed -= OnScreenDisposed;
        RestorePlatformCursorState();
        Closed?.Invoke();
        BridgeDiagnosticsLogger.Info("InGameUI", "Closed in-game Combat Director tactical menu.");
    }

    private void EnablePlatformCursorForMenu()
    {
        try
        {
            var window = TryGetPlatformWindow();
            if (window is null)
            {
                return;
            }

            if (!_hasSavedCursorState)
            {
                _savedShowCursor = window.ShowCursor;
                _savedCaptureCursor = window.CaptureCursor;
                _hasSavedCursorState = true;
            }

            window.CaptureCursor = false;
            window.ShowCursor = true;
            window.SetCursor(StandardPlatformCursor.Arrow);
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("InGameUI", "Failed to show platform mouse cursor for in-game menu.", ex);
        }
    }

    private void RestorePlatformCursorState()
    {
        if (!_hasSavedCursorState)
        {
            return;
        }

        _hasSavedCursorState = false;
        try
        {
            var window = TryGetPlatformWindow();
            if (window is null)
            {
                return;
            }

            window.CaptureCursor = _savedCaptureCursor;
            window.ShowCursor = _savedShowCursor;
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("InGameUI", "Failed to restore platform mouse cursor state.", ex);
        }
    }

    private static IPlatformWindow? TryGetPlatformWindow()
    {
        var engine = Singleton<VRageCore>.Instance?.Engine;
        return engine is null
            ? null
            : EntityFunctions.SingleOrDefault<IPlatformWindows>(engine)?.Window;
    }

    private sealed class CombatDirectorScreenViewModel : InputExclusiveScreenViewModel
    {
        private readonly Action _onClosedByEngine;

        public CombatDirectorScreenViewModel(Action onClosedByEngine)
            : base(factory: null)
        {
            _onClosedByEngine = onClosedByEngine;
            InitializeInputContext();
            NeedsBackground = false;
            KeepsOtherScreensVisible = true;
            NeedsGeneralUIInput = true;
            AllowsInputBelowUI = false;
            AllowsInputFromLowerScreens = false;
            CanHaveFocus = true;
            DisposeOnClosingAction = true;
            AssignNoTransition();
        }

        public override void OnClose()
        {
            base.OnClose();
            _onClosedByEngine();
        }
    }

    private sealed class CombatDirectorScreenView : ScreenView
    {
        private static readonly Cursor DefaultArrowCursor = new(StandardCursorType.Arrow);
        private Action? _onEscapeClose;

        public CombatDirectorScreenView()
        {
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;
            UseLayoutRounding = true;
            FontFamily = InGameTheme.UiFontFamily;
            FontSize = InGameTheme.FontBody;
            Cursor = DefaultArrowCursor;
            Focusable = true;
            KeyDown += OnKeyDown;
        }

        public void Configure(Control content, Action onEscapeClose)
        {
            _onEscapeClose = onEscapeClose;
            Content = content;
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _onEscapeClose is not null)
            {
                e.Handled = true;
                _onEscapeClose();
            }
        }
    }
}
