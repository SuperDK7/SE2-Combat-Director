using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using SE2CombatDirector.App;
using SE2CombatDirector.App.Controls;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.App.ViewModels;
using SE2CombatDirector.App.Views;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Core.Bridge;
using SE2CombatDirector.Core.Launch;
using SE2CombatDirector.Core.Storage;
using SE2CombatDirector.Tests.Infrastructure;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class WpfStaBindingTests : IDisposable
{
    private readonly string _tempDir;

    public WpfStaBindingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SE2CombatDirectorStaTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void ServiceCollection_ValidatesAndResolvesAllAppServicesAndViewModels()
    {
        var services = new ServiceCollection();
        App.App.ConfigureServices(services);
        services.AddSingleton<IProfileStore>(sp => new ProfileStore(sp.GetRequiredService<TimeProvider>(), _tempDir));
        services.AddSingleton<ICombatBridgeClient>(_ => new FakeLiveBridgeClient());
        services.AddSingleton<ISe2LauncherService>(_ => new FakeLauncherService());
        services.AddSingleton<IErrorDialogService>(NullErrorDialogService.Instance);
        services.AddSingleton<IShellService>(NullShellService.Instance);
        services.AddSingleton<IWindowAppearanceService>(NullWindowAppearanceService.Instance);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        var mainVm = provider.GetRequiredService<MainWindowViewModel>();
        var bridgeVm = provider.GetRequiredService<BridgeConnectionViewModel>();
        var sections = provider.GetServices<ISectionPageViewModel>().ToArray();

        Assert.Same(bridgeVm, mainVm.Bridge);
        Assert.Equal(8, sections.Length);
        Assert.Equal(8, mainVm.Sections.Count);
        for (var i = 0; i < sections.Length; i++)
        {
            Assert.Same(sections[i], mainVm.Sections[i]);
        }

        Assert.IsType<WpfShellService>(new WpfShellService());
        Assert.IsType<NullWindowAppearanceService>(provider.GetRequiredService<IWindowAppearanceService>());
        Assert.IsAssignableFrom<IFileDialogService>(provider.GetRequiredService<IFileDialogService>());
        Assert.IsAssignableFrom<ITacticalSpeechSynthesizer>(provider.GetRequiredService<ITacticalSpeechSynthesizer>());
        Assert.IsAssignableFrom<ITacticalAudioService>(provider.GetRequiredService<ITacticalAudioService>());
    }

    [Fact]
    public void AllEightTabViews_MountAndRenderWithZeroBindingErrors()
    {
        var chaos = BuiltInCombatPresets.CompleteChaos;

        var enemiesVm = new EnemiesTabViewModel();
        enemiesVm.LoadFrom(chaos.Npc);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new EnemiesTabView(), enemiesVm),
            nameof(EnemiesTabView));

        var squadsVm = new SquadsAndModesTabViewModel();
        squadsVm.LoadFrom(chaos.Modes, chaos.Safety);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new SquadsAndModesTabView(), squadsVm),
            nameof(SquadsAndModesTabView));

        var playerVm = new PlayerAndLoadoutTabViewModel();
        playerVm.LoadFrom(chaos.Player, chaos.SniperRifle);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new PlayerAndLoadoutTabView(), playerVm),
            nameof(PlayerAndLoadoutTabView));

        var lootVm = new LootTabViewModel();
        lootVm.LoadFrom(chaos.Loot);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new LootTabView(), lootVm, ctrl =>
            {
                lootVm.AlsoDropFloatingItems = true;
                lootVm.FloatingAutoPickupRadiusMeters = 5.0;
            }),
            nameof(LootTabView));

        var smokeVm = new SmokeWeatherGrenadesTabViewModel();
        smokeVm.LoadFrom(chaos.SmokeAndWeather, chaos.Grenades);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new SmokeWeatherGrenadesTabView(), smokeVm),
            nameof(SmokeWeatherGrenadesTabView));

        var bossVm = new BossTabViewModel();
        bossVm.LoadFrom(BuiltInCombatPresets.ProtocolRambo.Modes.Boss);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new BossTabView(), bossVm),
            nameof(BossTabView));

        var opsVm = new OperationsTabViewModel();
        opsVm.LoadFrom(BuiltInCombatPresets.PlanetaryConvoyOutpostWar.Operations);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new OperationsTabView(), opsVm),
            nameof(OperationsTabView));

        var campaignVm = new CampaignAndAlliesTabViewModel(tacticalAudioService: NullTacticalAudioService.Instance);
        campaignVm.LoadFrom(
            BuiltInCombatPresets.NemesisUprising.Operations,
            BuiltInCombatPresets.NemesisUprising.Campaign,
            BuiltInCombatPresets.NemesisUprising.Audio);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new CampaignAndAlliesTabView(), campaignVm),
            nameof(CampaignAndAlliesTabView));
    }

    [Fact]
    public void StatRowControl_TogglesRandomizeAndSupportsD7UncappedInputWithoutSliderCoercion()
    {
        var statVm = new StatSettingViewModel(
            "Sight Range",
            "m",
            "D7 uncapped NPC sight range",
            StatSetting.Fixed(60.0),
            sliderMin: 10.0,
            sliderMax: 400.0,
            tickStep: 5.0,
            hardMin: 0.0,
            hardMax: null,
            isInteger: false,
            decimalPlaces: 0);

        var errors = WpfStaBindingHarness.MountControlAndCaptureBindingErrors(
            () => new StatRowControl(),
            statVm,
            ctrl =>
            {
                var row = Assert.IsType<StatRowControl>(ctrl);
                var fixedTextBox = Assert.IsType<TextBox>(row.FindName("FixedValueTextBox"));
                var randomToggle = Assert.IsType<ToggleButton>(row.FindName("RandomizeToggleButton"));

                // Type a value above default sliderMax (400) -> Slider must expand and NOT coerce back down (D7).
                fixedTextBox.Text = "850";
                fixedTextBox.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
                WpfStaBindingHarness.FlushDispatcher();

                Assert.Equal(850.0, statVm.Value);
                Assert.True(statVm.EffectiveSliderMax >= 850.0);
                var sliders = FindVisualChildren<Slider>(row).ToArray();
                Assert.Equal(3, sliders.Length);
                Assert.Equal(850.0, sliders[0].Value);
                Assert.True(sliders[0].Maximum >= 850.0);
                Assert.True(sliders[0].ActualWidth <= 240.0, $"Expected slider width <= 240 DIP, got {sliders[0].ActualWidth:0.##}");

                // Invalid text triggers INotifyDataErrorInfo validation without corrupting numeric Value.
                fixedTextBox.Text = "invalid-number";
                fixedTextBox.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
                WpfStaBindingHarness.FlushDispatcher();
                Assert.True(System.Windows.Controls.Validation.GetHasError(fixedTextBox));
                Assert.True(statVm.HasErrors);
                Assert.Equal(850.0, statVm.Value);

                // Restore valid value and toggle Randomize ON -> Min/Max TextBoxes work cleanly.
                fixedTextBox.Text = "250";
                fixedTextBox.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
                Assert.False(statVm.HasErrors);

                randomToggle.IsChecked = true;
                WpfStaBindingHarness.FlushDispatcher();
                Assert.True(statVm.IsRandomized);

                var minBox = Assert.IsType<TextBox>(row.FindName("MinValueTextBox"));
                var maxBox = Assert.IsType<TextBox>(row.FindName("MaxValueTextBox"));
                minBox.Text = "120";
                minBox.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
                maxBox.Text = "520";
                maxBox.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
                WpfStaBindingHarness.FlushDispatcher();

                Assert.Equal(120.0, statVm.Min);
                Assert.Equal(520.0, statVm.Max);
                Assert.True(statVm.EffectiveSliderMax >= 520.0);
            });

        WpfStaBindingHarness.AssertNoBindingErrors(errors, nameof(StatRowControl));
    }

    [Fact]
    public void SmokeWeatherGrenadesTabView_DisablesNpcFragSubstituteWithP015ReasonTooltip()
    {
        var vm = new SmokeWeatherGrenadesTabViewModel();
        var errors = WpfStaBindingHarness.MountControlAndCaptureBindingErrors(
            () => new SmokeWeatherGrenadesTabView(),
            vm,
            ctrl =>
            {
                var view = Assert.IsType<SmokeWeatherGrenadesTabView>(ctrl);
                var fragCheckBox = Assert.IsType<CheckBox>(view.FindName("FragSubstituteCheckBox"));
                Assert.False(fragCheckBox.IsEnabled);
                Assert.False(fragCheckBox.IsChecked ?? true);
                Assert.True(ToolTipService.GetShowOnDisabled(fragCheckBox));
                Assert.Equal(BridgeProtocolConstants.NpcFragSubstituteDisabledReason, fragCheckBox.ToolTip);

                var disableGrenadeVoxelBox = Assert.IsType<CheckBox>(view.FindName("DisableGrenadeVoxelDamageCheckBox"));
                var disableRocketVoxelBox = Assert.IsType<CheckBox>(view.FindName("DisableVoxelCraterDamageCheckBox"));
                Assert.True(disableGrenadeVoxelBox.IsChecked ?? false);
                Assert.False(disableRocketVoxelBox.IsChecked ?? true);
                Assert.False(vm.CanEditGrenadeVoxelHardness);
                Assert.True(vm.CanEditRocketVoxelHardness);

                disableGrenadeVoxelBox.IsChecked = false;
                WpfStaBindingHarness.FlushDispatcher();
                Assert.True(vm.CanEditGrenadeVoxelHardness);

                disableRocketVoxelBox.IsChecked = true;
                WpfStaBindingHarness.FlushDispatcher();
                Assert.False(vm.CanEditGrenadeVoxelHardness);
                Assert.False(vm.CanEditRocketVoxelHardness);

                foreach (var slider in FindVisualChildren<Slider>(view))
                {
                    Assert.True(slider.ActualWidth <= 240.0, $"Expected slider width <= 240 DIP, got {slider.ActualWidth:0.##}");
                }
            });

        WpfStaBindingHarness.AssertNoBindingErrors(errors, "P0-15 Frag Substitute Disabled Control");
    }

    [Fact]
    public void AllNew411Controls_BindAndRoundTripCleanlyWithZeroErrors()
    {
        var enemiesVm = new EnemiesTabViewModel
        {
            ScaleBackpackWeakSpotWithNpcHealth = false
        };
        enemiesVm.JetpackRatioPercent.Value = 45.0;
        enemiesVm.JetpackThrustMultiplier.Value = 1.6;
        enemiesVm.BackpackWeakSpotHealthMultiplier.Value = 2.5;
        var builtNpc = enemiesVm.BuildSettings();
        Assert.Equal(45.0, builtNpc.JetpackRatioPercent.Value);
        Assert.Equal(1.6, builtNpc.JetpackThrustMultiplier.Value);
        Assert.Equal(2.5, builtNpc.BackpackWeakSpotHealthMultiplier.Value);
        Assert.False(builtNpc.ScaleBackpackWeakSpotWithNpcHealth);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new EnemiesTabView(), enemiesVm),
            "4.1.1 EnemiesTabView");

        var squadsVm = new SquadsAndModesTabViewModel
        {
            ParatroopersEnabled = true,
            UseJetpackAirborneTroopers = true,
            JetpackTrooperSharePercent = 80.0
        };
        var builtModes = squadsVm.BuildModesSettings(new BossSettings());
        Assert.True(builtModes.Paratroopers.UseJetpackAirborneTroopers);
        Assert.Equal(80.0, builtModes.Paratroopers.JetpackTrooperSharePercent);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new SquadsAndModesTabView(), squadsVm),
            "4.1.1 SquadsAndModesTabView");

        var bossVm = new BossTabViewModel
        {
            EnableJetpackBoss = true,
            JetpackEscortSharePercent = 75.0,
            ScaleBossBackpackWeakSpot = false,
            DisableBackpackInstantMalfunction = false
        };
        var builtBoss = bossVm.BuildSettings();
        Assert.True(builtBoss.EnableJetpackBoss);
        Assert.Equal(75.0, builtBoss.JetpackEscortSharePercent);
        Assert.False(builtBoss.ScaleBossBackpackWeakSpot);
        Assert.False(builtBoss.DisableBackpackInstantMalfunction);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new BossTabView(), bossVm),
            "4.1.1 BossTabView");

        var lootVm = new LootTabViewModel
        {
            EnableGrenadeLootDrops = true,
            FragGrenadeLootMaxStack = 3,
            FlashbangLootMaxStack = 2,
            EnableBlockSchematicRewards = true,
            BlockSchematicRewardChancePercent = 55.0
        };
        var builtLoot = lootVm.BuildSettings();
        Assert.True(builtLoot.EnableGrenadeLootDrops);
        Assert.Equal(3, builtLoot.FragGrenadeLootMaxStack);
        Assert.Equal(2, builtLoot.FlashbangLootMaxStack);
        Assert.True(builtLoot.EnableBlockSchematicRewards);
        Assert.Equal(55.0, builtLoot.BlockSchematicRewardChancePercent);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new LootTabView(), lootVm),
            "4.1.1 LootTabView");

        var smokeVm = new SmokeWeatherGrenadesTabViewModel
        {
            EnableNpcGrenades = true,
            EnableNpcNativeFlashbangs = true,
            NpcNativeFlashbangSharePercent = 40.0,
            StripVanillaNpcGrenadesWhenDisabled = false,
            DisableJetpackExplosionVoxelDamage = true
        };
        var builtGrenades = smokeVm.BuildGrenadeSettings();
        Assert.True(builtGrenades.EnableNpcNativeFlashbangs);
        Assert.Equal(40.0, builtGrenades.NpcNativeFlashbangSharePercent);
        Assert.False(builtGrenades.StripVanillaNpcGrenadesWhenDisabled);
        Assert.True(builtGrenades.DisableJetpackExplosionVoxelDamage);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new SmokeWeatherGrenadesTabView(), smokeVm),
            "4.1.1 SmokeWeatherGrenadesTabView");

        var campaignVm = new CampaignAndAlliesTabViewModel(tacticalAudioService: NullTacticalAudioService.Instance)
        {
            AllowJetpackNemesis = false,
            UseNativeJetpackRoofFlankers = false,
            EnableTacticalSuitNightVision = true
        };
        Assert.False(campaignVm.BuildCampaignSettings().Nemesis.AllowJetpackNemesis);
        Assert.False(campaignVm.BuildBaseEscalationSettings().UseNativeJetpackRoofFlankers);
        Assert.True(campaignVm.BuildNightStealthSettings().EnableTacticalSuitNightVision);
        WpfStaBindingHarness.AssertNoBindingErrors(
            WpfStaBindingHarness.MountControlAndCaptureBindingErrors(() => new CampaignAndAlliesTabView(), campaignVm),
            "4.1.1 CampaignAndAlliesTabView");
    }

    [Fact]
    public void MainWindow_CyclesTabsPresetsActionsAndTelemetryWithZeroBindingErrors()
    {
        var bridgeStub = new FakeLiveBridgeClient();
        using var mainVm = CreateMainViewModel(bridgeStub);

        var errors = WpfStaBindingHarness.MountWindowAndCaptureBindingErrors(
            () => new MainWindow(mainVm, NullWindowAppearanceService.Instance),
            window =>
            {
                WpfStaBindingHarness.WaitWithDispatcherPump(mainVm.InitializeAsync());
                WpfStaBindingHarness.FlushDispatcher();

                Assert.True(mainVm.Bridge.IsConnected);
                Assert.True(mainVm.Bridge.IsInWorld);
                Assert.True(mainVm.IsLiveDrawerOpen);
                Assert.Equal(9, mainVm.Bridge.HostilesAlive);
                Assert.Equal(3, mainVm.Bridge.BoatmenAlive);
                Assert.Equal(2, mainVm.Bridge.JetpackHostilesAlive);
                Assert.True(mainVm.Bridge.IsNightVisionActive);
                Assert.Equal("NV ON", mainVm.Bridge.NightVisionStatusText);
                Assert.Equal(4, mainVm.Bridge.CurrentWaveNumber);
                Assert.Equal(1, mainVm.Bridge.ActiveSupplyDrops);
                Assert.Equal(2, mainVm.Bridge.DetectedPlayerAntennas);
                Assert.Contains("650 blk", mainVm.Bridge.NearestGridSummaryText, StringComparison.Ordinal);
                Assert.True(mainVm.SmokeWeatherGrenades.NativeKeenGrenadesDetected);
                Assert.True(mainVm.Bridge.HasActiveNpcs);

                var navList = Assert.IsType<ListBox>(window.FindName("SectionNavList"));
                for (var i = 0; i < mainVm.Sections.Count; i++)
                {
                    mainVm.SelectedTabIndex = i;
                    window.UpdateLayout();
                    WpfStaBindingHarness.FlushDispatcher();
                    Assert.Equal(i, navList.SelectedIndex);
                    Assert.Same(mainVm.Sections[i], mainVm.SelectedSection);
                }

                // Cycle all 12 built-in presets to ensure every profile binds cleanly.
                foreach (var builtIn in BuiltInCombatPresets.All)
                {
                    mainVm.SelectedPreset = mainVm.Presets.First(p => p.PresetId == builtIn.PresetId);
                    window.UpdateLayout();
                    WpfStaBindingHarness.FlushDispatcher();
                }

                // Exercise Save Preset flyout, Apply Timer flyout, and Connection Settings popover
                mainVm.IsSavePresetFlyoutOpen = true;
                mainVm.IsApplyTimerFlyoutOpen = true;
                mainVm.Bridge.IsConnectionSettingsExpanded = true;
                window.UpdateLayout();
                WpfStaBindingHarness.FlushDispatcher();

                var savePopup = Assert.IsType<Popup>(window.FindName("SavePresetPopup"));
                var timerPopup = Assert.IsType<Popup>(window.FindName("ApplyTimerPopup"));
                var connPopup = Assert.IsType<Popup>(window.FindName("ConnectionSettingsPopup"));
                Assert.True(savePopup.IsOpen);
                Assert.True(timerPopup.IsOpen);
                Assert.True(connPopup.IsOpen);

                mainVm.IsSavePresetFlyoutOpen = false;
                mainVm.IsApplyTimerFlyoutOpen = false;
                mainVm.Bridge.IsConnectionSettingsExpanded = false;
                window.UpdateLayout();
                WpfStaBindingHarness.FlushDispatcher();

                mainVm.SelectedPreset = mainVm.Presets.First(p => p.PresetId == BuiltInCombatPresets.ProtocolRamboId);
                window.UpdateLayout();
                WpfStaBindingHarness.FlushDispatcher();
                Assert.Equal(100, mainVm.ThreatScore);
                Assert.Equal("OMEGA THREAT: PROTOCOL RAMBO", mainVm.ThreatCodename);

                WpfStaBindingHarness.WaitWithDispatcherPump(mainVm.ChaosRollCommand.ExecuteAsync(null));
                mainVm.IsApplyCountdownEnabled = false;
                WpfStaBindingHarness.WaitWithDispatcherPump(mainVm.ApplyLiveCommand.ExecuteAsync(null));
                WpfStaBindingHarness.WaitWithDispatcherPump(mainVm.Bridge.SpawnWaveNowCommand.ExecuteAsync(null));
                WpfStaBindingHarness.WaitWithDispatcherPump(mainVm.Bridge.SpawnSupplyDropNowCommand.ExecuteAsync(null));
                WpfStaBindingHarness.WaitWithDispatcherPump(mainVm.Bridge.TriggerGrenadeExplosionCommand.ExecuteAsync(null));
                WpfStaBindingHarness.WaitWithDispatcherPump(mainVm.Bridge.ToggleNightVisionCommand.ExecuteAsync(null));
                WpfStaBindingHarness.WaitWithDispatcherPump(mainVm.ResetBackToStandardCommand.ExecuteAsync(null));
                WpfStaBindingHarness.FlushDispatcher();

                Assert.Equal(8, mainVm.ThreatScore);
                Assert.Equal("Sector Cadets", mainVm.ThreatCodename);
                Assert.Contains("spawn-wave", bridgeStub.InvokedActions);
                Assert.Contains(BridgeProtocolConstants.Actions.SpawnSupplyDrop, bridgeStub.InvokedActions);
                Assert.Contains(BridgeProtocolConstants.Actions.TriggerGrenadeExplosion, bridgeStub.InvokedActions);
                Assert.Contains(BridgeProtocolConstants.Actions.ToggleNightVision, bridgeStub.InvokedActions);
                Assert.True(bridgeStub.ResetCalled);
            });

        WpfStaBindingHarness.AssertNoBindingErrors(errors, nameof(MainWindow));
    }

    [Theory]
    [InlineData(1920.0, 1040.0, 1.0)]
    [InlineData(1280.0, 672.0, 1.5)]
    [InlineData(1097.0, 617.0, 1.75)]
    [InlineData(2560.0, 1400.0, 1.0)]
    public void AllViews_ConstrainSliderWidthsAndFitHighDpiWorkAreas(double workWidthDip, double workHeightDip, double dpiScale)
    {
        var workArea = new Rect(0, 0, workWidthDip, workHeightDip);
        var clamped = WpfWindowAppearanceService.ClampBoundsToWorkArea(workArea, saved: null, minWidth: 860, minHeight: 540);

        Assert.True(clamped.Width <= workWidthDip, $"Clamped width {clamped.Width} exceeded work area {workWidthDip} at {dpiScale:0.##}x DPI.");
        Assert.True(clamped.Height <= workHeightDip, $"Clamped height {clamped.Height} exceeded work area {workHeightDip} at {dpiScale:0.##}x DPI.");
        Assert.True(clamped.Width >= 860.0);
        Assert.True(clamped.Height >= 540.0);

        var bridgeStub = new FakeLiveBridgeClient();
        using var mainVm = CreateMainViewModel(bridgeStub);
        mainVm.IsLiveDrawerOpen = false;

        var errors = WpfStaBindingHarness.MountWindowAndCaptureBindingErrors(
            () =>
            {
                var win = new MainWindow(mainVm, NullWindowAppearanceService.Instance)
                {
                    Width = clamped.Width,
                    Height = clamped.Height
                };
                return win;
            },
            window =>
            {
                var totalSlidersChecked = 0;

                for (var i = 0; i < mainVm.Sections.Count; i++)
                {
                    mainVm.SelectedTabIndex = i;
                    window.UpdateLayout();
                    WpfStaBindingHarness.FlushDispatcher();

                    // Win32 WM_GETMINMAXINFO clamps top-level windows to the monitor resolution (e.g. 1024x768 on headless CI VMs),
                    // so evaluate responsive column expectations against the actual laid-out window width.
                    var effectiveWindowWidth = window.ActualWidth > 0 ? window.ActualWidth : clamped.Width;
                    var expectedColumns = (effectiveWindowWidth - 220.0 - 40.0) >= 880.0 ? 2 : 1;

                    var panels = FindVisualChildren<ResponsiveTwoColumnPanel>(window).ToArray();
                    Assert.NotEmpty(panels);
                    foreach (var panel in panels)
                    {
                        var panelExpected = panel.ActualWidth >= panel.TwoColumnMinWidth ? 2 : 1;
                        Assert.Equal(panelExpected, panel.ActiveColumnCount);
                    }

                    if (effectiveWindowWidth >= 1200.0)
                    {
                        Assert.Equal(expectedColumns, panels[0].ActiveColumnCount);
                    }
                    else if (effectiveWindowWidth <= 1050.0)
                    {
                        Assert.Equal(1, panels[0].ActiveColumnCount);
                    }

                    foreach (var slider in FindVisualChildren<Slider>(window))
                    {
                        if (!slider.IsVisible)
                        {
                            continue;
                        }

                        totalSlidersChecked++;
                        Assert.True(
                            slider.ActualWidth <= 240.0,
                            $"Slider in section '{mainVm.Sections[i].NavigationTitle}' stretched to {slider.ActualWidth:0.##} DIP (> 240) at {workWidthDip}x{workHeightDip} ({dpiScale:0.##}x DPI).");
                    }
                }

                Assert.True(totalSlidersChecked >= 35, $"Expected to verify all visible sliders across 8 sections, checked {totalSlidersChecked}.");
            });

        WpfStaBindingHarness.AssertNoBindingErrors(errors, $"HiDPI {workWidthDip}x{workHeightDip}@{dpiScale:0.##}x");
    }

    [Fact]
    public void MainWindow_EnablingSniperRifleAndApplyingLiveWithAsyncBridgeAndCountdown_DoesNotThrowCrossThreadException()
    {
        var asyncBridge = new FakeLiveBridgeClient(asyncDelayMs: 15);
        MainWindowViewModel? capturedVm = null;
        WpfTacticalAudioService? audioService = null;

        try
        {
            var errors = WpfStaBindingHarness.MountWindowAndCaptureBindingErrors(
                () =>
                {
                    audioService = new WpfTacticalAudioService(NullTacticalSpeechSynthesizer.Instance);
                    capturedVm = CreateMainViewModel(asyncBridge, audioService);
                    return new MainWindow(capturedVm, NullWindowAppearanceService.Instance);
                },
                window =>
                {
                    var mainVm = capturedVm!;
                    WpfStaBindingHarness.WaitWithDispatcherPump(mainVm.InitializeAsync());
                    WpfStaBindingHarness.FlushDispatcher();

                    Assert.True(mainVm.Bridge.IsConnected);

                    // Navigate to Player & Loadout tab and enable Long-Range Sniper Rifle.
                    mainVm.SelectedTabIndex = 2;
                    window.UpdateLayout();
                    WpfStaBindingHarness.FlushDispatcher();

                    mainVm.PlayerAndLoadout.SniperRifleEnabled = true;
                    WpfStaBindingHarness.FlushDispatcher();
                    Assert.True(mainVm.HasUnsavedEdits);

                    // 1. Immediate apply (countdown disabled) while bridge responds asynchronously off-STA.
                    mainVm.IsApplyCountdownEnabled = false;
                    WpfStaBindingHarness.WaitWithDispatcherPump(mainVm.ApplyLiveCommand.ExecuteAsync(null));
                    WpfStaBindingHarness.FlushDispatcher();
                    Assert.False(mainVm.HasUnsavedEdits);
                    Assert.Single(asyncBridge.AppliedProfiles);
                    Assert.True(asyncBridge.AppliedProfiles[0].SniperRifle.Enabled);

                    // 2. Countdown-enabled apply interrupted by ApplyImmediatelyCommand ("Now") mid-countdown.
                    mainVm.IsApplyCountdownEnabled = true;
                    mainVm.ApplyCountdownSeconds = 2;
                    var applyTask = mainVm.ApplyLiveCommand.ExecuteAsync(null);
                    WpfStaBindingHarness.WaitWithDispatcherPump(Task.Delay(50));
                    WpfStaBindingHarness.WaitWithDispatcherPump(mainVm.ApplyImmediatelyCommand.ExecuteAsync(null));
                    WpfStaBindingHarness.WaitWithDispatcherPump(applyTask);
                    WpfStaBindingHarness.FlushDispatcher();
                    Assert.Equal(2, asyncBridge.AppliedProfiles.Count);

                    // 3. Chaos Roll, Reset Back to Standard, and cancelled ProbeHealth while async.
                    WpfStaBindingHarness.WaitWithDispatcherPump(mainVm.ChaosRollCommand.ExecuteAsync(null));
                    WpfStaBindingHarness.WaitWithDispatcherPump(mainVm.ResetBackToStandardCommand.ExecuteAsync(null));

                    mainVm.Bridge.ProbeHealthCommand.Execute(null);
                    mainVm.Bridge.ProbeHealthCommand.Cancel();
                    WpfStaBindingHarness.WaitWithDispatcherPump(Task.Delay(40));
                    WpfStaBindingHarness.FlushDispatcher();
                });

            WpfStaBindingHarness.AssertNoBindingErrors(errors, "AsyncSniperRifleApplyLive");
        }
        finally
        {
            capturedVm?.Dispose();
            audioService?.Dispose();
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private MainWindowViewModel CreateMainViewModel(
        ICombatBridgeClient bridgeClient,
        ITacticalAudioService? tacticalAudioService = null)
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var rosterStore = new NemesisRosterStore(_tempDir);
        var uiDispatcher = new WpfUiDispatcher();
        var audio = tacticalAudioService ?? NullTacticalAudioService.Instance;
        var bridgeVm = new BridgeConnectionViewModel(
            bridgeClient,
            new FakeLauncherService(),
            uiDispatcher,
            NullErrorDialogService.Instance,
            NullShellService.Instance,
            tacticalAudioService: audio);

        return new MainWindowViewModel(
            bridgeClient,
            store,
            uiDispatcher,
            NullErrorDialogService.Instance,
            bridgeVm,
            new EnemiesTabViewModel(),
            new SquadsAndModesTabViewModel(),
            new PlayerAndLoadoutTabViewModel(),
            new LootTabViewModel(bridgeVm),
            new SmokeWeatherGrenadesTabViewModel(bridgeVm),
            new BossTabViewModel(),
            operations: new OperationsTabViewModel(bridgeVm),
            campaignAndAllies: new CampaignAndAlliesTabViewModel(
                bridgeVm,
                rosterStore,
                audio,
                NullShellService.Instance,
                bridgeClient,
                uiDispatcher));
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

    private sealed class FakeLiveBridgeClient(int asyncDelayMs = 0) : ICombatBridgeClient
    {
        public List<string> InvokedActions { get; } = [];
        public List<CombatDirectorProfile> AppliedProfiles { get; } = [];
        public bool ResetCalled { get; private set; }
        public CombatBridgeClientOptions CurrentOptions { get; private set; } = new();
        public bool HasExplicitBearerTokenOverride => !string.IsNullOrWhiteSpace(CurrentOptions.BearerToken);

        public void Configure(CombatBridgeClientOptions options) => CurrentOptions = options;
        public void SetLaunchSessionToken(string? bearerToken) { }
        public Task<BridgeCampaignStateResponse> GetCampaignStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeCampaignStateResponse { Ok = true });

        private async Task YieldIfAsyncAsync(CancellationToken cancellationToken)
        {
            if (asyncDelayMs > 0)
            {
                await Task.Delay(asyncDelayMs, cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task<BridgeHealthCheckResult> ProbeHealthAsync(CancellationToken cancellationToken = default)
        {
            await YieldIfAsyncAsync(cancellationToken).ConfigureAwait(false);
            return new BridgeHealthCheckResult(
                IsReachable: true,
                GameReady: true,
                PluginVersion: "0.3.0-phase3",
                Phase: "Phase3Directors",
                AppDataPath: @"C:\Temp\SE2",
                LogPath: @"C:\Temp\bridge.log",
                StatusCode: 200,
                Capabilities: new BridgeCapabilitiesDto
                {
                    ProfileSync = true,
                    Telemetry = true,
                    Actions = true,
                    NativeKeenGrenadesDetected = true,
                    NpcFragSubstituteSupported = false
                });
        }

        public async Task<BridgeTelemetryResult> GetTelemetryAsync(CancellationToken cancellationToken = default)
        {
            await YieldIfAsyncAsync(cancellationToken).ConfigureAwait(false);
            return new BridgeTelemetryResult(
                Succeeded: true,
                Snapshot: new CombatTelemetrySnapshot
                {
                    Ok = true,
                    InWorld = true,
                    HasClientSession = true,
                    HasServerSession = true,
                    HasDefinitionManager = true,
                    TrackedPluginNpcs = 7,
                    HostilesAlive = 9,
                    BoatmenAlive = 3,
                    JetpackHostilesAlive = 2,
                    IsNightVisionActive = true,
                    CurrentWaveNumber = 4,
                    NextWaveCountdownSeconds = 95.0,
                    ResolvedBaseName = "The Barn",
                    NearestGridBlockCount = 650,
                    NearestGridMultiplier = 1.75,
                    ActiveSmokeEffects = 2,
                    ActiveParatroopers = 1,
                    ActiveSupplyDrops = 1,
                    DetectedPlayerAntennas = 2,
                    IsNighttime = true,
                    SolarElevationDot = -0.25,
                    BaseThreatTierMultiplier = 1.85,
                    BasePowerBlocksCount = 8,
                    BaseActiveTurretsCount = 4,
                    ActiveObjectivesCount = 2,
                    ActiveObjectiveSummary = "Ambush Convoy (1.8 km) · Bunker #1",
                    ActiveWingmenCount = 1,
                    WingmanStatusText = "Valkyrie-1 [Follow]",
                    ActiveNemesisName = "Vorgath the Ironclad [Rank II]",
                    RequisitionPoints = 75,
                    EvacuationCountdownSeconds = 510.0,
                    InCombatMusicState = "Combat",
                    MutatedFieldsSnapshotted = 18,
                    Services = new BridgeServicesStatusDto
                    {
                        NpcSpawner = true,
                        Perception = true,
                        Ownership = true,
                        NativeGrenadesDetected = true
                    },
                    CurrentDefs = new CurrentDefinitionsTelemetryDto
                    {
                        VisionMaxDistance = 200.0,
                        RifleProjectileRange = 250.0,
                        RenegadePreferredHitChance = 0.052
                    },
                    ActiveNpcs =
                    [
                        new ActiveNpcTelemetryDto
                        {
                            ControllerEntityId = "1001",
                            IsHostileNpc = true,
                            IsAlive = true,
                            VirtualHealth = 320,
                            VirtualMaxHealth = 400,
                            DistanceMeters = 84.5,
                            Alertness = "Combat"
                        },
                        new ActiveNpcTelemetryDto
                        {
                            ControllerEntityId = "1002",
                            IsHostileNpc = true,
                            IsAlive = true,
                            Health = 100,
                            MaxHealth = 100,
                            DistanceMeters = 142.0,
                            Alertness = "Alerted"
                        }
                    ]
                },
                StatusCode: 200);
        }

        public Task<BridgeProfileStateResponse> GetActiveBridgeProfileAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeProfileStateResponse { Ok = true, Profile = BuiltInCombatPresets.VanillaStandard });

        public async Task<BridgeOperationResponse> ApplyProfileAsync(
            CombatDirectorProfile profile,
            bool persistToDisk = true,
            CancellationToken cancellationToken = default)
        {
            await YieldIfAsyncAsync(cancellationToken).ConfigureAwait(false);
            AppliedProfiles.Add(profile);
            return new BridgeOperationResponse { Ok = true, Message = $"Applied '{profile.ProfileName}'.", MutatedFieldsSnapshotted = 18 };
        }

        public async Task<BridgeOperationResponse> ResetToVanillaAsync(CancellationToken cancellationToken = default)
        {
            await YieldIfAsyncAsync(cancellationToken).ConfigureAwait(false);
            ResetCalled = true;
            return new BridgeOperationResponse { Ok = true, RestoredFields = 18, DespawnedNpcs = 7 };
        }

        public async Task<BridgeActionResponse> InvokeActionAsync(
            string actionName,
            object? parameters = null,
            CancellationToken cancellationToken = default)
        {
            await YieldIfAsyncAsync(cancellationToken).ConfigureAwait(false);
            InvokedActions.Add(actionName);
            return new BridgeActionResponse { Ok = true, Action = actionName, Message = $"Executed {actionName}." };
        }

        public Task<BridgeActionResponse> RunSpikeProbeAsync(
            string testId,
            object? parameters = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeActionResponse { Ok = true, Action = testId });
    }

    private sealed class FakeLauncherService : ISe2LauncherService
    {
        public string? TryResolveSe2ExecutablePath(string? installDirOverride = null) => @"C:\Fake\SpaceEngineers2.exe";
        public string? TryResolvePluginDllPath(string? pluginDllPathOverride = null, string buildConfiguration = "Release") => @"C:\Fake\SE2CombatDirectorBridge.dll";
        public Task<Se2LaunchResult> LaunchAsync(Se2LaunchRequest? request = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Se2LaunchResult(true, 58422, "TOKEN123", @"C:\Fake\SpaceEngineers2.exe", @"C:\Fake\SE2CombatDirectorBridge.dll", "Launched"));
    }
}
