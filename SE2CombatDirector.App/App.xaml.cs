using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.App.ViewModels;
using SE2CombatDirector.Core.Bridge;
using SE2CombatDirector.Core.DependencyInjection;
using SE2CombatDirector.Core.Launch;
using SE2CombatDirector.Core.Storage;

namespace SE2CombatDirector.App;

/// <summary>
/// Composition root for the SE2 Combat Director WPF application.
/// </summary>
public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\SE2CombatDirector_SingleInstance_v1";

    private readonly DispatcherExceptionThrottler _exceptionThrottler = new();
    private ServiceProvider? _serviceProvider;
    private Mutex? _singleInstanceMutex;
    private bool _ownsSingleInstanceMutex;
    private bool _isSmokeRun;
    private bool _isScreenshotRun;
    private string? _smokeTempDir;

    public static IServiceCollection ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddCombatDirectorCore();
        services.TryAddSingleton<IAppLogger>(static _ => new FileAppLogger());
        services.TryAddSingleton<IUiDispatcher, WpfUiDispatcher>();
        services.TryAddSingleton<IErrorDialogService, WpfErrorDialogService>();
        services.TryAddSingleton<IShellService, WpfShellService>();
        services.TryAddSingleton<IFileDialogService, WpfFileDialogService>();
        services.TryAddSingleton<IWindowAppearanceService>(static sp =>
            new WpfWindowAppearanceService(sp.GetRequiredService<IAppUserSettingsStore>()));
        services.TryAddSingleton<ITacticalSpeechSynthesizer>(static _ =>
            OperatingSystem.IsWindows()
                ? new WindowsOneCoreSpeechSynthesizer()
                : NullTacticalSpeechSynthesizer.Instance);
        services.TryAddSingleton<ITacticalAudioService>(static sp =>
            new WpfTacticalAudioService(sp.GetRequiredService<ITacticalSpeechSynthesizer>()));

        services.TryAddSingleton<BridgeConnectionViewModel>();
        services.TryAddSingleton<EnemiesTabViewModel>();
        services.TryAddSingleton<SquadsAndModesTabViewModel>();
        services.TryAddSingleton<PlayerAndLoadoutTabViewModel>();
        services.TryAddSingleton<LootTabViewModel>();
        services.TryAddSingleton<SmokeWeatherGrenadesTabViewModel>();
        services.TryAddSingleton<BossTabViewModel>();
        services.TryAddSingleton<OperationsTabViewModel>();
        services.TryAddSingleton<CampaignAndAlliesTabViewModel>();

        services.AddSingleton<ISectionPageViewModel>(static sp => sp.GetRequiredService<EnemiesTabViewModel>());
        services.AddSingleton<ISectionPageViewModel>(static sp => sp.GetRequiredService<SquadsAndModesTabViewModel>());
        services.AddSingleton<ISectionPageViewModel>(static sp => sp.GetRequiredService<PlayerAndLoadoutTabViewModel>());
        services.AddSingleton<ISectionPageViewModel>(static sp => sp.GetRequiredService<LootTabViewModel>());
        services.AddSingleton<ISectionPageViewModel>(static sp => sp.GetRequiredService<SmokeWeatherGrenadesTabViewModel>());
        services.AddSingleton<ISectionPageViewModel>(static sp => sp.GetRequiredService<BossTabViewModel>());
        services.AddSingleton<ISectionPageViewModel>(static sp => sp.GetRequiredService<OperationsTabViewModel>());
        services.AddSingleton<ISectionPageViewModel>(static sp => sp.GetRequiredService<CampaignAndAlliesTabViewModel>());

        services.TryAddSingleton<MainWindowViewModel>();
        services.TryAddSingleton<MainWindow>();

        return services;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try
        {
            _isSmokeRun = e.Args.Length >= 1 && string.Equals(e.Args[0], "--smoke-test", StringComparison.OrdinalIgnoreCase);
            _isScreenshotRun = e.Args.Length >= 1 && string.Equals(e.Args[0], "--capture-screenshots", StringComparison.OrdinalIgnoreCase);

            // R-02: Enforce user-scoped single-instance Mutex on interactive launch (bypassed in automated runs).
            if (!_isSmokeRun && !_isScreenshotRun)
            {
                _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
                _ownsSingleInstanceMutex = createdNew;
                if (!createdNew)
                {
                    _singleInstanceMutex.Dispose();
                    _singleInstanceMutex = null;
                    TryActivateExistingMainWindow();
                    Shutdown(0);
                    return;
                }
            }

            var services = new ServiceCollection();
            ConfigureServices(services);

            if (_isSmokeRun || _isScreenshotRun)
            {
                _smokeTempDir = Path.Combine(Path.GetTempPath(), "SE2CombatDirectorSmoke_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(_smokeTempDir);
                services.AddSingleton<IAppLogger>(NullAppLogger.Instance);
                services.AddSingleton<IProfileStore>(sp => new ProfileStore(sp.GetRequiredService<TimeProvider>(), _smokeTempDir));
                services.AddSingleton<INemesisRosterStore>(_ => new NemesisRosterStore(_smokeTempDir));
                services.AddSingleton<IAppUserSettingsStore>(_ => new FileAppUserSettingsStore(_smokeTempDir));
                services.AddSingleton<ICompanionPluginRegistry>(_ => new FileCompanionPluginRegistry(Path.Combine(_smokeTempDir, FileCompanionPluginRegistry.DefaultRegistryFolderName)));
                services.AddSingleton<ISe2ProcessDetector>(NullSe2ProcessDetector.Instance);
                services.AddSingleton<ICombatBridgeClient>(_ => new AppSmokeRunner.SmokeOfflineBridgeClient());
                services.AddSingleton<IErrorDialogService>(NullErrorDialogService.Instance);
                services.AddSingleton<IShellService>(NullShellService.Instance);
                services.AddSingleton<IFileDialogService>(NullFileDialogService.Instance);
                services.AddSingleton<IWindowAppearanceService>(NullWindowAppearanceService.Instance);
                services.AddSingleton<ITacticalSpeechSynthesizer>(NullTacticalSpeechSynthesizer.Instance);
                services.AddSingleton<ITacticalAudioService>(NullTacticalAudioService.Instance);
            }

            _serviceProvider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

            if (_isSmokeRun)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var reportPath = e.Args.Length >= 2 ? e.Args[1] : null;
                _ = RunSmokeAndShutdownAsync(_serviceProvider, reportPath);
                return;
            }

            if (_isScreenshotRun)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var outDir = e.Args.Length >= 2 ? e.Args[1] : Path.Combine(Environment.CurrentDirectory, "docs", "images");
                _ = RunScreenshotCaptureAndShutdownAsync(_serviceProvider, outDir);
                return;
            }

            var logger = _serviceProvider.GetRequiredService<IAppLogger>();
            logger.Info("App", "SE2 Combat Director starting up.");

            var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            mainWindow.Show();

            var mainVm = _serviceProvider.GetRequiredService<MainWindowViewModel>();
            _ = mainVm.InitializeAsync();
        }
        catch (Exception ex)
        {
            _serviceProvider?.GetService<IAppLogger>()?.Error("App", "Fatal startup failure.", ex);
            if (!_isSmokeRun && !_isScreenshotRun)
            {
                MessageBox.Show(
                    $"SE2 Combat Director failed during startup:\n\n{ex.Message}",
                    "Startup Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }

            Shutdown(1);
        }
    }

    private async Task RunSmokeAndShutdownAsync(IServiceProvider serviceProvider, string? reportPath)
    {
        var exitCode = 1;
        try
        {
            exitCode = await AppSmokeRunner.RunAsync(serviceProvider, reportPath);
        }
        finally
        {
            Shutdown(exitCode);
        }
    }

    private async Task RunScreenshotCaptureAndShutdownAsync(IServiceProvider serviceProvider, string outputDirectory)
    {
        var exitCode = 1;
        try
        {
            exitCode = await AppSmokeRunner.CaptureScreenshotsAsync(serviceProvider, outputDirectory);
        }
        finally
        {
            Shutdown(exitCode);
        }
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var ex = e.ExceptionObject as Exception;
        _serviceProvider?.GetService<IAppLogger>()?.Error(
            "AppDomain",
            $"Unhandled domain exception (IsTerminating={e.IsTerminating}).",
            ex);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _serviceProvider?.GetService<IAppLogger>()?.Error("TaskScheduler", "Unobserved task exception.", e.Exception);
        e.SetObserved();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _serviceProvider?.GetService<IAppLogger>()?.Error("Dispatcher", "Unhandled UI dispatcher exception.", e.Exception);
        if (e.Exception is OutOfMemoryException or StackOverflowException)
        {
            e.Handled = false;
            return;
        }

        if (_isSmokeRun || _isScreenshotRun)
        {
            e.Handled = true;
            Shutdown(1);
            return;
        }

        e.Handled = true;
        if (!_exceptionThrottler.ShouldNotify(e.Exception))
        {
            return;
        }

        var errorDialog = _serviceProvider?.GetService<IErrorDialogService>() ?? NullErrorDialogService.Instance;
        errorDialog.ShowError(
            "UI Error",
            "An unexpected UI error occurred in SE2 Combat Director.",
            e.Exception.Message);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;

        var sp = Interlocked.Exchange(ref _serviceProvider, null);
        sp?.Dispose();

        if (_ownsSingleInstanceMutex && _singleInstanceMutex is not null)
        {
            try
            {
                _singleInstanceMutex.ReleaseMutex();
            }
            catch
            {
            }
        }

        _ownsSingleInstanceMutex = false;
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;

        if (!string.IsNullOrWhiteSpace(_smokeTempDir) && Directory.Exists(_smokeTempDir))
        {
            try
            {
                Directory.Delete(_smokeTempDir, recursive: true);
            }
            catch
            {
            }
        }

        base.OnExit(e);
    }

    private static void TryActivateExistingMainWindow()
    {
        try
        {
            var hwnd = FindWindowW(null, "SE2 Combat Director");
            if (hwnd != IntPtr.Zero)
            {
                ShowWindow(hwnd, 9); // SW_RESTORE
                SetForegroundWindow(hwnd);
            }
        }
        catch
        {
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
