using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using SE2CombatDirector.App.ViewModels;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Core.Bridge;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// CLI-triggered (<c>--smoke-test [reportPath]</c>) live WPF verification runner.
/// Exercises MainWindow creation, all 6 tabs, preset switching, Chaos Roll, StatRow randomization,
/// P0-15 disabled state, Reset Back to Standard, and captures WPF DataBinding warnings/errors.
/// </summary>
internal static class AppSmokeRunner
{
    public static async Task<int> RunAsync(IServiceProvider services, string? reportPath)
    {
        ArgumentNullException.ThrowIfNull(services);

        var bindingErrors = new List<string>();
        var listener = new CollectingTraceListener(bindingErrors);
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);

        var report = new StringBuilder();
        var exitCode = 0;
        MainWindow? window = null;

        try
        {
            window = services.GetRequiredService<MainWindow>();
            var vm = services.GetRequiredService<MainWindowViewModel>();
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Show();

            await vm.InitializeAsync();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);

            report.AppendLine($"InitialTitle={vm.Title}");
            report.AppendLine($"InitialThreat={vm.ThreatScore}/100 ({vm.ThreatCodename})");
            report.AppendLine($"PresetsCount={vm.Presets.Count}");
            report.AppendLine($"FragSupported={vm.SmokeWeatherGrenades.IsNpcFragSubstituteSupported}");

