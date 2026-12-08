using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.App.ViewModels;
using SE2CombatDirector.Core.Bridge;
using SE2CombatDirector.Core.DependencyInjection;
using SE2CombatDirector.Core.Storage;

namespace SE2CombatDirector.App;

/// <summary>
/// Composition root for the SE2 Combat Director WPF application.
/// </summary>
public partial class App : Application
{
    private readonly DispatcherExceptionThrottler _exceptionThrottler = new();
    private ServiceProvider? _serviceProvider;
    private bool _isSmokeRun;
    private string? _smokeTempDir;

    public static IServiceCollection ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddCombatDirectorCore();
        services.TryAddSingleton<IUiDispatcher, WpfUiDispatcher>();
        services.TryAddSingleton<IErrorDialogService, WpfErrorDialogService>();
        services.TryAddSingleton<IShellService, WpfShellService>();
        services.TryAddSingleton<IFileDialogService, WpfFileDialogService>();
        services.TryAddSingleton<IWindowAppearanceService, WpfWindowAppearanceService>();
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

        try
        {
            var services = new ServiceCollection();
            ConfigureServices(services);

            _isSmokeRun = e.Args.Length >= 1 && string.Equals(e.Args[0], "--smoke-test", StringComparison.OrdinalIgnoreCase);
            if (_isSmokeRun)
            {
                _smokeTempDir = Path.Combine(Path.GetTempPath(), "SE2CombatDirectorSmoke_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(_smokeTempDir);
                services.AddSingleton<IProfileStore>(sp => new ProfileStore(sp.GetRequiredService<TimeProvider>(), _smokeTempDir));
                services.AddSingleton<INemesisRosterStore>(_ => new NemesisRosterStore(_smokeTempDir));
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

            var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            mainWindow.Show();

            var mainVm = _serviceProvider.GetRequiredService<MainWindowViewModel>();
            _ = mainVm.InitializeAsync();
        }
        catch (Exception ex)
        {
            if (!_isSmokeRun)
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

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (e.Exception is OutOfMemoryException or StackOverflowException)
        {
            e.Handled = false;
            return;
        }

        if (_isSmokeRun)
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

        var sp = Interlocked.Exchange(ref _serviceProvider, null);
        sp?.Dispose();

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
}
