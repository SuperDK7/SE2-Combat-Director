using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SE2CombatDirector.App;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.App.ViewModels;
using SE2CombatDirector.App.Views;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Audio;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Contracts.Serialization;
using SE2CombatDirector.Contracts.Validation;
using SE2CombatDirector.Core.Bridge;
using SE2CombatDirector.Core.Launch;
using SE2CombatDirector.Core.Storage;
using SE2CombatDirector.Tests.Infrastructure;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class ReleaseAndWarDemoTests : IDisposable
{
    private readonly string _tempDir;

    public ReleaseAndWarDemoTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SE2CombatDirector_ReleaseTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void VanillaStandard_AndDefaultProfile_Are100PercentVanillaInert()
    {
        foreach (var profile in new[] { new CombatDirectorProfile(), BuiltInCombatPresets.VanillaStandard })
        {
            Assert.Equal(LootPresetMode.Vanilla, profile.Loot.PresetMode);
            Assert.False(profile.Loot.EnableBoatmanRicherLoot);
            Assert.False(profile.Loot.EnableGrenadeLootDrops);
            Assert.False(profile.Loot.EnableBlockSchematicRewards);

            Assert.False(profile.Grenades.EnableNpcGrenades);
            Assert.False(profile.Grenades.DisableGrenadeVoxelDamage);
            Assert.Equal(6, profile.Grenades.GrenadeMaxVoxelHardness);
            Assert.False(profile.Grenades.DisableJetpackExplosionVoxelDamage);

            Assert.False(profile.Operations.GridCapture.EnableOffensiveGridCapture);
            Assert.False(profile.Operations.BaseEscalation.Enabled);
            Assert.Equal(DeadNpcCleanupMode.Off, profile.Safety.DeadNpcCleanup);
            Assert.False(profile.Campaign.Wingman.Enabled);
            Assert.False(profile.Campaign.Wingman.EnableTalkativeComms);
            Assert.Equal(CombatMusicMode.VanillaDefault, profile.Audio.MusicMode);
        }
    }

    [Fact]
    public async Task Stores_RecoverGracefullyFromZeroByteAndWhitespaceFiles()
    {
        var profileStore = new ProfileStore(baseDirectoryOverride: _tempDir);
        await File.WriteAllTextAsync(profileStore.ActiveProfilePath, string.Empty);

        var zeroByteOutcome = await profileStore.TryLoadActiveProfileAsync();
        Assert.True(zeroByteOutcome.FileExisted);
        Assert.True(zeroByteOutcome.UsedFallback);
        Assert.Equal(BuiltInCombatPresets.VanillaStandardId, zeroByteOutcome.Profile.PresetId);

        await File.WriteAllTextAsync(profileStore.ActiveProfilePath, "   \r\n  ");
        var wsOutcome = await profileStore.TryLoadActiveProfileAsync();
        Assert.True(wsOutcome.UsedFallback);

        var rosterStore = new NemesisRosterStore(_tempDir);
        await File.WriteAllTextAsync(rosterStore.RosterFilePath, string.Empty);
        var roster = await rosterStore.LoadRosterAsync();
        Assert.NotNull(roster);
        Assert.Empty(roster.Rivals);

        Assert.Null(CombatJsonOptions.DeserializeProfile(""));
        Assert.Null(CombatJsonOptions.DeserializeNemesisRoster("   "));
    }

    [Fact]
    public void ProfileStore_SanitizeSlug_RejectsReservedWindowsNamesAndBoundsLength()
    {
        Assert.Throws<ArgumentException>(() => ProfileStore.SanitizeSlug("CON"));
        Assert.Throws<ArgumentException>(() => ProfileStore.SanitizeSlug("nul"));
        Assert.Throws<ArgumentException>(() => ProfileStore.SanitizeSlug("COM1"));
        Assert.Throws<ArgumentException>(() => ProfileStore.SanitizeSlug("LPT9"));

        var longSlug = ProfileStore.SanitizeSlug(new string('a', 120));
        Assert.Equal(64, longSlug.Length);
    }

    [Fact]
    public void Se2LauncherService_ParseSteamLibraryPathsFromVdf_DiscoversSecondaryDrives()
    {
        const string sampleVdf = """
            "libraryfolders"
            {
                "0"
                {
                    "path"		"C:\\Program Files (x86)\\Steam"
                    "label"		""
                }
                "1"
                {
                    "path"		"D:\\SteamLibrary"
                    "label"		"Games SSD"
                }
                "2"		"E:\\Games\\Steam"
            }
            """;

        var paths = Se2LauncherService.ParseSteamLibraryPathsFromVdf(sampleVdf);
        Assert.Equal(3, paths.Count);
        Assert.Contains(@"C:\Program Files (x86)\Steam", paths);
        Assert.Contains(@"D:\SteamLibrary", paths);
        Assert.Contains(@"E:\Games\Steam", paths);

        const string expectedExe = @"D:\SteamLibrary\steamapps\common\SpaceEngineers2\Game2\SpaceEngineers2.exe";
        var launcher = new Se2LauncherService(
            new FakeProcessLauncher(),
            fileExists: p => string.Equals(p, expectedExe, StringComparison.OrdinalIgnoreCase),
            appBaseDirectoryOverride: _tempDir,
            readAllTextOrNull: p => p.EndsWith("libraryfolders.vdf", StringComparison.OrdinalIgnoreCase) ? sampleVdf : null,
            steamRootCandidatesProvider: () => [@"C:\Program Files (x86)\Steam"]);

        Assert.Equal(expectedExe, launcher.TryResolveSe2ExecutablePath());
    }

    [Fact]
    public async Task Se2LauncherService_FlagsUnextractedZipWithGamerFriendlyGuidance()
    {
        const string fakeExe = @"C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers2\Game2\SpaceEngineers2.exe";
        var tempZipDir = @"C:\Users\Gamer\AppData\Local\Temp\Temp1_SE2-Combat-Director-v1.1.0-win-x64.zip\";

        Assert.True(Se2LauncherService.IsRunningFromTempOrUnextractedZip(tempZipDir));
        Assert.False(Se2LauncherService.IsRunningFromTempOrUnextractedZip(@"C:\Games\SE2 Combat Director\"));

        var launcher = new Se2LauncherService(
            new FakeProcessLauncher(),
            fileExists: p => string.Equals(p, fakeExe, StringComparison.OrdinalIgnoreCase),
            appBaseDirectoryOverride: tempZipDir);

        var result = await launcher.LaunchAsync();
        Assert.False(result.Launched);
        Assert.Equal(Se2LaunchFailureKind.PluginMissingUnextractedZip, result.FailureKind);
        Assert.Contains("Extract All", result.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WarDemoProfile_EnablesHeroSurvivabilityTalkativeBuddyAndTerrainSafety()
    {
        var demo = BuiltInCombatPresets.CreateWarDemoProfile();
        var report = CombatProfileSanitizer.SanitizeWithReport(demo);
        Assert.Empty(report.Warnings);

        Assert.Equal(BuiltInCombatPresets.WarDemoId, demo.PresetId);
        Assert.True(demo.Player.MaxHealth.Value >= 600.0);
        Assert.True(demo.Player.DamageTakenMultiplier.Value <= 0.25);
        Assert.True(demo.Player.HealthRegenPerSecond.Value >= 15.0);
        Assert.True(demo.SniperRifle.Enabled);

        Assert.True(demo.Campaign.Wingman.Enabled);
        Assert.True(demo.Campaign.Wingman.EnableTalkativeComms);
        Assert.True(demo.Campaign.Wingman.EnableLastStandPlayerRevive);

        Assert.True(demo.Npc.GhostSnipers.Enabled);
        Assert.Equal(30.0, demo.Npc.GhostSnipers.SniperSharePercent.Value);
        Assert.Equal(8.0, demo.Npc.SquadSize.Min);
        Assert.Equal(10.0, demo.Npc.SquadSize.Max);
        Assert.Equal(StatSettingMode.Random, demo.Npc.HealthMultiplier.Mode);
        Assert.True(demo.Npc.JetpackRatioPercent.Max > 0.0);

        Assert.True(demo.Grenades.EnableSimulatedGrenadeExplosions);
        Assert.Equal(12.0, demo.Grenades.GrenadeFrequencySeconds.Value);
        Assert.Equal(12.0, demo.Grenades.SimulatedExplosionScatterMeters.Min);
        Assert.Equal(20.0, demo.Grenades.SimulatedExplosionScatterMeters.Max);
        Assert.True(demo.Grenades.DisableGrenadeVoxelDamage);
        Assert.True(demo.Grenades.DisableVoxelCraterDamage);
        Assert.True(demo.Grenades.DisableJetpackExplosionVoxelDamage);
        Assert.Equal(12, demo.Safety.MaxActivePluginNpcs);
        Assert.True(demo.Modes.Paratroopers.DropHeightMeters.Value >= 100.0);
        Assert.Equal(10.0, demo.Modes.Paratroopers.SquadSize.Value);
        Assert.False(demo.Modes.Paratroopers.SpawnArrivalSmokeAndFlare);
        Assert.Equal(6.0, demo.Modes.Boss.EscortGuardCount.Value);
        Assert.True(demo.Operations.NightStealth.EnableTacticalSuitNightVision);
        Assert.False(demo.SmokeAndWeather.EnableNpcSmoke);
        Assert.False(demo.SmokeAndWeather.SmokeOnWaveArrival);
        Assert.False(demo.Npc.EnableExtraSpawns);
        Assert.False(demo.Modes.Waves.Enabled);
        Assert.False(demo.Modes.Paratroopers.Enabled);
        Assert.False(demo.Modes.SupplyDrops.Enabled);
        Assert.False(demo.SmokeAndWeather.StormRollsInWithWave);
        Assert.Equal(WeatherDirectiveMode.Off, demo.SmokeAndWeather.WeatherMode);
        Assert.Equal(1.0, demo.SmokeAndWeather.FogDensityMultiplier.Value);
        Assert.True(demo.Audio.EnableSwatWingmanComms);
        Assert.True(demo.Audio.EnableWindowsTtsRadioAnnouncer);
        Assert.True(demo.Audio.RadioCalloutCooldownSeconds <= 3.5);
    }

    [Fact]
    public void TacticalVocalCatalog_ResolvesAllWarDemoTalkativeBuddyCues()
    {
        string[] keys =
        [
            TacticalVocalCatalog.CueKeys.WingmanWarDemoReady,
            TacticalVocalCatalog.CueKeys.WingmanSniperCallout,
            TacticalVocalCatalog.CueKeys.WingmanParatrooperCallout,
            TacticalVocalCatalog.CueKeys.WingmanStormCallout,
            TacticalVocalCatalog.CueKeys.WingmanSupplyCallout,
            TacticalVocalCatalog.CueKeys.WingmanBossCallout,
            TacticalVocalCatalog.CueKeys.WingmanGrenadeCallout,
            TacticalVocalCatalog.CueKeys.WingmanCooldownClear
        ];

        foreach (var key in keys)
        {
            Assert.Contains(key, TacticalVocalCatalog.AllCueKeys);
            var resolved = TacticalVocalCatalog.Resolve(key);
            Assert.Equal(TacticalVoicePersona.ValkyrieFemaleSwat, resolved.Persona);
            Assert.False(string.IsNullOrWhiteSpace(resolved.SpokenText));
            Assert.NotEqual(key, resolved.SpokenText);
        }

        // Verify WingmanRevive references real SE2 Medkits and never mentions non-existent adrenaline/stim items.
        for (var i = 0; i < 20; i++)
        {
            var revive = TacticalVocalCatalog.Resolve(TacticalVocalCatalog.CueKeys.WingmanRevive, rng: new Random(i));
            Assert.Contains("medkit", revive.SpokenText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("adrenaline", revive.SpokenText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("stim", revive.SpokenText, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void AppUserSettingsStore_PersistsUiPreferences_AndNeverContainsBearerToken()
    {
        var store = new FileAppUserSettingsStore(_tempDir);
        store.Save(new AppUserSettings
        {
            Port = 58499,
            Se2InstallDirOverride = @"D:\SteamLibrary\steamapps\common\SpaceEngineers2",
            PluginDllPathOverride = @"D:\Tools\SE2CombatDirectorBridge.dll",
            AutoPollTelemetry = false,
            IsLiveDrawerOpen = true,
            ApplyCountdownEnabled = true,
            ApplyCountdownSeconds = 15
        });

        var rawJson = File.ReadAllText(store.SettingsFilePath);
        Assert.DoesNotContain("bearerToken", rawJson, StringComparison.OrdinalIgnoreCase);

        var loaded = store.Load();
        Assert.Equal(58499, loaded.Port);
        Assert.Equal(@"D:\SteamLibrary\steamapps\common\SpaceEngineers2", loaded.Se2InstallDirOverride);
        Assert.Equal(@"D:\Tools\SE2CombatDirectorBridge.dll", loaded.PluginDllPathOverride);
        Assert.False(loaded.AutoPollTelemetry);
        Assert.True(loaded.IsLiveDrawerOpen);
        Assert.True(loaded.ApplyCountdownEnabled);
        Assert.Equal(15, loaded.ApplyCountdownSeconds);

        // Verify WpfWindowAppearanceService saving window geometry on close preserves SE2 paths, port, and UI preferences (A-05).
        var windowService = new WpfWindowAppearanceService(store);
        windowService.TrySaveSettings(new UiWindowSettings
        {
            Left = 180,
            Top = 95,
            Width = 1360,
            Height = 840,
            IsMaximized = false
        });

        var afterWindowClose = store.Load();
        Assert.Equal(58499, afterWindowClose.Port);
        Assert.Equal(@"D:\SteamLibrary\steamapps\common\SpaceEngineers2", afterWindowClose.Se2InstallDirOverride);
        Assert.Equal(@"D:\Tools\SE2CombatDirectorBridge.dll", afterWindowClose.PluginDllPathOverride);
        Assert.False(afterWindowClose.AutoPollTelemetry);
        Assert.True(afterWindowClose.IsLiveDrawerOpen);
        Assert.True(afterWindowClose.ApplyCountdownEnabled);
        Assert.Equal(15, afterWindowClose.ApplyCountdownSeconds);
        Assert.Equal(180, afterWindowClose.Left);
        Assert.Equal(95, afterWindowClose.Top);
        Assert.Equal(1360, afterWindowClose.Width);
        Assert.Equal(840, afterWindowClose.Height);
    }

    [Fact]
    public async Task MainWindowViewModel_StartWarDemo_SendsActionWhenConfirmed_AndCancelsWhenDeclined()
    {
        var bridgeClient = new RecordingBridgeClient(inWorld: true);
        var dialogs = new StubErrorDialogService { ConfirmResult = false };
        var vm = CreateViewModel(bridgeClient, dialogs);
        await vm.InitializeAsync();

        // Declining Shock & Awe popup must not invoke start-war-demo.
        await vm.StartWarDemoCommand.ExecuteAsync(null);
        Assert.Equal(1, dialogs.ConfirmCount);
        Assert.DoesNotContain(BridgeProtocolConstants.Actions.StartWarDemo, bridgeClient.InvokedActions);

        // Confirming Shock & Awe popup loads War Demo profile and invokes start-war-demo.
        dialogs.ConfirmResult = true;
        await vm.StartWarDemoCommand.ExecuteAsync(null);
        Assert.Equal(2, dialogs.ConfirmCount);
        Assert.Contains(BridgeProtocolConstants.Actions.StartWarDemo, bridgeClient.InvokedActions);
        Assert.True(vm.CampaignAndAllies.WingmanEnabled);
        Assert.True(vm.CampaignAndAllies.EnableTalkativeComms);
    }

    [Fact]
    public async Task MainWindowViewModel_WingmanToggle_DoesNotOverwriteUnsavedEditsFromOtherTabs()
    {
        var bridgeClient = new RecordingBridgeClient(inWorld: false);
        var profileStore = new ProfileStore(baseDirectoryOverride: _tempDir);
        var vm = CreateViewModel(bridgeClient, new StubErrorDialogService(), profileStore);
        await vm.InitializeAsync();

        // Make an unapplied edit on Enemies tab.
        vm.Enemies.SightRangeMeters.Value = 225.0;
        Assert.True(vm.HasUnsavedEdits);

        // Toggle Wingman — must persist Campaign.Wingman (+ auto-enabled SWAT comms toggles) onto baseline, keeping Enemies edit unsaved.
        vm.CampaignAndAllies.WingmanEnabled = true;
        await Task.Delay(120);

        var persisted = await profileStore.LoadActiveProfileAsync();
        Assert.True(persisted.Campaign.Wingman.Enabled);
        Assert.True(persisted.Audio.EnableCompanionRadioComms);
        Assert.True(persisted.Audio.EnableWindowsTtsRadioAnnouncer);
        Assert.True(persisted.Audio.EnableSwatWingmanComms);
        Assert.True(persisted.Audio.EnableEnhancedNpcVoiceBarks);
        Assert.Equal(60.0, persisted.Npc.SightRangeMeters.Value);
        Assert.True(vm.HasUnsavedEdits);
    }

    [Fact]
    public void MainWindow_RendersLaunchProtoSe2_WarDemo_AndQuickGuide_OnStaThread()
    {
        var bridgeClient = new RecordingBridgeClient(inWorld: true);
        MainWindowViewModel? vm = null;

        try
        {
            var errors = WpfStaBindingHarness.MountWindowAndCaptureBindingErrors(
                () =>
                {
                    vm = CreateViewModel(bridgeClient, new StubErrorDialogService());
                    return new MainWindow(vm, NullWindowAppearanceService.Instance);
                },
                window =>
                {
                    var launchBtn = Assert.IsType<Button>(window.FindName("LaunchSe2Button"));
                    var launchText = FindVisualChildren<TextBlock>(launchBtn).FirstOrDefault()?.Text;
                    Assert.Equal("Launch Proto SE2", launchText);

                    var warDemoBtn = Assert.IsType<Button>(window.FindName("WarDemoButton"));
                    var warDemoText = FindVisualChildren<TextBlock>(warDemoBtn).FirstOrDefault()?.Text;
                    Assert.Equal("WAR DEMO", warDemoText);

                    Assert.NotNull(window.FindName("QuickGuideToggleButton"));
                    Assert.NotNull(window.FindName("CreateDesktopShortcutButton"));
                    var surroundBtn = Assert.IsType<Button>(window.FindName("SurroundExplosionTestButton"));
                    Assert.Equal("360° Boom (60s)", surroundBtn.Content);
                });

            WpfStaBindingHarness.AssertNoBindingErrors(errors, nameof(MainWindow_RendersLaunchProtoSe2_WarDemo_AndQuickGuide_OnStaThread));
        }
        finally
        {
            vm?.Dispose();
        }
    }

    [Fact]
    public async Task SurroundExplosionTest_CommandInvokesBridgeAction_UpdatesCountdownLabels_AndBindsOnStaThread()
    {
        var bridgeClient = new RecordingBridgeClient(inWorld: true);
        using var vm = CreateViewModel(bridgeClient, new StubErrorDialogService());
        await vm.InitializeAsync();
        vm.Bridge.AutoPollTelemetry = false;
        await vm.Bridge.ProbeHealthCommand.ExecuteAsync(null);

        Assert.True(vm.Bridge.TriggerSurroundExplosionTestCommand.CanExecute(null));
        Assert.Equal("Test 360° Surround Explosions (60s)", vm.SmokeWeatherGrenades.SurroundExplosionTestButtonText);
        Assert.Equal("360° Boom (60s)", vm.Bridge.SurroundExplosionTestShortButtonText);

        bridgeClient.NextTelemetrySnapshot = new CombatTelemetrySnapshot
        {
            Ok = true,
            InWorld = true,
            IsSurroundExplosionTestActive = true,
            SurroundExplosionTestRemainingSeconds = 42
        };

        await vm.Bridge.TriggerSurroundExplosionTestCommand.ExecuteAsync(null);
        Assert.Contains(BridgeProtocolConstants.Actions.SurroundExplosionTest, bridgeClient.InvokedActions);
        Assert.True(vm.Bridge.IsSurroundExplosionTestActive);
        Assert.Equal(42, vm.Bridge.SurroundExplosionTestRemainingSeconds);
        Assert.Equal("Stop 360° Surround Test (42s)", vm.SmokeWeatherGrenades.SurroundExplosionTestButtonText);
        Assert.Equal("Stop 360° (42s)", vm.Bridge.SurroundExplosionTestShortButtonText);
        Assert.Contains("stop", vm.SmokeWeatherGrenades.TriggerSurroundExplosionTestToolTip, StringComparison.OrdinalIgnoreCase);

        // Reset when test completes / stops.
        bridgeClient.NextTelemetrySnapshot = new CombatTelemetrySnapshot
        {
            Ok = true,
            InWorld = true,
            IsSurroundExplosionTestActive = false,
            SurroundExplosionTestRemainingSeconds = null
        };
        await vm.Bridge.RefreshTelemetryCommand.ExecuteAsync(null);
        Assert.False(vm.Bridge.IsSurroundExplosionTestActive);
        Assert.Null(vm.Bridge.SurroundExplosionTestRemainingSeconds);
        Assert.Equal("Test 360° Surround Explosions (60s)", vm.SmokeWeatherGrenades.SurroundExplosionTestButtonText);
        Assert.Equal("360° Boom (60s)", vm.Bridge.SurroundExplosionTestShortButtonText);

        // Re-activate and verify STA XAML mounting & live button state with zero WPF binding errors.
        bridgeClient.NextTelemetrySnapshot = new CombatTelemetrySnapshot
        {
            Ok = true,
            InWorld = true,
            IsSurroundExplosionTestActive = true,
            SurroundExplosionTestRemainingSeconds = 42
        };
        await vm.Bridge.RefreshTelemetryCommand.ExecuteAsync(null);

        var errors = WpfStaBindingHarness.MountControlAndCaptureBindingErrors(
            () => new SmokeWeatherGrenadesTabView(),
            vm.SmokeWeatherGrenades,
            ctrl =>
            {
                var view = Assert.IsType<SmokeWeatherGrenadesTabView>(ctrl);
                var testGroundBtn = Assert.IsType<Button>(view.FindName("TestGroundExplosionButton"));
                var surroundBtn = Assert.IsType<Button>(view.FindName("TestSurroundExplosionButton"));
                Assert.True(testGroundBtn.IsEnabled);
                Assert.True(surroundBtn.IsEnabled);
                Assert.Equal("Stop 360° Surround Test (42s)", surroundBtn.Content);
            });
        WpfStaBindingHarness.AssertNoBindingErrors(errors, nameof(SurroundExplosionTest_CommandInvokesBridgeAction_UpdatesCountdownLabels_AndBindsOnStaThread));
    }

    private MainWindowViewModel CreateViewModel(
        ICombatBridgeClient bridgeClient,
        IErrorDialogService dialogs,
        IProfileStore? profileStore = null)
    {
        var dispatcher = new ImmediateUiDispatcher();
        var store = profileStore ?? new ProfileStore(baseDirectoryOverride: _tempDir);
        var bridge = new BridgeConnectionViewModel(
            bridgeClient,
            new FakeLauncherService(),
            dispatcher,
            dialogs,
            NullShellService.Instance,
            TimeProvider.System,
            NullTacticalAudioService.Instance,
            NullFileDialogService.Instance);

        return new MainWindowViewModel(
            bridgeClient,
            store,
            dispatcher,
            dialogs,
            bridge,
            new EnemiesTabViewModel(),
            new SquadsAndModesTabViewModel(),
            new PlayerAndLoadoutTabViewModel(),
            new LootTabViewModel(bridge),
            new SmokeWeatherGrenadesTabViewModel(bridge),
            new BossTabViewModel(),
            new OperationsTabViewModel(bridge),
            new CampaignAndAlliesTabViewModel(bridge, new NemesisRosterStore(_tempDir), NullTacticalAudioService.Instance, NullShellService.Instance, bridgeClient, dispatcher, NullFileDialogService.Instance, dialogs),
            TimeProvider.System,
            new FileAppUserSettingsStore(_tempDir),
            NullFileDialogService.Instance,
            NullShellService.Instance);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed) yield return typed;
            foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }

    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;
        public void Post(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
        public void InvokeOrPost(Action action) => action();
    }

    private sealed class FakeProcessLauncher : IProcessLauncher
    {
        public bool Start(System.Diagnostics.ProcessStartInfo startInfo) => true;
    }

    private sealed class FakeLauncherService : ISe2LauncherService
    {
        public string? TryResolveSe2ExecutablePath(string? installDirOverride = null) => @"C:\Fake\SpaceEngineers2.exe";
        public string? TryResolvePluginDllPath(string? pluginDllPathOverride = null, string buildConfiguration = "Release") => @"C:\Fake\SE2CombatDirectorBridge.dll";
        public Task<Se2LaunchResult> LaunchAsync(Se2LaunchRequest? request = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Se2LaunchResult(true, BridgeProtocolConstants.DefaultPort, "TOKEN", @"C:\Fake\SpaceEngineers2.exe", @"C:\Fake\SE2CombatDirectorBridge.dll", "Launched"));
    }

    private sealed class StubErrorDialogService : IErrorDialogService
    {
        public bool ConfirmResult { get; set; } = true;
        public int ConfirmCount { get; private set; }
        public void ShowError(string title, string message, string? details = null) { }
        public void ShowWarning(string title, string message, string? details = null) { }
        public bool Confirm(string title, string message) { ConfirmCount++; return ConfirmResult; }
    }

    private sealed class RecordingBridgeClient(bool inWorld) : ICombatBridgeClient
    {
        public List<string> InvokedActions { get; } = [];
        public CombatTelemetrySnapshot? NextTelemetrySnapshot { get; set; }
        public CombatBridgeClientOptions CurrentOptions { get; private set; } = new();
        public bool HasExplicitBearerTokenOverride => !string.IsNullOrWhiteSpace(CurrentOptions.BearerToken);
        public void Configure(CombatBridgeClientOptions options) => CurrentOptions = options;
        public void SetLaunchSessionToken(string? bearerToken) { }

        public Task<BridgeHealthCheckResult> ProbeHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeHealthCheckResult(inWorld, inWorld, "1.1.0", "Phase3Directors", null, null, inWorld ? 200 : null));

        public Task<BridgeTelemetryResult> GetTelemetryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeTelemetryResult(
                inWorld,
                inWorld ? (NextTelemetrySnapshot ?? new CombatTelemetrySnapshot { Ok = true, InWorld = true }) : null,
                inWorld ? 200 : null));

        public Task<BridgeCampaignStateResponse> GetCampaignStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeCampaignStateResponse { Ok = inWorld });

        public Task<BridgeProfileStateResponse> GetActiveBridgeProfileAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeProfileStateResponse { Ok = inWorld, Profile = BuiltInCombatPresets.VanillaStandard });

        public Task<BridgeOperationResponse> ApplyProfileAsync(CombatDirectorProfile profile, bool persistToDisk = true, CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeOperationResponse { Ok = inWorld, Message = "Applied" });

        public Task<BridgeOperationResponse> ResetToVanillaAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeOperationResponse { Ok = inWorld });

        public Task<BridgeActionResponse> InvokeActionAsync(string actionName, object? parameters = null, CancellationToken cancellationToken = default)
        {
            InvokedActions.Add(actionName);
            return Task.FromResult(new BridgeActionResponse { Ok = true, Action = actionName, Message = "OK" });
        }

        public Task<BridgeActionResponse> RunSpikeProbeAsync(string testId, object? parameters = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeActionResponse { Ok = true, Action = testId });
    }
}