            // Cycle through every section, flyouts, and Live Director drawer so every binding evaluates cleanly.
            vm.Bridge.IsConnectionSettingsExpanded = true;
            vm.IsSavePresetFlyoutOpen = true;
            vm.IsApplyTimerFlyoutOpen = true;
            vm.IsQuickGuideOpen = true;
            vm.IsLiveDrawerOpen = true;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);

            var maxSliderWidth = 0.0;
            for (var tabIndex = 0; tabIndex < vm.Sections.Count; tabIndex++)
            {
                vm.SelectedTabIndex = tabIndex;
                window.UpdateLayout();
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);

                foreach (var slider in FindVisualChildren<Slider>(window))
                {
                    if (slider.IsVisible && slider.ActualWidth > maxSliderWidth)
                    {
                        maxSliderWidth = slider.ActualWidth;
                    }
                }
            }

            vm.Bridge.IsConnectionSettingsExpanded = false;
            vm.IsSavePresetFlyoutOpen = false;
            vm.IsApplyTimerFlyoutOpen = false;
            vm.IsQuickGuideOpen = false;
            vm.IsLiveDrawerOpen = false;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);

            report.AppendLine($"MaxSliderWidth={maxSliderWidth:0.##}");

            // Exercise preset switching across distinct presets.
            foreach (var presetId in new[]
                     {
                         BuiltInCombatPresets.GhostReconOverwatchId,
                         BuiltInCombatPresets.ProtocolRamboId,
                         BuiltInCombatPresets.VerdureSiegeProtocolId,
                         BuiltInCombatPresets.CompleteChaosId,
                         BuiltInCombatPresets.SpecOpsNightInfiltrationId,
                         BuiltInCombatPresets.NemesisUprisingId
                     })
            {
                var preset = vm.Presets.FirstOrDefault(p => p.PresetId == presetId);
                if (preset is not null)
                {
                    vm.SelectedPreset = preset;
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
                    report.AppendLine($"Preset[{presetId}]={vm.ThreatScore}/100 ({vm.ThreatCodename})");
                }
            }

            // Exercise Chaos Roll, Randomize toggle, Apply Live (offline store), and Reset Back to Standard.
            await vm.ChaosRollCommand.ExecuteAsync(null);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            report.AppendLine($"AfterChaosRoll={vm.ActiveProfileSummaryText} Threat={vm.ThreatScore}/100");

            vm.Enemies.SightRangeMeters.IsRandomized = true;
            vm.Enemies.SightRangeMeters.Max = 320.0;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);

            await vm.ApplyLiveCommand.ExecuteAsync(null);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);

            await vm.ResetBackToStandardCommand.ExecuteAsync(null);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            report.AppendLine($"AfterReset={vm.ActiveProfileSummaryText} Threat={vm.ThreatScore}/100");

            report.AppendLine($"BindingErrors={bindingErrors.Count}");
            foreach (var err in bindingErrors)
            {
                report.AppendLine($"BINDING: {err}");
            }

            if (bindingErrors.Count > 0)
            {
                exitCode = 2;
            }
            else if (maxSliderWidth > 240.0)
            {
                report.AppendLine($"SLIDER_WIDTH_VIOLATION: MaxSliderWidth={maxSliderWidth:0.##} exceeded 240 DIP.");
                exitCode = 3;
            }
        }
        catch (Exception ex)
        {
            exitCode = 1;
            report.AppendLine($"EXCEPTION: {ex}");
        }
        finally
        {
            try
            {
                window?.Close();
            }
            catch
            {
            }

            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);

            if (!string.IsNullOrWhiteSpace(reportPath))
            {
                var dir = Path.GetDirectoryName(reportPath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                await File.WriteAllTextAsync(reportPath, report.ToString());
            }
        }

        return exitCode;
    }

    /// <summary>
    /// Renders clean high-resolution PNG screenshots of the WPF Control Panel for <c>README.md</c> and GitHub Releases (<c>R-05</c>).
    /// </summary>
    public static async Task<int> CaptureScreenshotsAsync(IServiceProvider services, string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(services);
        Directory.CreateDirectory(outputDirectory);

        MainWindow? window = null;
        try
        {
            window = services.GetRequiredService<MainWindow>();
            var vm = services.GetRequiredService<MainWindowViewModel>();
            window.Width = 1320;
            window.Height = 820;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Left = -2400;
            window.Top = 40;
            window.Show();

            await vm.InitializeAsync();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);

            // Shot 1: Hero — Verdure Siege Protocol + Enemies tab + Live Director Drawer open
            var siege = vm.Presets.FirstOrDefault(p => p.PresetId == BuiltInCombatPresets.VerdureSiegeProtocolId);
            if (siege is not null) vm.SelectedPreset = siege;
            vm.HasUnsavedEdits = false;
            vm.SelectedTabIndex = 0;
            vm.IsLiveDrawerOpen = true;
            ScrollPrimaryContentViewer(window, scrollToBottom: false);
            await SaveWindowPngAsync(window, Path.Combine(outputDirectory, "control-panel-hero.png"));

            // Shot 2: Player, Long-Range Sniper Rifle & Battle Loadout tab
            var ghost = vm.Presets.FirstOrDefault(p => p.PresetId == BuiltInCombatPresets.GhostReconOverwatchId);
            if (ghost is not null) vm.SelectedPreset = ghost;
            vm.PlayerAndLoadout.SniperRifleEnabled = true;
            vm.PlayerAndLoadout.AutoGrantStartingGear = true;
            vm.PlayerAndLoadout.IncludeRocketLauncher = true;
            vm.PlayerAndLoadout.RocketAmmoCount = 4;
            vm.PlayerAndLoadout.FragGrenadeCount = 3;
            vm.PlayerAndLoadout.FlashbangCount = 2;
            vm.HasUnsavedEdits = false;
            vm.SelectedTabIndex = 2;
            vm.IsLiveDrawerOpen = false;
            ScrollPrimaryContentViewer(window, scrollToBottom: true);
            await SaveWindowPngAsync(window, Path.Combine(outputDirectory, "player-loadout-tab.png"));

            // Shot 3: Smoke, Planet Weather Storms & Native 4.1.1 Grenades tab
            if (siege is not null) vm.SelectedPreset = siege;
            vm.SmokeWeatherGrenades.NativeKeenGrenadesDetected = true;
            vm.HasUnsavedEdits = false;
            vm.SelectedTabIndex = 4;
            vm.IsLiveDrawerOpen = false;
            ScrollPrimaryContentViewer(window, scrollToBottom: false);
            await SaveWindowPngAsync(window, Path.Combine(outputDirectory, "smoke-weather-tab.png"));

            // Shot 4: World Operations, Convoys, Bunkers & Reactor Meltdown tab
            var convoy = vm.Presets.FirstOrDefault(p => p.PresetId == BuiltInCombatPresets.PlanetaryConvoyOutpostWarId);
            if (convoy is not null) vm.SelectedPreset = convoy;
            vm.HasUnsavedEdits = false;
            vm.SelectedTabIndex = 6;
            vm.IsLiveDrawerOpen = false;
            ScrollPrimaryContentViewer(window, scrollToBottom: false);
            await SaveWindowPngAsync(window, Path.Combine(outputDirectory, "operations-tab.png"));

            // Shot 5: Allies, Talkative Valkyrie-1 Wingman, Nemesis Rivals & Radio Deck tab
            var nemesis = vm.Presets.FirstOrDefault(p => p.PresetId == BuiltInCombatPresets.NemesisUprisingId);
            if (nemesis is not null) vm.SelectedPreset = nemesis;
            vm.CampaignAndAllies.EnableTalkativeComms = true;
            vm.HasUnsavedEdits = false;
            vm.SelectedTabIndex = 7;
            vm.IsLiveDrawerOpen = false;
            ScrollPrimaryContentViewer(window, scrollToBottom: false);
            await SaveWindowPngAsync(window, Path.Combine(outputDirectory, "allies-campaign-tab.png"));

            return 0;
        }
        catch
        {
            return 1;
        }
        finally
        {
            try
            {
                window?.Close();
            }
            catch
            {
            }
        }
    }

    private static void ScrollPrimaryContentViewer(Window window, bool scrollToBottom)
    {
        window.UpdateLayout();
        var viewer = FindVisualChildren<ScrollViewer>(window)
            .OrderByDescending(sv => sv.ActualWidth * sv.ActualHeight)
            .FirstOrDefault();
        if (viewer is null)
        {
            return;
        }

        if (scrollToBottom)
        {
            viewer.ScrollToBottom();
        }
        else
        {
            viewer.ScrollToTop();
        }
    }

    private static async Task SaveWindowPngAsync(Window window, string pngPath)
    {
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Task.Delay(120);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);

        if (window.Content is not FrameworkElement root)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(root);
        var widthPx = Math.Max(1, (int)Math.Round(root.ActualWidth * dpi.DpiScaleX));
        var heightPx = Math.Max(1, (int)Math.Round(root.ActualHeight * dpi.DpiScaleY));

        var rtb = new RenderTargetBitmap(widthPx, heightPx, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        await using var fs = File.Create(pngPath);
        encoder.Save(fs);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (var nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }

    internal sealed class SmokeOfflineBridgeClient : ICombatBridgeClient
    {
        public CombatBridgeClientOptions CurrentOptions { get; private set; } = new();

        public bool HasExplicitBearerTokenOverride => !string.IsNullOrWhiteSpace(CurrentOptions.BearerToken);

        public void Configure(CombatBridgeClientOptions options) => CurrentOptions = options;

        public void SetLaunchSessionToken(string? bearerToken) { }

        public Task<BridgeCampaignStateResponse> GetCampaignStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeCampaignStateResponse { Ok = false, Error = "Smoke-test offline mode" });

        public Task<BridgeHealthCheckResult> ProbeHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeHealthCheckResult(
                IsReachable: false,
                GameReady: false,
                PluginVersion: null,
                Phase: null,
                AppDataPath: null,
                LogPath: null,
                StatusCode: null,
                ErrorMessage: "Smoke-test offline mode"));

        public Task<BridgeTelemetryResult> GetTelemetryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeTelemetryResult(false, null, null, "Smoke-test offline mode"));

        public Task<BridgeProfileStateResponse> GetActiveBridgeProfileAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeProfileStateResponse { Ok = false, Error = "Smoke-test offline mode" });

        public Task<BridgeOperationResponse> ApplyProfileAsync(
            CombatDirectorProfile profile,
            bool persistToDisk = true,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeOperationResponse { Ok = false, Error = "Smoke-test offline mode" });

        public Task<BridgeOperationResponse> ResetToVanillaAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeOperationResponse { Ok = false, Error = "Smoke-test offline mode" });

        public Task<BridgeActionResponse> InvokeActionAsync(
            string actionName,
            object? parameters = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeActionResponse { Ok = false, Action = actionName, Error = "Smoke-test offline mode" });

        public Task<BridgeActionResponse> RunSpikeProbeAsync(
            string testId,
            object? parameters = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeActionResponse { Ok = false, Action = testId, Error = "Smoke-test offline mode" });
    }

    private sealed class CollectingTraceListener(List<string> sink) : TraceListener
    {
        private string _pending = string.Empty;

        public override void Write(string? message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                _pending += message;
            }
        }

        public override void WriteLine(string? message)
        {
            var full = _pending + (message ?? string.Empty);
            _pending = string.Empty;
            if (!string.IsNullOrWhiteSpace(full))
            {
                sink.Add(full.Trim());
            }
        }
    }
}
