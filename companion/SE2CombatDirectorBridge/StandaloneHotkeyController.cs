namespace SE2CombatDirectorBridge;

using System;
using Keen.VRage.Core.Input;
using Keen.VRage.Input;
using Keen.VRage.Library.Utils;

/// <summary>
/// Cross-platform, P/Invoke-free standalone hotkey poller using Space Engineers 2's native
/// <see cref="InputDeviceManager"/> and <see cref="KeyboardInputs"/> on <c>VRageCore.UpdateQueue</c>.
/// Enables players running <c>SE2CombatDirectorBridge</c> via SE2 Plugin Loader (<c>se2pl.dev</c>) without
/// the optional Windows desktop app to launch WAR DEMO, cycle presets, toggle Valkyrie-1, or reset to Vanilla.
/// </summary>
internal sealed class StandaloneHotkeyController : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan ActionCooldown = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan MenuToggleCooldown = TimeSpan.FromMilliseconds(350);

    private readonly Func<Action, TimeSpan, bool> _tryEnqueueDelayed;
    private readonly Func<bool> _isWorldReady;
    private readonly Action _onToggleMenu;
    private readonly Action _onToggleWarDemo;
    private readonly Action _onCycleNextPreset;
    private readonly Action _onToggleWingman;
    private readonly Action _onResetToVanilla;

    private bool _pollScheduled;
    private bool _disposed;
    private bool _prevMenuDown;
    private bool _prevF8Down;
    private bool _prevF9Down;
    private bool _prevF10Down;
    private bool _prevF12Down;
    private DateTime _nextActionAllowedUtc = DateTime.MinValue;
    private DateTime _nextMenuToggleAllowedUtc = DateTime.MinValue;

    public StandaloneHotkeyController(
        Func<Action, TimeSpan, bool> tryEnqueueDelayed,
        Func<bool> isWorldReady,
        Action onToggleMenu,
        Action onToggleWarDemo,
        Action onCycleNextPreset,
        Action onToggleWingman,
        Action onResetToVanilla)
    {
        _tryEnqueueDelayed = tryEnqueueDelayed ?? throw new ArgumentNullException(nameof(tryEnqueueDelayed));
        _isWorldReady = isWorldReady ?? throw new ArgumentNullException(nameof(isWorldReady));
        _onToggleMenu = onToggleMenu ?? throw new ArgumentNullException(nameof(onToggleMenu));
        _onToggleWarDemo = onToggleWarDemo ?? throw new ArgumentNullException(nameof(onToggleWarDemo));
        _onCycleNextPreset = onCycleNextPreset ?? throw new ArgumentNullException(nameof(onCycleNextPreset));
        _onToggleWingman = onToggleWingman ?? throw new ArgumentNullException(nameof(onToggleWingman));
        _onResetToVanilla = onResetToVanilla ?? throw new ArgumentNullException(nameof(onResetToVanilla));
    }

    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        var disableFlag = Environment.GetEnvironmentVariable("SE2_COMBAT_DIRECTOR_DISABLE_HOTKEYS");
        if (string.Equals(disableFlag, "1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(disableFlag, "true", StringComparison.OrdinalIgnoreCase))
        {
            BridgeDiagnosticsLogger.Info(
                "Hotkeys",
                "Standalone in-game hotkeys disabled via SE2_COMBAT_DIRECTOR_DISABLE_HOTKEYS.");
            return;
        }

        EnsurePollScheduled();
    }

    public void Dispose()
    {
        _disposed = true;
    }

    private void EnsurePollScheduled()
    {
        if (_disposed || _pollScheduled)
        {
            return;
        }

        _pollScheduled = true;
        if (!_tryEnqueueDelayed(PollOnGameThread, PollInterval))
        {
            _pollScheduled = false;
        }
    }

    private void PollOnGameThread()
    {
        _pollScheduled = false;
        if (_disposed)
        {
            return;
        }

        try
        {
            // Never touch InputDeviceManager before a world is ready; early boot throws MissingMethodException
            // when ManualSingleton<InputDeviceManager>.Instance is queried before InputEngineComponent registers it.
            if (!_isWorldReady())
            {
                ResetLatches();
                return;
            }

            var keyboard = ManualSingleton<InputDeviceManager>.Instance?.Keyboard;
            if (keyboard is null)
            {
                ResetLatches();
                return;
            }

            // F3 is 100% unbound in Space Engineers 2 (ActionControlMapping.def) and Steam; require zero
            // modifiers on F3 so Ctrl/Alt/Shift combos never accidentally fire it. Keep Ctrl+Alt (without Shift)
            // for F8/F9/F10/F12 so vanilla spectator/debug function keys are never shadowed.
            var ctrlDown = KeyboardInputs.Control.IsActive(keyboard);
            var altDown = KeyboardInputs.Alt.IsActive(keyboard);
            var shiftDown = KeyboardInputs.Shift.IsActive(keyboard);
            var noModifiers = !ctrlDown && !altDown && !shiftDown;
            var modifiersActive = ctrlDown && altDown && !shiftDown;

            var menuDown = noModifiers && KeyboardInputs.F3.IsActive(keyboard);
            var f8Down = modifiersActive && KeyboardInputs.F8.IsActive(keyboard);
            var f9Down = modifiersActive && KeyboardInputs.F9.IsActive(keyboard);
            var f10Down = modifiersActive && KeyboardInputs.F10.IsActive(keyboard);
            var f12Down = modifiersActive && KeyboardInputs.F12.IsActive(keyboard);

            var menuPressed = menuDown && !_prevMenuDown;
            var f8Pressed = f8Down && !_prevF8Down;
            var f9Pressed = f9Down && !_prevF9Down;
            var f10Pressed = f10Down && !_prevF10Down;
            var f12Pressed = f12Down && !_prevF12Down;

            _prevMenuDown = menuDown;
            _prevF8Down = f8Down;
            _prevF9Down = f9Down;
            _prevF10Down = f10Down;
            _prevF12Down = f12Down;

            var now = DateTime.UtcNow;
            if (menuPressed)
            {
                if (now >= _nextMenuToggleAllowedUtc)
                {
                    _nextMenuToggleAllowedUtc = now + MenuToggleCooldown;
                    _onToggleMenu();
                }

                return;
            }

            if (!f8Pressed && !f9Pressed && !f10Pressed && !f12Pressed)
            {
                return;
            }

            if (now < _nextActionAllowedUtc)
            {
                return;
            }

            _nextActionAllowedUtc = now + ActionCooldown;

            if (f8Pressed)
            {
                _onToggleWarDemo();
            }
            else if (f9Pressed)
            {
                _onCycleNextPreset();
            }
            else if (f10Pressed)
            {
                _onToggleWingman();
            }
            else if (f12Pressed)
            {
                _onResetToVanilla();
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("Hotkeys", "Standalone hotkey poll failed.", ex);
        }
        finally
        {
            EnsurePollScheduled();
        }
    }

    private void ResetLatches()
    {
        _prevMenuDown = false;
        _prevF8Down = false;
        _prevF9Down = false;
        _prevF10Down = false;
        _prevF12Down = false;
    }
}
