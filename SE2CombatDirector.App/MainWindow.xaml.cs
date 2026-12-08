using System.ComponentModel;
using System.Windows;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.App.ViewModels;

namespace SE2CombatDirector.App;

/// <summary>
/// Main application window with constructor-injected MVVM DataContext, DWM dark chrome,
/// Per-Monitor V2 DPI work-area clamping, and unsaved-edits close confirmation.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private readonly IWindowAppearanceService _windowAppearanceService;

    public MainWindow(MainWindowViewModel viewModel, IWindowAppearanceService windowAppearanceService)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _windowAppearanceService = windowAppearanceService ?? throw new ArgumentNullException(nameof(windowAppearanceService));

        InitializeComponent();
        DataContext = _viewModel;

        Closing += OnWindowClosing;
        _windowAppearanceService.Attach(
            this,
            dpiText => _viewModel.CurrentDpiScaleText = dpiText,
            () => _viewModel.IsLiveDrawerOpen,
            open => _viewModel.IsLiveDrawerOpen = open,
            () => (_viewModel.IsApplyCountdownEnabled, _viewModel.ApplyCountdownSeconds),
            (enabled, seconds) =>
            {
                _viewModel.IsApplyCountdownEnabled = enabled;
                _viewModel.ApplyCountdownSeconds = seconds;
            });
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _viewModel.CurrentDpiScaleText = WpfWindowAppearanceService.FormatDpiScale(newDpi);
        _windowAppearanceService.HandleDpiChanged(this, newDpi);
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_viewModel.ConfirmCloseIfUnsaved())
        {
            e.Cancel = true;
        }
    }
}
