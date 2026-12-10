using System.Globalization;
using System.IO;
using System.Windows;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.App.Validation;
using SE2CombatDirector.App.ViewModels;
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

public sealed class MainWindowViewModelTests : IDisposable
{
    private readonly string _tempDir;

    public MainWindowViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SE2CombatDirectorVmTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task InitializeAsync_LoadsExistingActiveProfileAndCustomPresets()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        await store.SaveCustomPresetAsync(BuiltInCombatPresets.GhostReconOverwatch with
        {
            PresetId = "my-overwatch",
            ProfileName = "My Overwatch"
        });
        await store.SaveActiveProfileAsync(BuiltInCombatPresets.VerdureSiegeProtocol);

        using var vm = CreateViewModel(store, new StubBridgeClient(isReachable: false), new StubLauncherService());
        await vm.InitializeAsync();

        Assert.Equal("Verdure Siege Protocol", vm.ActiveProfileSummaryText);
        Assert.Equal(BuiltInCombatPresets.VerdureSiegeProtocolId, vm.SelectedPreset?.PresetId);
        Assert.Contains(vm.Presets, p => !p.IsBuiltIn && p.PresetId == "my-overwatch");
        Assert.False(vm.HasUnsavedEdits);
    }

    [Fact]
    public async Task EditingStatSetting_UpdatesThreatScoreAndMarksUnsavedEdits()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        using var vm = CreateViewModel(store, new StubBridgeClient(isReachable: false), new StubLauncherService());
        await vm.InitializeAsync();

        var baselineScore = vm.ThreatScore;
        vm.Enemies.SightRangeMeters.Value = 250.0;
        vm.Enemies.HealthMultiplier.IsRandomized = true;
        vm.Enemies.HealthMultiplier.Min = 2.0;
        vm.Enemies.HealthMultiplier.Max = 4.0;
        vm.Boss.Enabled = true;

        Assert.True(vm.HasUnsavedEdits);
        Assert.True(vm.ThreatScore > baselineScore);
        var built = vm.BuildCurrentProfile();
        Assert.Equal(250.0, built.Npc.SightRangeMeters.Value);
        Assert.Equal(StatSettingMode.Random, built.Npc.HealthMultiplier.Mode);
        Assert.True(built.Modes.Boss.Enabled);
    }

    [Fact]
    public async Task ApplyLiveAsync_SavesOfflineAndPushesWhenConnected()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var bridge = new StubBridgeClient(isReachable: false);
        using var vm = CreateViewModel(store, bridge, new StubLauncherService());
        await vm.InitializeAsync();

        vm.PlayerAndLoadout.SniperRifleEnabled = true;
        vm.PlayerAndLoadout.SniperRangeMeters.Value = 300.0;

        await vm.ApplyLiveCommand.ExecuteAsync(null);
        var loadedOffline = await store.LoadActiveProfileAsync();
        Assert.True(loadedOffline.SniperRifle.Enabled);
        Assert.Equal(300.0, loadedOffline.SniperRifle.RangeMeters.Value);
        Assert.Contains("active-profile.json", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Empty(bridge.AppliedProfiles);

        // Now connect bridge and apply live (with countdown disabled for immediate push check)
        bridge.IsReachable = true;
        vm.IsApplyCountdownEnabled = false;
        await vm.ApplyLiveCommand.ExecuteAsync(null);
        Assert.Single(bridge.AppliedProfiles);
        Assert.Equal(300.0, bridge.AppliedProfiles[0].SniperRifle.RangeMeters.Value);
        Assert.False(vm.HasUnsavedEdits);
    }

    [Fact]
    public async Task ApplyLiveAsync_WithCountdownEnabled_CountsDownAndSupportsCancelAndApplyNow()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var bridge = new StubBridgeClient(isReachable: false);
        var manualTime = new ManualTimerTimeProvider(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));
        using var vm = CreateViewModel(store, bridge, new StubLauncherService(), timeProvider: manualTime);
        await vm.InitializeAsync();

        // 1. Default countdown settings
        Assert.True(vm.IsApplyCountdownEnabled);
        Assert.Equal(30, vm.ApplyCountdownSeconds);
        Assert.Equal("30s", vm.ApplyTimerBadgeText);
        Assert.Equal("Apply Live", vm.ApplyLiveButtonText);

        // 2. Offline apply bypasses countdown immediately (0 s wait)
        vm.Enemies.SightRangeMeters.Value = 140.0;
        await vm.ApplyLiveCommand.ExecuteAsync(null);
        Assert.False(vm.IsApplyCountdownRunning);
        Assert.Empty(bridge.AppliedProfiles);
        Assert.Equal(140.0, (await store.LoadActiveProfileAsync()).Npc.SightRangeMeters.Value);

        // 3. Connected apply counts down 30 -> 0 before calling ApplyProfileAsync
        bridge.IsReachable = true;
        var countdownTask = vm.ApplyLiveCommand.ExecuteAsync(null);
        Assert.True(vm.IsApplyCountdownRunning);
        Assert.Equal(30, vm.RemainingApplySeconds);
        Assert.Equal("Applying in 30s", vm.ApplyLiveButtonText);
        Assert.Empty(bridge.AppliedProfiles);

        for (var tick = 0; tick < 29; tick++)
        {
            manualTime.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.True(vm.IsApplyCountdownRunning);
        Assert.Equal(1, vm.RemainingApplySeconds);
        Assert.Empty(bridge.AppliedProfiles);

        manualTime.Advance(TimeSpan.FromSeconds(1));
        await countdownTask;
        Assert.False(vm.IsApplyCountdownRunning);
        Assert.Single(bridge.AppliedProfiles);

        // 4. CancelApplyCountdownCommand aborts without calling ApplyProfileAsync
        vm.ApplyCountdownSeconds = 10;
        var cancelledTask = vm.ApplyLiveCommand.ExecuteAsync(null);
        Assert.True(vm.IsApplyCountdownRunning);
        manualTime.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(7, vm.RemainingApplySeconds);

        vm.CancelApplyCountdownCommand.Execute(null);
        await cancelledTask;
        Assert.False(vm.IsApplyCountdownRunning);
        Assert.Single(bridge.AppliedProfiles); // Still only 1 from earlier
        Assert.Contains("cancelled", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);

        // 5. ApplyImmediatelyCommand flushes immediately mid-countdown
        var flushTask = vm.ApplyLiveCommand.ExecuteAsync(null);
        Assert.True(vm.IsApplyCountdownRunning);
        manualTime.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(8, vm.RemainingApplySeconds);

        await vm.ApplyImmediatelyCommand.ExecuteAsync(null);
        await flushTask;
        Assert.False(vm.IsApplyCountdownRunning);
        Assert.Equal(2, bridge.AppliedProfiles.Count);

        // 6. ResetBackToStandardCommand cancels an active countdown and resets immediately
        var resetInterruptedTask = vm.ApplyLiveCommand.ExecuteAsync(null);
        Assert.True(vm.IsApplyCountdownRunning);
        await vm.ResetBackToStandardCommand.ExecuteAsync(null);
        await resetInterruptedTask;
        Assert.False(vm.IsApplyCountdownRunning);
        Assert.Equal(2, bridge.AppliedProfiles.Count); // Interrupted countdown never pushed
        Assert.Equal(BuiltInCombatPresets.VanillaStandardId, vm.SelectedPreset?.PresetId);
    }

    [Fact]
    public async Task SaveAndDeleteCustomPreset_PersistsAndUpdatesPresetPicker()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        using var vm = CreateViewModel(store, new StubBridgeClient(isReachable: false), new StubLauncherService());
        await vm.InitializeAsync();

        vm.Enemies.SightRangeMeters.Value = 180.0;
        vm.IsSavePresetFlyoutOpen = true;
        vm.CustomPresetNameInput = "Desert Stalkers";
        await vm.SaveCustomPresetCommand.ExecuteAsync(null);

        Assert.False(vm.IsSavePresetFlyoutOpen);
        var selected = vm.SelectedPreset;
        Assert.NotNull(selected);
        Assert.False(selected.IsBuiltIn);
        Assert.Equal("desert-stalkers", selected.PresetId);
        Assert.True(vm.DeleteSelectedCustomPresetCommand.CanExecute(null));

        await vm.DeleteSelectedCustomPresetCommand.ExecuteAsync(null);
        Assert.DoesNotContain(vm.Presets, p => p.PresetId == "desert-stalkers");
    }

    [Fact]
    public async Task LaunchSe2Async_ConfiguresBridgeClientWithReturnedTokenAndPort()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var bridge = new StubBridgeClient(isReachable: false);
        var launcher = new StubLauncherService();
        using var vm = CreateViewModel(store, bridge, launcher);

        vm.Bridge.Port = 58455;
        vm.Bridge.AutoPollTelemetry = false;
        await vm.Bridge.LaunchSe2Command.ExecuteAsync(null);

        Assert.Equal("http://127.0.0.1:58455", bridge.CurrentOptions.BaseUrl);
        Assert.Null(bridge.CurrentOptions.BearerToken);
        Assert.Equal("GENERATED_TOKEN_ABC", bridge.LaunchSessionToken);
        Assert.Equal(string.Empty, vm.Bridge.BearerToken);

        // When the user explicitly sets a manual BearerToken override, LaunchSe2 keeps it and clears any launch session token.
        vm.Bridge.BearerToken = "MANUAL_OVERRIDE_XYZ";
        await vm.Bridge.LaunchSe2Command.ExecuteAsync(null);
        Assert.Equal("MANUAL_OVERRIDE_XYZ", bridge.CurrentOptions.BearerToken);
        Assert.Null(bridge.LaunchSessionToken);
        Assert.Equal("MANUAL_OVERRIDE_XYZ", vm.Bridge.BearerToken);
    }

    [Fact]
    public void OpenLogsFolderCommand_DelegatesToIShellServiceAndReportsFailures()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var shell = new RecordingShellService { NextResult = true };
        using var vm = CreateViewModel(store, new StubBridgeClient(isReachable: false), new StubLauncherService(), shellService: shell);

        vm.Bridge.BridgeLogPath = @"C:\Logs\SE2\bridge.log";
        vm.Bridge.OpenLogsFolderCommand.Execute(null);
        Assert.Equal(@"C:\Logs\SE2", shell.LastFolderPath);

        shell.NextResult = false;
        shell.NextError = "Access denied";
        vm.Bridge.OpenLogsFolderCommand.Execute(null);
        Assert.Contains("Access denied", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfirmCloseIfUnsaved_PromptsOnlyWhenUnsavedEditsExist()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var dialog = new RecordingErrorDialogService { ConfirmResult = false };
        using var vm = CreateViewModel(store, new StubBridgeClient(isReachable: false), new StubLauncherService(), errorDialogService: dialog);

        Assert.False(vm.HasUnsavedEdits);
        Assert.True(vm.ConfirmCloseIfUnsaved());
        Assert.Equal(0, dialog.ConfirmCallCount);

        vm.Enemies.SightRangeMeters.Value = 190.0;
        Assert.True(vm.HasUnsavedEdits);
        Assert.False(vm.ConfirmCloseIfUnsaved());
        Assert.Equal(1, dialog.ConfirmCallCount);

        dialog.ConfirmResult = true;
        Assert.True(vm.ConfirmCloseIfUnsaved());
        Assert.Equal(2, dialog.ConfirmCallCount);
    }

    [Fact]
    public async Task IsLiveDrawerOpen_AutoExpandsOnConnectAndRemainsUserToggleable()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var bridge = new StubBridgeClient(isReachable: false);
        using var vm = CreateViewModel(store, bridge, new StubLauncherService());
        vm.Bridge.AutoPollTelemetry = false;

        Assert.False(vm.IsLiveDrawerOpen);
        await vm.InitializeAsync();
        Assert.False(vm.IsLiveDrawerOpen);

        bridge.IsReachable = true;
        await vm.Bridge.ProbeHealthCommand.ExecuteAsync(null);
        Assert.True(vm.Bridge.IsConnected);
        Assert.True(vm.IsLiveDrawerOpen);

        // User closes drawer -> subsequent telemetry refresh does NOT force it back open.
        vm.IsLiveDrawerOpen = false;
        await vm.Bridge.RefreshTelemetryCommand.ExecuteAsync(null);
        Assert.False(vm.IsLiveDrawerOpen);
    }

    [Fact]
    public async Task ConnectDoesNotAutoPushProfile_And_ImmediateWingmanToggle_PushesWithout30SecondWait()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var bridge = new StubBridgeClient(isReachable: false)
        {
            ActiveRemoteProfile = BuiltInCombatPresets.VanillaStandard,
            IsDirectorActive = false
        };
        using var vm = CreateViewModel(store, bridge, new StubLauncherService());
        vm.Bridge.AutoPollTelemetry = false;
        await vm.InitializeAsync();

        // 1. User selects a non-vanilla preset while SE2 is offline -> connecting stays in Vanilla Standby and NEVER auto-pushes.
        vm.SelectedPreset = vm.Presets.First(p => p.PresetId == BuiltInCombatPresets.VerdureSiegeProtocolId);
        Assert.True(vm.HasUnsavedEdits);

        bridge.IsReachable = true;
        await vm.Bridge.ProbeHealthCommand.ExecuteAsync(null);
        await Task.Delay(50);

        Assert.Empty(bridge.AppliedProfiles);
        Assert.True(vm.HasUnsavedEdits);
        Assert.Equal("Connected · Standby", vm.Bridge.ConnectionBadgeText);
        Assert.Equal("Connected", vm.Bridge.ConnectionStateKind);

        // 2. Toggling WingmanEnabled while connected immediately deploys/dismisses Wingman without waiting 30s.
        vm.CampaignAndAllies.WingmanOrder = WingmanOrderMode.HoldPosition;
        vm.CampaignAndAllies.WingmanEnabled = true;

        for (var i = 0; i < 10 && bridge.AppliedProfiles.Count < 1; i++)
        {
            await Task.Delay(10);
        }

        Assert.Single(bridge.AppliedProfiles);
        Assert.True(bridge.AppliedProfiles[0].Campaign.Wingman.Enabled);
        Assert.Equal(WingmanOrderMode.FollowAndAssist, bridge.AppliedProfiles[0].Campaign.Wingman.Order);
        Assert.True(bridge.AppliedProfiles[0].Audio.EnableCompanionRadioComms);
        Assert.True(bridge.AppliedProfiles[0].Audio.EnableWindowsTtsRadioAnnouncer);
        Assert.True(bridge.AppliedProfiles[0].Audio.EnableSwatWingmanComms);
        Assert.True(bridge.AppliedProfiles[0].Audio.EnableEnhancedNpcVoiceBarks);

        vm.CampaignAndAllies.WingmanEnabled = false;
        for (var i = 0; i < 10 && bridge.AppliedProfiles.Count < 2; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(2, bridge.AppliedProfiles.Count);
        Assert.False(bridge.AppliedProfiles[1].Campaign.Wingman.Enabled);

        // 3. DeadNpcCleanup, AllowInCreativeWorlds, and SupplyDropFireBurnDurationSeconds round-trip cleanly.
        Assert.False(vm.SquadsAndModes.AllowInCreativeWorlds);
        vm.SquadsAndModes.DeadNpcCleanup = DeadNpcCleanupMode.Immediate;
        vm.SquadsAndModes.AllowInCreativeWorlds = true;
        vm.Loot.SupplyDropFireBurnDurationSeconds = 120.0;
        var built = vm.BuildCurrentProfile();
        Assert.Equal(DeadNpcCleanupMode.Immediate, built.Safety.DeadNpcCleanup);
        Assert.True(built.Safety.AllowInCreativeWorlds);
        Assert.Equal(120.0, built.Modes.SupplyDrops.FireBurnDurationSeconds);
    }

    [Fact]
    public async Task CreativeWorldGuard_BlocksWarDemoUntilAllowInCreativeWorldsEnabled_AndShowsPausedBadge()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var bridge = new StubBridgeClient(isReachable: true)
        {
            InWorld = true,
            IsDirectorActive = false,
            IsCreativeMode = true,
            IsBlockedByCreativeMode = true
        };
        var dialogs = new RecordingErrorDialogService { ConfirmResult = true };
        using var vm = CreateViewModel(store, bridge, new StubLauncherService(), errorDialogService: dialogs);
        vm.Bridge.AutoPollTelemetry = false;
        await vm.InitializeAsync();

        // Default safety setting blocks Creative worlds and displays clear warning badge.
        Assert.False(vm.SquadsAndModes.AllowInCreativeWorlds);
        Assert.True(vm.Bridge.IsCreativeMode);
        Assert.True(vm.Bridge.IsBlockedByCreativeMode);
        Assert.Equal("Connected · Creative (Paused)", vm.Bridge.ConnectionBadgeText);
        Assert.Equal("Warning", vm.Bridge.ConnectionStateKind);

        // Attempting WAR DEMO while AllowInCreativeWorlds is false warns clearly without starting.
        await vm.StartWarDemoCommand.ExecuteAsync(null);
        Assert.Single(dialogs.Warnings);
        Assert.Contains("Creative", dialogs.Warnings[0].Title, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, dialogs.ConfirmCallCount);
        Assert.Empty(bridge.InvokedActions);

        // Enabling AllowInCreativeWorlds allows WAR DEMO and forwards AllowInCreativeWorlds = true in the demo profile.
        vm.SquadsAndModes.AllowInCreativeWorlds = true;
        await vm.StartWarDemoCommand.ExecuteAsync(null);
        Assert.Equal(1, dialogs.ConfirmCallCount);
        var invoked = Assert.Single(bridge.InvokedActions);
        Assert.Equal(BridgeProtocolConstants.Actions.StartWarDemo, invoked.Action);
        var demoReq = Assert.IsType<StartWarDemoActionRequest>(invoked.Parameters);
        Assert.NotNull(demoReq.Profile);
        Assert.True(demoReq.Profile.Safety.AllowInCreativeWorlds);
    }

    [Fact]
    public void SectionStatusBadges_AndFixedStats_StaySynchronized()
    {
        var enemies = new EnemiesTabViewModel();
        Assert.Null(enemies.StatusBadgeText);
        Assert.False(enemies.IsStatusBadgeActive);
        enemies.GhostSnipersEnabled = true;
        Assert.Equal("Snipers ON", enemies.StatusBadgeText);
        Assert.True(enemies.IsStatusBadgeActive);

        var squads = new SquadsAndModesTabViewModel();
        Assert.Null(squads.StatusBadgeText);
        squads.WavesEnabled = true;
        squads.ParatroopersEnabled = true;
        Assert.Equal("2 Active", squads.StatusBadgeText);
        Assert.False(squads.MaxActivePluginNpcsStat.AllowRandomize);
        squads.MaxActivePluginNpcsStat.Value = 42;
        Assert.Equal(42, squads.MaxActivePluginNpcs);

        var player = new PlayerAndLoadoutTabViewModel();
        Assert.Null(player.StatusBadgeText);
        player.SniperRifleEnabled = true;
        Assert.Equal("Sniper", player.StatusBadgeText);

        var loot = new LootTabViewModel();
        Assert.Null(loot.StatusBadgeText);
        loot.PresetMode = LootPresetMode.Generous;
        Assert.Equal("Generous", loot.StatusBadgeText);
        Assert.False(loot.ConsumableNoItemProbabilityStat.AllowRandomize);
        loot.ConsumableNoItemProbabilityStat.Value = 0.25;
        Assert.Equal(0.25, loot.ConsumableNoItemProbability);
        Assert.Equal(LootPresetMode.Custom, loot.PresetMode);

        var smoke = new SmokeWeatherGrenadesTabViewModel();
        Assert.Null(smoke.StatusBadgeText);
        smoke.WeatherMode = WeatherDirectiveMode.Rain;
        Assert.Equal("Rain", smoke.StatusBadgeText);

        var boss = new BossTabViewModel();
        Assert.Null(boss.StatusBadgeText);
        boss.Enabled = true;
        Assert.Equal("ARMED", boss.StatusBadgeText);
    }

    [Fact]
    public void WindowAppearanceService_PersistsSettingsAndClampsOversizedSavedBounds()
    {
        var settingsPath = Path.Combine(_tempDir, "ui-settings.json");
        var service = new WpfWindowAppearanceService(settingsPath);

        var saved = new UiWindowSettings
        {
            Left = 4000,
            Top = 2500,
            Width = 2200,
            Height = 1400,
            IsMaximized = false
        };
        service.TrySaveSettings(saved);
        var loaded = service.TryLoadSettings();
        Assert.NotNull(loaded);
        Assert.Equal(4000, loaded.Left);
        Assert.Equal(2500, loaded.Top);
        Assert.False(loaded.IsMaximized);
        Assert.Equal(2200, loaded.Width);

        var workArea175Dpi = new Rect(0, 0, 1097, 617);
        var clamped = service.ComputeClampedBounds(workArea175Dpi, loaded, minWidth: 860, minHeight: 540);
        Assert.Equal(1097, clamped.Width);
        Assert.Equal(617, clamped.Height);
        Assert.Equal(0, clamped.Left);
        Assert.Equal(0, clamped.Top);
    }

    [Fact]
    public void LootTabViewModel_EditingFieldsSwitchesPresetModeToCustom()
    {
        var loot = new LootTabViewModel();
        loot.PresetMode = LootPresetMode.Generous;
        Assert.Equal(1, loot.AmmoMinStack);
        Assert.Equal(5, loot.AmmoMaxStack);
        Assert.Equal(1, loot.MedkitMinStack);
        Assert.Equal(0.0, loot.ConsumableNoItemProbability);

        loot.MedkitWeight = 2.5;
        Assert.Equal(LootPresetMode.Custom, loot.PresetMode);
        Assert.Contains("drop chance", loot.LootSummaryText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NumericRangeValidationRule_And_DispatcherExceptionThrottler_WorkAsExpected()
    {
        var intRule = new NumericRangeValidationRule { Kind = NumericValidationKind.Int32, MinValue = 8, MaxValue = 60, FieldLabel = "Max NPCs" };
        Assert.True(intRule.Validate("28", CultureInfo.InvariantCulture).IsValid);
        Assert.False(intRule.Validate("7", CultureInfo.InvariantCulture).IsValid);
        Assert.False(intRule.Validate("abc", CultureInfo.InvariantCulture).IsValid);
        Assert.False(intRule.Validate("", CultureInfo.InvariantCulture).IsValid);

        var dblRule = new NumericRangeValidationRule { Kind = NumericValidationKind.Double, MinValue = 10, FieldLabel = "Radius" };
        Assert.True(dblRule.Validate("9999", CultureInfo.InvariantCulture).IsValid);
        Assert.False(dblRule.Validate("5", CultureInfo.InvariantCulture).IsValid);
        Assert.False(dblRule.Validate("NaN", CultureInfo.InvariantCulture).IsValid);

        var fakeTime = new AdvancingTimeProvider(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));
        var throttler = new DispatcherExceptionThrottler(fakeTime, TimeSpan.FromSeconds(5));
        Assert.True(throttler.ShouldNotify(new InvalidOperationException("one")));
        Assert.False(throttler.ShouldNotify(new InvalidOperationException("two")));
        Assert.True(throttler.ShouldNotify(new ArgumentException("other type")));
        fakeTime.Advance(TimeSpan.FromSeconds(6));
        Assert.True(throttler.ShouldNotify(new InvalidOperationException("after cooldown")));
    }

    [Fact]
    public async Task StartWarDemoAsync_DistinguishesOfflineFourStepGuidance_FromConnectedInMenuMessage()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var bridge = new StubBridgeClient(isReachable: false) { InWorld = false };
        var dialogs = new RecordingErrorDialogService();
        using var vm = CreateViewModel(store, bridge, new StubLauncherService(), errorDialogService: dialogs);
        vm.Bridge.AutoPollTelemetry = false;
        await vm.InitializeAsync();

        // 1. Offline -> shows the 4-step launch guidance popup.
        await vm.StartWarDemoCommand.ExecuteAsync(null);
        Assert.Single(dialogs.Warnings);
        Assert.Contains("1. Click 'Launch Proto SE2'", dialogs.Warnings[0].Message, StringComparison.Ordinal);
        Assert.Equal(0, dialogs.ConfirmCallCount);

        // 2. Connected · Menu (IsReachable = true, InWorld = false) -> shows "SE2 is running, enter a game" message instead of 4 launch steps.
        bridge.IsReachable = true;
        bridge.InWorld = false;
        await vm.StartWarDemoCommand.ExecuteAsync(null);
        Assert.Equal(2, dialogs.Warnings.Count);
        Assert.Contains("Space Engineers 2 is running", dialogs.Warnings[1].Message, StringComparison.Ordinal);
        Assert.Contains("enter a game", dialogs.Warnings[1].Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("1. Click 'Launch Proto SE2'", dialogs.Warnings[1].Message, StringComparison.Ordinal);
        Assert.Equal(0, dialogs.ConfirmCallCount);

        // 3. Connected · Loading World… (left menu, streaming/stabilizing world) -> blocks live War Demo with loading guidance.
        bridge.IsWorldLoading = true;
        bridge.WorldReadinessStatus = "Loading World & Streaming Terrain...";
        await vm.StartWarDemoCommand.ExecuteAsync(null);
        Assert.Equal(3, dialogs.Warnings.Count);
        Assert.Equal("Connected · Loading World…", vm.Bridge.ConnectionBadgeText);
        Assert.Equal("Warning", vm.Bridge.ConnectionStateKind);
        Assert.False(vm.Bridge.CanRunWorldDirectorActions);
        Assert.Contains("still loading and stabilizing", dialogs.Warnings[2].Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Loading World & Streaming Terrain...", dialogs.Warnings[2].Message, StringComparison.Ordinal);
        Assert.Equal(0, dialogs.ConfirmCallCount);
    }

    [Fact]
    public async Task ApplyLiveAsync_WhenWorldIsStillLoading_QueuesSettingsAndShowsLoadingGuidance()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var bridge = new StubBridgeClient(isReachable: true)
        {
            InWorld = false,
            IsWorldLoading = true,
            WorldReadinessStatus = "Stabilizing World (1.5s)..."
        };
        var dialogs = new RecordingErrorDialogService();
        using var vm = CreateViewModel(store, bridge, new StubLauncherService(), errorDialogService: dialogs);
        vm.Bridge.AutoPollTelemetry = false;
        await vm.InitializeAsync();

        Assert.True(vm.Bridge.IsConnected);
        Assert.False(vm.Bridge.IsInWorld);
        Assert.True(vm.Bridge.IsWorldLoading);
        Assert.Equal("Connected · Loading World…", vm.Bridge.ConnectionBadgeText);
        Assert.Contains("still loading and stabilizing", vm.Bridge.SpawnWaveToolTip, StringComparison.OrdinalIgnoreCase);

        vm.Enemies.SightRangeMeters.Value = 195.0;
        await vm.ApplyLiveCommand.ExecuteAsync(null);

        Assert.Single(dialogs.Warnings);
        Assert.Contains("still loading and stabilizing", dialogs.Warnings[0].Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Stabilizing World (1.5s)...", dialogs.Warnings[0].Message, StringComparison.Ordinal);
        Assert.Contains("Queued", vm.StatusMessage, StringComparison.Ordinal);

        // Once world finishes stabilizing, badge turns green and world actions enable.
        bridge.InWorld = true;
        bridge.IsWorldLoading = false;
        bridge.WorldReadinessStatus = "World Ready";
        await vm.Bridge.ProbeHealthSilentAsync();
        Assert.True(vm.Bridge.IsInWorld);
        Assert.False(vm.Bridge.IsWorldLoading);
        Assert.Equal("Connected · In World", vm.Bridge.ConnectionBadgeText);
        Assert.Equal("Connected", vm.Bridge.ConnectionStateKind);
        Assert.True(vm.Bridge.CanRunWorldDirectorActions);
    }

    [Fact]
    public async Task ApplyLiveAsync_WhenConnectedInMenu_SkipsCountdownSyncsImmediatelyAndShowsEnterGameWarning()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var bridge = new StubBridgeClient(isReachable: true) { InWorld = false };
        var dialogs = new RecordingErrorDialogService();
        var manualTime = new ManualTimerTimeProvider(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
        using var vm = CreateViewModel(store, bridge, new StubLauncherService(), errorDialogService: dialogs, timeProvider: manualTime);
        vm.Bridge.AutoPollTelemetry = false;
        await vm.InitializeAsync();

        Assert.True(vm.Bridge.IsConnected);
        Assert.False(vm.Bridge.IsInWorld);
        Assert.True(vm.IsApplyCountdownEnabled);
        Assert.Equal(30, vm.ApplyCountdownSeconds);

        vm.Enemies.SightRangeMeters.Value = 210.0;
        await vm.ApplyLiveCommand.ExecuteAsync(null);

        // Completes immediately without ticking the 30-second timer, saves & syncs, and prompts user to enter a game.
        Assert.False(vm.IsApplyCountdownRunning);
        Assert.False(vm.HasUnsavedEdits);
        Assert.Single(bridge.AppliedProfiles);
        Assert.Equal(210.0, bridge.AppliedProfiles[0].Npc.SightRangeMeters.Value);
        Assert.Equal(210.0, (await store.LoadActiveProfileAsync()).Npc.SightRangeMeters.Value);
        Assert.Single(dialogs.Warnings);
        Assert.Contains("Space Engineers 2 is running", dialogs.Warnings[0].Message, StringComparison.Ordinal);
        Assert.Contains("enter a game", dialogs.Warnings[0].Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("enter a game", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SurroundExplosionTestInterval_DefaultsToUltraFastRandomAndForwardsLiveBoundsInActionPayload()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var bridge = new StubBridgeClient(isReachable: true) { InWorld = true };
        using var vm = CreateViewModel(store, bridge, new StubLauncherService());
        vm.Bridge.AutoPollTelemetry = false;
        await vm.InitializeAsync();

        var intervalVm = vm.SmokeWeatherGrenades.SurroundExplosionTestIntervalSeconds;
        Assert.True(intervalVm.IsRandomized);
        Assert.Equal(0.5, intervalVm.Min);
        Assert.Equal(3.0, intervalVm.Max);
        Assert.Contains("0.5–3.0 s", vm.Bridge.TriggerSurroundExplosionTestToolTip, StringComparison.Ordinal);

        // User slows pacing down to random 2.0–12.0 s -> tooltip & action payload immediately reflect it.
        intervalVm.Max = 12.0;
        intervalVm.Min = 2.0;
        Assert.Contains("2.0–12.0 s", vm.Bridge.TriggerSurroundExplosionTestToolTip, StringComparison.Ordinal);

        await vm.Bridge.TriggerSurroundExplosionTestCommand.ExecuteAsync(null);
        Assert.Single(bridge.InvokedActions);
        Assert.Equal(BridgeProtocolConstants.Actions.SurroundExplosionTest, bridge.InvokedActions[0].Action);
        var payload = Assert.IsType<System.Text.Json.JsonElement>(bridge.InvokedActions[0].Parameters);
        Assert.Equal(2.0, payload.GetProperty("minIntervalSeconds").GetDouble());
        Assert.Equal(12.0, payload.GetProperty("maxIntervalSeconds").GetDouble());
    }

    [Fact]
    public async Task OperationsMeltdownSettings_SupportOneMinuteCountdownAndForwardLivePayload()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var bridge = new StubBridgeClient(isReachable: true) { InWorld = true };
        using var vm = CreateViewModel(store, bridge, new StubLauncherService());
        await vm.InitializeAsync();
        await vm.Bridge.ProbeHealthCommand.ExecuteAsync(null);

        Assert.Equal(1.0, vm.Operations.EvacuationCountdownMinutes.EffectiveSliderMin);
        vm.Operations.EvacuationCountdownMinutes.Value = 1.0;
        vm.Operations.MeltdownBlastRadiusMeters = 65.0;
        vm.Operations.MeltdownDetonationPlacement = MeltdownDetonationPlacement.GroundLevel;
        Assert.False(vm.Operations.CanEditMeltdownSubsurfaceDepth);
        vm.Operations.MeltdownCoreCenterMode = MeltdownCenterMode.PlayerActivationPosition;
        vm.Operations.SpawnFalloutWindstormOnDetonation = true;
        vm.Operations.HardcoreDestroyGridOnMeltdown = true;

        var built = vm.BuildCurrentProfile().Operations.Evacuation;
        Assert.Equal(1.0, built.CountdownMinutes.Value);
        Assert.Equal(65.0, built.MeltdownBlastRadiusMeters);
        Assert.Equal(MeltdownDetonationPlacement.GroundLevel, built.DetonationPlacement);
        Assert.Equal(MeltdownCenterMode.PlayerActivationPosition, built.CoreCenterMode);
        Assert.True(built.SpawnFalloutWindstormOnDetonation);

        await vm.Bridge.StartEvacuationCommand.ExecuteAsync(null);
        Assert.Single(bridge.InvokedActions);
        Assert.Equal(BridgeProtocolConstants.Actions.StartEvacuation, bridge.InvokedActions[0].Action);
        var payload = Assert.IsType<System.Text.Json.JsonElement>(bridge.InvokedActions[0].Parameters);
        var evac = payload.GetProperty("evacuation");
        Assert.Equal(65.0, evac.GetProperty("meltdownBlastRadiusMeters").GetDouble());
        Assert.Equal("GroundLevel", evac.GetProperty("detonationPlacement").GetString());
    }

    [Fact]
    public async Task PlayerBattleLoadout_DefaultsAutoBumpConsumablesAndForwardsLivePayload()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var bridge = new StubBridgeClient(isReachable: true) { InWorld = true };
        using var vm = CreateViewModel(store, bridge, new StubLauncherService());
        await vm.InitializeAsync();
        await vm.Bridge.ProbeHealthCommand.ExecuteAsync(null);

        Assert.True(vm.PlayerAndLoadout.GrantOnWingmanSpawn);
        Assert.False(vm.PlayerAndLoadout.AutoGrantStartingGear);
        Assert.True(vm.PlayerAndLoadout.IncludeRifle);
        Assert.Equal(5, vm.PlayerAndLoadout.RifleAmmoCount);
        Assert.True(vm.PlayerAndLoadout.IncludeMedkits);
        Assert.Equal(1, vm.PlayerAndLoadout.MedkitCount);

        // Uncheck Medkits, set count to 0, then re-check -> auto-bumps to 1.
        vm.PlayerAndLoadout.IncludeMedkits = false;
        vm.PlayerAndLoadout.MedkitCount = 0;
        vm.PlayerAndLoadout.IncludeMedkits = true;
        Assert.Equal(1, vm.PlayerAndLoadout.MedkitCount);

        vm.PlayerAndLoadout.RifleAmmoCount = 8;
        vm.PlayerAndLoadout.IncludeRocketLauncher = true;
        vm.PlayerAndLoadout.RocketAmmoCount = 3;
        vm.PlayerAndLoadout.FragGrenadeCount = 2;

        await vm.PlayerAndLoadout.GrantPlayerLoadoutCommand!.ExecuteAsync(null);
        Assert.Single(bridge.InvokedActions);
        Assert.Equal(BridgeProtocolConstants.Actions.GrantPlayerLoadout, bridge.InvokedActions[0].Action);
        var payload = Assert.IsType<System.Text.Json.JsonElement>(bridge.InvokedActions[0].Parameters);
        var loadout = payload.GetProperty("loadout");
        Assert.Equal(8, loadout.GetProperty("rifleAmmoCount").GetInt32());
        Assert.True(loadout.GetProperty("includeRocketLauncher").GetBoolean());
        Assert.Equal(3, loadout.GetProperty("rocketAmmoCount").GetInt32());
        Assert.Equal(2, loadout.GetProperty("fragGrenadeCount").GetInt32());
    }

    [Fact]
    public async Task StartWarDemo_PreservesUserSurroundExplosionInterval()
    {
        var store = new ProfileStore(TimeProvider.System, _tempDir);
        var bridge = new StubBridgeClient(isReachable: true) { InWorld = true };
        var dialog = new RecordingErrorDialogService { ConfirmResult = true };
        using var vm = CreateViewModel(store, bridge, new StubLauncherService(), errorDialogService: dialog);
        await vm.InitializeAsync();
        await vm.Bridge.ProbeHealthCommand.ExecuteAsync(null);

        vm.SmokeWeatherGrenades.SurroundExplosionTestIntervalSeconds.Min = 1.5;
        vm.SmokeWeatherGrenades.SurroundExplosionTestIntervalSeconds.Max = 6.0;

        await vm.StartWarDemoCommand.ExecuteAsync(null);
        Assert.Single(bridge.InvokedActions);
        Assert.Equal(BridgeProtocolConstants.Actions.StartWarDemo, bridge.InvokedActions[0].Action);
        var req = Assert.IsType<StartWarDemoActionRequest>(bridge.InvokedActions[0].Parameters);
        Assert.NotNull(req.Profile);
        Assert.Equal(1.5, req.Profile.Grenades.SurroundExplosionTestIntervalSeconds.Min);
        Assert.Equal(6.0, req.Profile.Grenades.SurroundExplosionTestIntervalSeconds.Max);
    }

    private static MainWindowViewModel CreateViewModel(
        IProfileStore store,
        ICombatBridgeClient bridge,
        ISe2LauncherService launcher,
        IErrorDialogService? errorDialogService = null,
        IShellService? shellService = null,
        TimeProvider? timeProvider = null)
    {
        var uiDispatcher = new ImmediateUiDispatcher();
        var dialog = errorDialogService ?? NullErrorDialogService.Instance;
        var shell = shellService ?? NullShellService.Instance;
        var bridgeVm = new BridgeConnectionViewModel(bridge, launcher, uiDispatcher, dialog, shell, timeProvider);
        return new MainWindowViewModel(
            bridge,
            store,
            uiDispatcher,
            dialog,
            bridgeVm,
            new EnemiesTabViewModel(),
            new SquadsAndModesTabViewModel(),
            new PlayerAndLoadoutTabViewModel(bridgeVm),
            new LootTabViewModel(bridgeVm),
            new SmokeWeatherGrenadesTabViewModel(bridgeVm),
            new BossTabViewModel(),
            new OperationsTabViewModel(bridgeVm),
            new CampaignAndAlliesTabViewModel(bridgeVm, uiDispatcher: uiDispatcher, errorDialogService: dialog),
            timeProvider);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class RecordingShellService : IShellService
    {
        public string? LastFolderPath { get; private set; }
        public bool NextResult { get; set; } = true;
        public string? NextError { get; set; }

        public bool TryOpenFolder(string folderPath, out string? errorMessage)
        {
            LastFolderPath = folderPath;
            errorMessage = NextResult ? null : NextError;
            return NextResult;
        }

        public bool TryCreateDesktopShortcut(
            string shortcutName,
            string targetExePath,
            string description,
            out string? createdShortcutPath,
            out string? errorMessage)
        {
            createdShortcutPath = NextResult ? $"{shortcutName}.lnk" : null;
            errorMessage = NextResult ? null : NextError;
            return NextResult;
        }
    }

    private sealed class RecordingErrorDialogService : IErrorDialogService
    {
        public int ConfirmCallCount { get; private set; }
        public bool ConfirmResult { get; set; } = true;
        public List<(string Title, string Message)> Warnings { get; } = [];

        public void ShowError(string title, string message, string? details = null)
        {
        }

        public void ShowWarning(string title, string message, string? details = null)
        {
            Warnings.Add((title, message));
        }

        public bool Confirm(string title, string message)
        {
            ConfirmCallCount++;
            return ConfirmResult;
        }
    }

    private sealed class StubBridgeClient(bool isReachable) : ICombatBridgeClient
    {
        public bool IsReachable { get; set; } = isReachable;
        public bool InWorld { get; set; } = true;
        public bool IsWorldLoading { get; set; }
        public string? WorldReadinessStatus { get; set; }
        public bool? IsDirectorActive { get; set; }
        public bool IsCreativeMode { get; set; }
        public bool IsBlockedByCreativeMode { get; set; }
        public CombatDirectorProfile? ActiveRemoteProfile { get; set; }
        public List<CombatDirectorProfile> AppliedProfiles { get; } = [];
        public List<(string Action, object? Parameters)> InvokedActions { get; } = [];
        public CombatBridgeClientOptions CurrentOptions { get; private set; } = new();
        public bool HasExplicitBearerTokenOverride => !string.IsNullOrWhiteSpace(CurrentOptions.BearerToken);
        public string? LaunchSessionToken { get; private set; }

        public void Configure(CombatBridgeClientOptions options) => CurrentOptions = options;
        public void SetLaunchSessionToken(string? bearerToken) => LaunchSessionToken = bearerToken;
        public Task<BridgeCampaignStateResponse> GetCampaignStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeCampaignStateResponse { Ok = IsReachable, Error = IsReachable ? null : "Offline" });

        public Task<BridgeHealthCheckResult> ProbeHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeHealthCheckResult(
                IsReachable: IsReachable,
                GameReady: IsReachable,
                PluginVersion: IsReachable ? "0.3.0-phase3" : null,
                Phase: IsReachable ? "Phase3Directors" : null,
                AppDataPath: null,
                LogPath: null,
                StatusCode: IsReachable ? 200 : null,
                ErrorMessage: IsReachable ? null : "Offline"));

        public Task<BridgeTelemetryResult> GetTelemetryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeTelemetryResult(
                Succeeded: IsReachable,
                Snapshot: IsReachable
                    ? new CombatTelemetrySnapshot
                    {
                        Ok = true,
                        InWorld = InWorld,
                        IsWorldLoading = IsWorldLoading,
                        WorldReadinessStatus = WorldReadinessStatus,
                        IsDirectorActive = IsDirectorActive,
                        IsCreativeMode = IsCreativeMode,
                        IsBlockedByCreativeMode = IsBlockedByCreativeMode
                    }
                    : null,
                StatusCode: IsReachable ? 200 : null));

        public Task<BridgeProfileStateResponse> GetActiveBridgeProfileAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeProfileStateResponse { Ok = IsReachable, Profile = ActiveRemoteProfile });

        public Task<BridgeOperationResponse> ApplyProfileAsync(
            CombatDirectorProfile profile,
            bool persistToDisk = true,
            CancellationToken cancellationToken = default)
        {
            AppliedProfiles.Add(profile);
            return Task.FromResult(new BridgeOperationResponse { Ok = IsReachable, Message = $"Applied '{profile.ProfileName}'." });
        }

        public Task<BridgeOperationResponse> ResetToVanillaAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeOperationResponse { Ok = IsReachable, RestoredFields = 10, DespawnedNpcs = 2 });

        public Task<BridgeActionResponse> InvokeActionAsync(
            string actionName,
            object? parameters = null,
            CancellationToken cancellationToken = default)
        {
            InvokedActions.Add((actionName, parameters));
            return Task.FromResult(new BridgeActionResponse { Ok = IsReachable, Action = actionName });
        }

        public Task<BridgeActionResponse> RunSpikeProbeAsync(
            string testId,
            object? parameters = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeActionResponse { Ok = IsReachable, Action = testId });
    }

    private sealed class StubLauncherService : ISe2LauncherService
    {
        public string? TryResolveSe2ExecutablePath(string? installDirOverride = null) => @"C:\Fake\SpaceEngineers2.exe";
        public string? TryResolvePluginDllPath(string? pluginDllPathOverride = null, string buildConfiguration = "Release") => @"C:\Fake\SE2CombatDirectorBridge.dll";

        public Task<Se2LaunchResult> LaunchAsync(Se2LaunchRequest? request = null, CancellationToken cancellationToken = default)
        {
            var port = request?.Port ?? BridgeProtocolConstants.DefaultPort;
            return Task.FromResult(new Se2LaunchResult(
                Launched: true,
                Port: port,
                BearerToken: request?.BearerToken ?? "GENERATED_TOKEN_ABC",
                ExecutablePath: @"C:\Fake\SpaceEngineers2.exe",
                PluginDllPath: @"C:\Fake\SE2CombatDirectorBridge.dll",
                StatusMessage: $"Launched SE2 on {port}."));
        }
    }

    private sealed class AdvancingTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _utc = startUtc;
        public void Advance(TimeSpan delta) => _utc = _utc.Add(delta);
        public override DateTimeOffset GetUtcNow() => _utc;
        public override long GetTimestamp() => _utc.UtcTicks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private sealed class ManualTimerTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private readonly object _gate = new();
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _utc = startUtc;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_gate)
            {
                return _utc;
            }
        }

        public override long GetTimestamp() => GetUtcNow().UtcTicks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state, dueTime, period);
            lock (_gate)
            {
                _timers.Add(timer);
            }

            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            DateTimeOffset target;
            lock (_gate)
            {
                target = _utc.Add(delta);
            }

            while (true)
            {
                ManualTimer? nextTimer = null;
                DateTimeOffset nextDue = DateTimeOffset.MaxValue;

                lock (_gate)
                {
                    foreach (var t in _timers)
                    {
                        if (!t.Disposed && t.NextDueUtc <= target && t.NextDueUtc < nextDue)
                        {
                            nextDue = t.NextDueUtc;
                            nextTimer = t;
                        }
                    }

                    if (nextTimer is null)
                    {
                        _utc = target;
                        break;
                    }

                    _utc = nextDue;
                    nextTimer.ScheduleNextLocked(_utc);
                }

                nextTimer.Invoke();
            }
        }

        private void RemoveTimer(ManualTimer timer)
        {
            lock (_gate)
            {
                _timers.Remove(timer);
            }
        }

        private sealed class ManualTimer : ITimer
        {
            private readonly ManualTimerTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;
            private TimeSpan _period;

            public ManualTimer(ManualTimerTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
                _period = period;
                NextDueUtc = dueTime == Timeout.InfiniteTimeSpan
                    ? DateTimeOffset.MaxValue
                    : owner.GetUtcNow().Add(dueTime);
            }

            public DateTimeOffset NextDueUtc { get; private set; }
            public bool Disposed { get; private set; }

            public void ScheduleNextLocked(DateTimeOffset now)
            {
                NextDueUtc = _period == Timeout.InfiniteTimeSpan || _period <= TimeSpan.Zero
                    ? DateTimeOffset.MaxValue
                    : now.Add(_period);
            }

            public void Invoke()
            {
                if (!Disposed)
                {
                    _callback(_state);
                }
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (Disposed) return false;
                _period = period;
                NextDueUtc = dueTime == Timeout.InfiniteTimeSpan
                    ? DateTimeOffset.MaxValue
                    : _owner.GetUtcNow().Add(dueTime);
                return true;
            }

            public void Dispose()
            {
                Disposed = true;
                _owner.RemoveTimer(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
