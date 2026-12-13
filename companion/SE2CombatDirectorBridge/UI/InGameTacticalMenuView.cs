namespace SE2CombatDirectorBridge.UI;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Pure-Avalonia (<c>10.1.11</c>) lean in-game tactical command panel for SE2 Combat Director.
/// Features a Pinned Command Bar (<c>Preset</c>, <c>WAR DEMO</c> Launch/Cancel, <c>Clear All Previous</c>,
/// <c>Reset Vanilla</c>) and 3 high-value tabs: <c>Player &amp; Loadout</c>, <c>"Do This Now" Actions</c>,
/// and <c>NPC Spawn Counts</c>. Zero <c>Keen.VRage.UI</c> dependencies.
/// </summary>
internal sealed class InGameTacticalMenuView
{
    private readonly IInGameMenuController _controller;
    private readonly Action _onCloseRequested;
    private DispatcherTimer? _refreshTimer;
    private DispatcherTimer? _sliderCommitTimer;

    private IReadOnlyList<CombatDirectorProfile> _presets = [];
    private CombatDirectorProfile _draftProfile;
    private bool _isSyncingControls;
    private bool _hasPendingSliderCommit;
    private int _selectedTabIndex;

    // Pinned header controls
    private ComboBox _presetCombo = null!;
    private Button _warDemoButton = null!;
    private Border _threatBadgeBorder = null!;
    private TextBlock _threatBadgeText = null!;
    private Border _statusBadgeBorder = null!;
    private TextBlock _statusBadgeText = null!;
    private TextBlock _footerStatusText = null!;

    // Tab buttons & panels
    private Button[] _tabButtons = [];
    private Control[] _tabContents = [];

    // Tab 1 — Player & Loadout controls
    private Button _tierNoneButton = null!;
    private Button _tierMoreButton = null!;
    private Button _tierMaxButton = null!;
    private TextBlock _tierStatsSummary = null!;
    private CheckBox _sniperCheck = null!;
    private CheckBox _zeroCratersCheck = null!;
    private CheckBox _allowCreativeCheck = null!;
    private CheckBox _autoDeploySupportCheckTab1 = null!;
    private CheckBox _autoClearLoadCheckTab1 = null!;
    private CheckBox _grantOnWingmanCheck = null!;
    private CheckBox _rifleCheck = null!;
    private CheckBox _pistolCheck = null!;
    private CheckBox _rocketCheck = null!;
    private DeclarativeUiBuilder.SliderHandle _rifleAmmoSlider = null!;
    private DeclarativeUiBuilder.SliderHandle _pistolAmmoSlider = null!;
    private DeclarativeUiBuilder.SliderHandle _rocketAmmoSlider = null!;
    private DeclarativeUiBuilder.SliderHandle _fragSlider = null!;
    private DeclarativeUiBuilder.SliderHandle _flashSlider = null!;
    private DeclarativeUiBuilder.SliderHandle _medkitSlider = null!;
    private DeclarativeUiBuilder.SliderHandle _batterySlider = null!;
    private DeclarativeUiBuilder.SliderHandle _fuelSlider = null!;

    // Tab 2 — "Do This Now" live-state buttons
    private Button _surroundExplosionsButton = null!;
    private Button _nightVisionButton = null!;
    private Button _meltdownStartButton = null!;
    private Button _wingmanToggleButton = null!;
    private TextBlock _requisitionBalanceText = null!;

    // Tab 3 — NPC Spawn Counts & Pacing controls
    private DeclarativeUiBuilder.SliderHandle _squadSizeSlider = null!;
    private DeclarativeUiBuilder.SliderHandle _maxActiveNpcsSlider = null!;
    private DeclarativeUiBuilder.SliderHandle _boatmanMixSlider = null!;
    private DeclarativeUiBuilder.SliderHandle _jetpackMixSlider = null!;
    private DeclarativeUiBuilder.SliderHandle _enemyHpSlider = null!;
    private CheckBox _wavesEnabledCheck = null!;
    private DeclarativeUiBuilder.SliderHandle _waveIntervalSlider = null!;
    private CheckBox _standaloneVoiceCheck = null!;
    private CheckBox _autoClearLoadCheckTab3 = null!;
    private CheckBox _autoDeploySupportCheckTab3 = null!;

    public InGameTacticalMenuView(IInGameMenuController controller, Action onCloseRequested)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _onCloseRequested = onCloseRequested ?? throw new ArgumentNullException(nameof(onCloseRequested));
        _draftProfile = _controller.GetCurrentProfile();
    }

    public Control BuildRoot()
    {
        _presets = _controller.GetAvailablePresets();
        _draftProfile = _controller.GetCurrentProfile();

        var rootGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto")
        };

        var header = BuildPinnedHeader();
        Grid.SetRow(header, 0);
        rootGrid.Children.Add(header);

        var tabBar = BuildTabStrip();
        Grid.SetRow(tabBar, 1);
        rootGrid.Children.Add(tabBar);

        var tabHost = new Grid
        {
            Margin = new Thickness(20, 16, 20, 16)
        };
        _tabContents =
        [
            BuildPlayerAndLoadoutTab(),
            BuildDoThisNowActionsTab(),
            BuildNpcSpawnCountsTab()
        ];
        foreach (var content in _tabContents)
        {
            tabHost.Children.Add(content);
        }

        Grid.SetRow(tabHost, 2);
        rootGrid.Children.Add(tabHost);

        var footer = BuildFooter();
        Grid.SetRow(footer, 3);
        rootGrid.Children.Add(footer);

        // Span ~94% of SE2's 1920x1080 UI design canvas (scales automatically to 1440p / 4K via SizeRatio)
        // with UseLayoutRounding=true so borders and Terathon Slug vector glyphs snap cleanly to physical pixels.
        var windowCard = new Border
        {
            MaxWidth = 1840,
            Background = InGameTheme.WindowBackground,
            BorderBrush = InGameTheme.BorderAccent,
            BorderThickness = InGameTheme.TwoPx,
            CornerRadius = InGameTheme.WindowCorner,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            UseLayoutRounding = true,
            Child = rootGrid
        };

        var backdrop = new Border
        {
            Background = InGameTheme.DimmerBackdrop,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(40, 26),
            UseLayoutRounding = true,
            Child = windowCard
        };

        SelectTab(_selectedTabIndex);
        SyncControlsFromProfile(_draftProfile);
        RefreshLiveStatus();

        return backdrop;
    }

    public void StartLiveRefresh()
    {
        RefreshLiveStatus();
        _refreshTimer ??= CreateRefreshTimer();
        if (!_refreshTimer.IsEnabled)
        {
            _refreshTimer.Start();
        }
    }

    public void StopLiveRefresh()
    {
        _refreshTimer?.Stop();
        if (_sliderCommitTimer is { IsEnabled: true })
        {
            _sliderCommitTimer.Stop();
        }

        if (_hasPendingSliderCommit)
        {
            _hasPendingSliderCommit = false;
            CommitDraftProfile(null);
        }
    }

    private DispatcherTimer CreateRefreshTimer()
    {
        var timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        timer.Tick += (_, _) => RefreshLiveStatus();
        return timer;
    }

    private DispatcherTimer CreateSliderCommitTimer()
    {
        var timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(220)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_hasPendingSliderCommit)
            {
                _hasPendingSliderCommit = false;
                CommitDraftProfile("Updated combat settings live.");
            }
        };
        return timer;
    }

    private Border BuildPinnedHeader()
    {
        var outer = new StackPanel { Spacing = 12 };

        // Row 1: Title, Version, Threat Badge, Live Status, Close button
        var topRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto,Auto")
        };

        var title = new TextBlock
        {
            Text = "SE2 COMBAT DIRECTOR",
            FontFamily = InGameTheme.UiFontFamily,
            FontSize = InGameTheme.FontWindowTitle,
            FontWeight = FontWeight.Bold,
            Foreground = InGameTheme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(title, 0);
        topRow.Children.Add(title);

        var verBadge = DeclarativeUiBuilder.CreateBadge(
            $"v{_controller.PluginVersion}",
            InGameTheme.BadgeBgDark,
            InGameTheme.AccentCyan,
            out _);
        verBadge.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(verBadge, 1);
        topRow.Children.Add(verBadge);

        _threatBadgeBorder = DeclarativeUiBuilder.CreateBadge(
            "Threat 0/100 · Vanilla",
            InGameTheme.BadgeBgDark,
            InGameTheme.TextPrimary,
            out _threatBadgeText);
        _threatBadgeBorder.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(_threatBadgeBorder, 3);
        topRow.Children.Add(_threatBadgeBorder);

        _statusBadgeBorder = DeclarativeUiBuilder.CreateBadge(
            "Ready",
            InGameTheme.BadgeBgSuccess,
            InGameTheme.AccentGreen,
            out _statusBadgeText);
        _statusBadgeBorder.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(_statusBadgeBorder, 4);
        topRow.Children.Add(_statusBadgeBorder);

        var closeBtn = DeclarativeUiBuilder.CreateButton("×", _onCloseRequested, TacticalButtonTone.Danger, compact: false, minWidth: 56);
        closeBtn.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(closeBtn, 5);
        topRow.Children.Add(closeBtn);

        outer.Children.Add(topRow);

        // Row 2: Preset selector + Apply + WAR DEMO Launch/Cancel + Clear All Previous + Reset Vanilla
        var cmdRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto")
        };

        var presetLbl = new TextBlock
        {
            Text = "Preset:",
            FontFamily = InGameTheme.UiFontFamily,
            FontSize = InGameTheme.FontBody,
            FontWeight = FontWeight.Bold,
            Foreground = InGameTheme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        Grid.SetColumn(presetLbl, 0);
        cmdRow.Children.Add(presetLbl);

        _presetCombo = new ComboBox
        {
            FontFamily = InGameTheme.UiFontFamily,
            FontSize = InGameTheme.FontBody,
            MinHeight = InGameTheme.ComboBoxMinHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 320,
            VerticalAlignment = VerticalAlignment.Center
        };
        var presetNames = new List<string>(_presets.Count);
        foreach (var preset in _presets)
        {
            presetNames.Add(preset.ProfileName);
        }

        _presetCombo.ItemsSource = presetNames;
        Grid.SetColumn(_presetCombo, 1);
        cmdRow.Children.Add(_presetCombo);

        var applyPresetBtn = DeclarativeUiBuilder.CreateButton(
            "Apply Preset",
            OnApplySelectedPreset,
            TacticalButtonTone.Primary,
            compact: false);
        applyPresetBtn.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(applyPresetBtn, 2);
        cmdRow.Children.Add(applyPresetBtn);

        _warDemoButton = DeclarativeUiBuilder.CreateButton(
            "Launch WAR DEMO",
            OnToggleWarDemo,
            TacticalButtonTone.Success,
            compact: false,
            minWidth: 250);
        _warDemoButton.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(_warDemoButton, 3);
        cmdRow.Children.Add(_warDemoButton);

        var clearAllBtn = DeclarativeUiBuilder.CreateButton(
            "Clear All Previous",
            OnClearAllPrevious,
            TacticalButtonTone.Warning,
            compact: false);
        clearAllBtn.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(clearAllBtn, 4);
        cmdRow.Children.Add(clearAllBtn);

        var resetBtn = DeclarativeUiBuilder.CreateButton(
            "Reset Vanilla",
            OnResetToVanilla,
            TacticalButtonTone.Danger,
            compact: false);
        resetBtn.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(resetBtn, 5);
        cmdRow.Children.Add(resetBtn);

        outer.Children.Add(cmdRow);

        return new Border
        {
            Background = InGameTheme.HeaderBackground,
            BorderBrush = InGameTheme.BorderSubtle,
            BorderThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(10, 10, 0, 0),
            Padding = new Thickness(20, 16),
            Child = outer
        };
    }

    private Border BuildTabStrip()
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12
        };

        var tab1 = DeclarativeUiBuilder.CreateButton("1. Player & Loadout", () => SelectTab(0), TacticalButtonTone.ActiveTab, compact: false);
        var tab2 = DeclarativeUiBuilder.CreateButton("2. \"Do This Now\" Actions", () => SelectTab(1), TacticalButtonTone.InactiveTab, compact: false);
        var tab3 = DeclarativeUiBuilder.CreateButton("3. NPC Spawn Counts", () => SelectTab(2), TacticalButtonTone.InactiveTab, compact: false);

        _tabButtons = [tab1, tab2, tab3];
        panel.Children.Add(tab1);
        panel.Children.Add(tab2);
        panel.Children.Add(tab3);

        return new Border
        {
            Background = InGameTheme.SubPanelBackground,
            BorderBrush = InGameTheme.BorderSubtle,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 12),
            Child = panel
        };
    }

    private Control BuildPlayerAndLoadoutTab()
    {
        var twoCol = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,20,*")
        };

        // Left Column: Health & Armor Tiers + High-Value Toggles
        var leftStack = new StackPanel { Spacing = 16 };

        var tierBody = new StackPanel { Spacing = 12 };
        var tierButtonsRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,*,12,*")
        };

        _tierNoneButton = DeclarativeUiBuilder.CreateButton(
            "No Extra Health",
            () => ApplyHealthTier(0),
            TacticalButtonTone.Neutral,
            compact: true);
        _tierNoneButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(_tierNoneButton, 0);

        _tierMoreButton = DeclarativeUiBuilder.CreateButton(
            "More Extra Health",
            () => ApplyHealthTier(1),
            TacticalButtonTone.Neutral,
            compact: true);
        _tierMoreButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(_tierMoreButton, 2);

        _tierMaxButton = DeclarativeUiBuilder.CreateButton(
            "Max Extra Health",
            () => ApplyHealthTier(2),
            TacticalButtonTone.Neutral,
            compact: true);
        _tierMaxButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(_tierMaxButton, 4);

        tierButtonsRow.Children.Add(_tierNoneButton);
        tierButtonsRow.Children.Add(_tierMoreButton);
        tierButtonsRow.Children.Add(_tierMaxButton);
        tierBody.Children.Add(tierButtonsRow);

        _tierStatsSummary = new TextBlock
        {
            Text = "Vanilla: 100 HP · 1.0x Damage Taken · 0 HP/s Regen",
            FontFamily = InGameTheme.UiFontFamily,
            FontSize = InGameTheme.FontBody,
            FontWeight = FontWeight.Normal,
            Foreground = InGameTheme.TextSecondary,
            TextWrapping = TextWrapping.Wrap
        };
        tierBody.Children.Add(_tierStatsSummary);

        leftStack.Children.Add(DeclarativeUiBuilder.CreateCard(
            "Player Health & Armor Tier",
            "One-click survivability buff tier applied live to your suit.",
            tierBody));

        var togglesBody = new StackPanel { Spacing = 6 };
        _sniperCheck = DeclarativeUiBuilder.CreateCheckBox(
            "Long-Range Scoped Sniper Rifle (260 m range & 4x ADS zoom)",
            _draftProfile.SniperRifle.Enabled,
            isOn => UpdateAndCommitProfile(p => p with
            {
                SniperRifle = p.SniperRifle with
                {
                    Enabled = isOn,
                    RangeMeters = isOn ? StatSetting.Fixed(260.0) : StatSetting.Fixed(60.0),
                    ScopeZoomMultiplier = isOn ? StatSetting.Fixed(4.0) : StatSetting.Fixed(1.5),
                    AdsDeviationRadians = isOn ? StatSetting.Fixed(0.004) : StatSetting.Fixed(0.0232),
                    MinDeviationRadians = isOn ? StatSetting.Fixed(0.008) : StatSetting.Fixed(0.0309)
                }
            }, isOn ? "Enabled Long-Range Scoped Sniper Rifle (260 m)." : "Restored vanilla rifle range."),
            () => _isSyncingControls);

        _zeroCratersCheck = DeclarativeUiBuilder.CreateCheckBox(
            "Protect Terrain & Grids (Zero Grenade / Rocket / Jetpack Craters)",
            _draftProfile.Grenades.DisableVoxelCraterDamage,
            isOn => UpdateAndCommitProfile(p => p with
            {
                Grenades = p.Grenades with
                {
                    DisableVoxelCraterDamage = isOn,
                    DisableGrenadeVoxelDamage = isOn,
                    DisableJetpackExplosionVoxelDamage = isOn,
                    ProtectPlayerGridsFromSimulatedGrenades = true
                }
            }, isOn ? "Terrain crater protection ON." : "Vanilla crater hardness restored."),
            () => _isSyncingControls);

        _allowCreativeCheck = DeclarativeUiBuilder.CreateCheckBox(
            "Allow Combat Director in Creative Worlds",
            _draftProfile.Safety.AllowInCreativeWorlds,
            isOn => UpdateAndCommitProfile(p => p with
            {
                Safety = p.Safety with { AllowInCreativeWorlds = isOn }
            }, isOn ? "Combat Director unlocked in Creative worlds." : "Combat Director paused in Creative worlds."),
            () => _isSyncingControls);

        _autoDeploySupportCheckTab1 = DeclarativeUiBuilder.CreateCheckBox(
            "Auto-Deploy Valkyrie-1 & Battle Loadout on World Start",
            _draftProfile.Safety.AutoDeploySupportOnWorldStart,
            isOn => UpdateAndCommitProfile(p => p with
            {
                Safety = p.Safety with { AutoDeploySupportOnWorldStart = isOn }
            }, isOn ? "Auto-support on world start enabled." : "Auto-support on world start disabled."),
            () => _isSyncingControls);

        _autoClearLoadCheckTab1 = DeclarativeUiBuilder.CreateCheckBox(
            "Auto-Clear Previous Battles on New / Loaded Game (Clean Slate)",
            _draftProfile.Safety.AutoClearPreviousOnWorldLoad,
            isOn => UpdateAndCommitProfile(p => p with
            {
                Safety = p.Safety with { AutoClearPreviousOnWorldLoad = isOn }
            }, isOn ? "Clean Slate on world load enabled (clears battles & resets preset to Vanilla)." : "Clean Slate on world load disabled (active preset persists across loads)."),
            () => _isSyncingControls);

        togglesBody.Children.Add(_sniperCheck);
        togglesBody.Children.Add(_zeroCratersCheck);
        togglesBody.Children.Add(_allowCreativeCheck);
        togglesBody.Children.Add(_autoDeploySupportCheckTab1);
        togglesBody.Children.Add(_autoClearLoadCheckTab1);

        leftStack.Children.Add(DeclarativeUiBuilder.CreateCard(
            "Core Suit & World Toggles",
            "High-value toggles saved automatically to active-profile.json.",
            togglesBody));

        Grid.SetColumn(leftStack, 0);
        twoCol.Children.Add(leftStack);

        // Right Column: Battle Loadout & Starting Gear
        var loadoutBody = new StackPanel { Spacing = 10 };
        var loadoutActionRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 6)
        };
        var giveLoadoutBtn = DeclarativeUiBuilder.CreateButton(
            "Give Loadout Now",
            () => RunAction(BridgeProtocolConstants.Actions.GrantPlayerLoadout),
            TacticalButtonTone.Success,
            compact: false);
        giveLoadoutBtn.Margin = new Thickness(0, 0, 16, 6);
        loadoutActionRow.Children.Add(giveLoadoutBtn);
        _grantOnWingmanCheck = DeclarativeUiBuilder.CreateCheckBox(
            "Grant when Valkyrie-1 deploys",
            _draftProfile.Player.Loadout.GrantOnWingmanSpawn,
            isOn => UpdateAndCommitProfile(p => p with
            {
                Player = p.Player with { Loadout = p.Player.Loadout with { GrantOnWingmanSpawn = isOn } }
            }, "Updated loadout auto-grant setting."),
            () => _isSyncingControls);
        _grantOnWingmanCheck.VerticalAlignment = VerticalAlignment.Center;
        loadoutActionRow.Children.Add(_grantOnWingmanCheck);
        loadoutBody.Children.Add(loadoutActionRow);

        var weaponChecks = new WrapPanel { Orientation = Orientation.Horizontal };
        _rifleCheck = DeclarativeUiBuilder.CreateCheckBox(
            "Assault Rifle",
            _draftProfile.Player.Loadout.IncludeRifle,
            isOn => UpdateAndCommitProfile(p => p with
            {
                Player = p.Player with { Loadout = p.Player.Loadout with { IncludeRifle = isOn } }
            }, "Updated Rifle loadout option."),
            () => _isSyncingControls);
        _rifleCheck.Margin = new Thickness(0, 0, 22, 6);

        _pistolCheck = DeclarativeUiBuilder.CreateCheckBox(
            "Pistol",
            _draftProfile.Player.Loadout.IncludePistol,
            isOn => UpdateAndCommitProfile(p => p with
            {
                Player = p.Player with { Loadout = p.Player.Loadout with { IncludePistol = isOn } }
            }, "Updated Pistol loadout option."),
            () => _isSyncingControls);
        _pistolCheck.Margin = new Thickness(0, 0, 22, 6);

        _rocketCheck = DeclarativeUiBuilder.CreateCheckBox(
            "Rocket Launcher",
            _draftProfile.Player.Loadout.IncludeRocketLauncher,
            isOn => UpdateAndCommitProfile(p => p with
            {
                Player = p.Player with { Loadout = p.Player.Loadout with { IncludeRocketLauncher = isOn } }
            }, "Updated Rocket Launcher loadout option."),
            () => _isSyncingControls);
        _rocketCheck.Margin = new Thickness(0, 0, 0, 6);

        weaponChecks.Children.Add(_rifleCheck);
        weaponChecks.Children.Add(_pistolCheck);
        weaponChecks.Children.Add(_rocketCheck);
        loadoutBody.Children.Add(weaponChecks);

        _rifleAmmoSlider = DeclarativeUiBuilder.CreateSliderRow(
            "Rifle Magazines", 0, 30, 1, _draftProfile.Player.Loadout.RifleAmmoCount,
            v => $"{(int)Math.Round(v)}",
            v => ScheduleDraftUpdate(p => p with { Player = p.Player with { Loadout = p.Player.Loadout with { RifleAmmoCount = (int)Math.Round(v) } } }),
            () => _isSyncingControls);
        _pistolAmmoSlider = DeclarativeUiBuilder.CreateSliderRow(
            "Pistol Magazines", 0, 20, 1, _draftProfile.Player.Loadout.PistolAmmoCount,
            v => $"{(int)Math.Round(v)}",
            v => ScheduleDraftUpdate(p => p with { Player = p.Player with { Loadout = p.Player.Loadout with { PistolAmmoCount = (int)Math.Round(v) } } }),
            () => _isSyncingControls);
        _rocketAmmoSlider = DeclarativeUiBuilder.CreateSliderRow(
            "Rocket Warheads", 0, 15, 1, _draftProfile.Player.Loadout.RocketAmmoCount,
            v => $"{(int)Math.Round(v)}",
            v => ScheduleDraftUpdate(p => p with { Player = p.Player with { Loadout = p.Player.Loadout with { RocketAmmoCount = (int)Math.Round(v) } } }),
            () => _isSyncingControls);
        _fragSlider = DeclarativeUiBuilder.CreateSliderRow(
            "Frag Grenades", 0, 10, 1, _draftProfile.Player.Loadout.FragGrenadeCount,
            v => $"{(int)Math.Round(v)}",
            v => ScheduleDraftUpdate(p => p with { Player = p.Player with { Loadout = p.Player.Loadout with { FragGrenadeCount = (int)Math.Round(v) } } }),
            () => _isSyncingControls);
        _flashSlider = DeclarativeUiBuilder.CreateSliderRow(
            "Flashbang Grenades", 0, 10, 1, _draftProfile.Player.Loadout.FlashbangCount,
            v => $"{(int)Math.Round(v)}",
            v => ScheduleDraftUpdate(p => p with { Player = p.Player with { Loadout = p.Player.Loadout with { FlashbangCount = (int)Math.Round(v) } } }),
            () => _isSyncingControls);
        _medkitSlider = DeclarativeUiBuilder.CreateSliderRow(
            "Medkits", 0, 20, 1,
            _draftProfile.Player.Loadout.IncludeMedkits ? _draftProfile.Player.Loadout.MedkitCount : 0,
            v => $"{(int)Math.Round(v)}",
            v => ScheduleDraftUpdate(p => p with
            {
                Player = p.Player with
                {
                    Loadout = p.Player.Loadout with
                    {
                        IncludeMedkits = (int)Math.Round(v) > 0,
                        MedkitCount = (int)Math.Round(v)
                    }
                }
            }),
            () => _isSyncingControls);
        _batterySlider = DeclarativeUiBuilder.CreateSliderRow(
            "Suit Batteries", 0, 20, 1,
            _draftProfile.Player.Loadout.IncludeSuitBatteries ? _draftProfile.Player.Loadout.SuitBatteryCount : 0,
            v => $"{(int)Math.Round(v)}",
            v => ScheduleDraftUpdate(p => p with
            {
                Player = p.Player with
                {
                    Loadout = p.Player.Loadout with
                    {
                        IncludeSuitBatteries = (int)Math.Round(v) > 0,
                        SuitBatteryCount = (int)Math.Round(v)
                    }
                }
            }),
            () => _isSyncingControls);
        _fuelSlider = DeclarativeUiBuilder.CreateSliderRow(
            "Jetpack Fuel Bottles", 0, 20, 1,
            _draftProfile.Player.Loadout.IncludeJetpackFuel ? _draftProfile.Player.Loadout.JetpackFuelCount : 0,
            v => $"{(int)Math.Round(v)}",
            v => ScheduleDraftUpdate(p => p with
            {
                Player = p.Player with
                {
                    Loadout = p.Player.Loadout with
                    {
                        IncludeJetpackFuel = (int)Math.Round(v) > 0,
                        JetpackFuelCount = (int)Math.Round(v)
                    }
                }
            }),
            () => _isSyncingControls);

        loadoutBody.Children.Add(_rifleAmmoSlider.Row);
        loadoutBody.Children.Add(_pistolAmmoSlider.Row);
        loadoutBody.Children.Add(_rocketAmmoSlider.Row);
        loadoutBody.Children.Add(_fragSlider.Row);
        loadoutBody.Children.Add(_flashSlider.Row);
        loadoutBody.Children.Add(_medkitSlider.Row);
        loadoutBody.Children.Add(_batterySlider.Row);
        loadoutBody.Children.Add(_fuelSlider.Row);

        var rightCard = DeclarativeUiBuilder.CreateCard(
            "Battle Loadout & Starting Gear",
            "Top-up-to-minimum inventory provisioning (spawns a crate at your feet if backpack is full).",
            loadoutBody);
        Grid.SetColumn(rightCard, 2);
        twoCol.Children.Add(rightCard);

        return new ScrollViewer
        {
            Content = twoCol,
            Padding = new Thickness(0, 0, 12, 0)
        };
    }

    private Control BuildDoThisNowActionsTab()
    {
        var stack = new StackPanel { Spacing = 16 };

        // Card 1: Battlefield Effects & Quick Toggles
        var effectsWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        _surroundExplosionsButton = DeclarativeUiBuilder.CreateButton(
            "Activate 360° Explosions",
            () => RunAction(BridgeProtocolConstants.Actions.SurroundExplosionTest),
            TacticalButtonTone.Warning,
            compact: true);
        _surroundExplosionsButton.Margin = new Thickness(0, 0, 12, 12);
        effectsWrap.Children.Add(_surroundExplosionsButton);

        _nightVisionButton = DeclarativeUiBuilder.CreateButton(
            "Toggle Suit Night Vision",
            () => RunAction(BridgeProtocolConstants.Actions.ToggleNightVision),
            TacticalButtonTone.Primary,
            compact: true);
        _nightVisionButton.Margin = new Thickness(0, 0, 12, 12);
        effectsWrap.Children.Add(_nightVisionButton);

        foreach (var spec in new DeclarativeUiBuilder.ActionButtonSpec[]
        {
            new("Rocket / Grenade Blast Now", () => RunAction(BridgeProtocolConstants.Actions.TriggerGrenadeExplosion), TacticalButtonTone.Warning),
            new("Trigger Flashbang", () => RunAction(BridgeProtocolConstants.Actions.Flashbang), TacticalButtonTone.Neutral),
            new("Roll Complete Chaos", () => RunAction(BridgeProtocolConstants.Actions.ChaosRoll), TacticalButtonTone.Primary),
            new("Clear Weather & Smoke", () => RunAction(BridgeProtocolConstants.Actions.ClearWeather, ParseJson("{\"clearSmoke\":true}")), TacticalButtonTone.Neutral)
        })
        {
            var btn = DeclarativeUiBuilder.CreateButton(spec.Label, spec.OnClick, spec.Tone, compact: true);
            btn.Margin = new Thickness(0, 0, 12, 12);
            effectsWrap.Children.Add(btn);
        }

        stack.Children.Add(DeclarativeUiBuilder.CreateCard(
            "Battlefield Effects & Quick Toggles",
            "Fire zero-crater 360° surround explosions, tactical flashes, night vision, or chaos rolls right now.",
            effectsWrap,
            InGameTheme.AccentAmber));

        // Card 2: Instant Enemy & Supply Spawns
        var spawnsWrap = DeclarativeUiBuilder.CreateActionWrap(
        [
            new("Spawn Siege Wave Now", () => RunAction(BridgeProtocolConstants.Actions.SpawnWave), TacticalButtonTone.Primary),
            new("Drop Paratroopers Now", () => RunAction(BridgeProtocolConstants.Actions.SpawnParatroopers), TacticalButtonTone.Primary),
            new("Drop Supply Crate Now", () => RunAction(BridgeProtocolConstants.Actions.SpawnSupplyDrop), TacticalButtonTone.Success),
            new("Unleash RAMBO Boss", () => RunAction(BridgeProtocolConstants.Actions.UnleashRambo), TacticalButtonTone.Danger),
            new("Spawn Nemesis Rival", () => RunAction(BridgeProtocolConstants.Actions.SpawnNemesis), TacticalButtonTone.Danger),
            new("Reload Surviving Boss", () => RunAction(BridgeProtocolConstants.Actions.ReloadSurvivingBoss), TacticalButtonTone.Warning),
            new("Reset Nemesis Roster", () => RunAction(BridgeProtocolConstants.Actions.ResetNemesisRoster), TacticalButtonTone.Neutral),
            new("Clear Plugin NPCs", () => RunAction(BridgeProtocolConstants.Actions.ClearPluginNpcs), TacticalButtonTone.Neutral)
        ]);

        stack.Children.Add(DeclarativeUiBuilder.CreateCard(
            "Instant Enemy Waves, Bosses & Supply Drops",
            "Deploy squads, airborne drops, supply air-drops, or bosses directly into your active world.",
            spawnsWrap));

        // Card 3: World Operations
        var opsWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var spec in new DeclarativeUiBuilder.ActionButtonSpec[]
        {
            new("Spawn Armored Convoy", () => RunAction(BridgeProtocolConstants.Actions.SpawnConvoy), TacticalButtonTone.Primary),
            new("Spawn Enemy Bunker", () => RunAction(BridgeProtocolConstants.Actions.SpawnEnemyBunker), TacticalButtonTone.Primary),
            new("Spawn Expedition Drop", () => RunAction(BridgeProtocolConstants.Actions.SpawnExpeditionDrop), TacticalButtonTone.Success),
            new("Spawn VIP Rescue", () => RunAction(BridgeProtocolConstants.Actions.SpawnVipRescue), TacticalButtonTone.Success),
            new("Spawn Orbital Landing Pod", () => RunAction(BridgeProtocolConstants.Actions.SpawnLandingPod), TacticalButtonTone.Warning)
        })
        {
            var btn = DeclarativeUiBuilder.CreateButton(spec.Label, spec.OnClick, spec.Tone, compact: true);
            btn.Margin = new Thickness(0, 0, 12, 12);
            opsWrap.Children.Add(btn);
        }

        _meltdownStartButton = DeclarativeUiBuilder.CreateButton(
            "Start Reactor Meltdown",
            () => RunAction(BridgeProtocolConstants.Actions.StartEvacuation),
            TacticalButtonTone.Danger,
            compact: true);
        _meltdownStartButton.Margin = new Thickness(0, 0, 12, 12);
        opsWrap.Children.Add(_meltdownStartButton);

        var cancelMeltdownBtn = DeclarativeUiBuilder.CreateButton(
            "Cancel Meltdown",
            () => RunAction(BridgeProtocolConstants.Actions.CancelEvacuation),
            TacticalButtonTone.Neutral,
            compact: true);
        cancelMeltdownBtn.Margin = new Thickness(0, 0, 12, 12);
        opsWrap.Children.Add(cancelMeltdownBtn);

        var clearEncountersBtn = DeclarativeUiBuilder.CreateButton(
            "Clear Encounter Grids",
            () => RunAction(BridgeProtocolConstants.Actions.ClearEncounters),
            TacticalButtonTone.Neutral,
            compact: true);
        clearEncountersBtn.Margin = new Thickness(0, 0, 12, 12);
        opsWrap.Children.Add(clearEncountersBtn);

        stack.Children.Add(DeclarativeUiBuilder.CreateCard(
            "World Operations (\"Do This Now\")",
            "Spawn convoys, enemy bunkers, crashed pods, VIP rescues, or trigger a full Reactor Meltdown.",
            opsWrap));

        // Card 4: Allies & Requisition Support
        var alliesStack = new StackPanel { Spacing = 12 };
        var wingmanWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        _wingmanToggleButton = DeclarativeUiBuilder.CreateButton(
            "Deploy Valkyrie-1",
            OnToggleWingman,
            TacticalButtonTone.Success,
            compact: true);
        _wingmanToggleButton.Margin = new Thickness(0, 0, 12, 12);
        wingmanWrap.Children.Add(_wingmanToggleButton);

        foreach (var (label, order) in new[]
        {
            ("Order: Follow & Assist", "FollowAndAssist"),
            ("Order: Hold Position", "HoldPosition"),
            ("Order: Guard Base", "GuardBase"),
            ("Order: Field Medic", "FieldMedic")
        })
        {
            var payload = ParseJson($"{{\"order\":\"{order}\"}}");
            var btn = DeclarativeUiBuilder.CreateButton(
                label,
                () => RunAction(BridgeProtocolConstants.Actions.IssueWingmanOrder, payload),
                TacticalButtonTone.Neutral,
                compact: true);
            btn.Margin = new Thickness(0, 0, 12, 12);
            wingmanWrap.Children.Add(btn);
        }

        alliesStack.Children.Add(wingmanWrap);

        _requisitionBalanceText = new TextBlock
        {
            Text = "Requisition Points Available: 0 RP",
            FontFamily = InGameTheme.UiFontFamily,
            FontSize = InGameTheme.FontBody,
            FontWeight = FontWeight.Bold,
            Foreground = InGameTheme.AccentGreen
        };
        alliesStack.Children.Add(_requisitionBalanceText);

        var reqWrap = DeclarativeUiBuilder.CreateActionWrap(
        [
            new("Call Supply Drop (25 RP)", () => RunAction(BridgeProtocolConstants.Actions.CallRequisitionSupport, ParseJson("{\"supportKind\":\"AlliedSupplyDrop\"}")), TacticalButtonTone.Success),
            new("Call Orbital Smoke (20 RP)", () => RunAction(BridgeProtocolConstants.Actions.CallRequisitionSupport, ParseJson("{\"supportKind\":\"OrbitalSmokeScreen\"}")), TacticalButtonTone.Primary),
            new("Call Extra Wingman (40 RP)", () => RunAction(BridgeProtocolConstants.Actions.CallRequisitionSupport, ParseJson("{\"supportKind\":\"WingmanReinforcement\"}")), TacticalButtonTone.Primary),
            new("Call Artillery (50 RP)", () => RunAction(BridgeProtocolConstants.Actions.CallRequisitionSupport, ParseJson("{\"supportKind\":\"DangerCloseArtillery\"}")), TacticalButtonTone.Warning)
        ]);
        alliesStack.Children.Add(reqWrap);

        stack.Children.Add(DeclarativeUiBuilder.CreateCard(
            "Valkyrie-1 Wingman & Requisition Support",
            "Deploy or dismiss Valkyrie-1, switch tactical orders, or spend earned Requisition Points.",
            alliesStack,
            InGameTheme.AccentGreen));

        return new ScrollViewer
        {
            Content = stack,
            Padding = new Thickness(0, 0, 12, 0)
        };
    }

    private Control BuildNpcSpawnCountsTab()
    {
        var twoCol = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,20,*")
        };

        // Left Column: Spawn counts & enemy mix sliders
        var countStack = new StackPanel { Spacing = 10 };
        _squadSizeSlider = DeclarativeUiBuilder.CreateSliderRow(
            "Squad Size per Spawn / Wave",
            1, 20, 1,
            _draftProfile.Npc.SquadSize.RepresentativeValue,
            v => $"{(int)Math.Round(v)} NPCs",
            v => ScheduleDraftUpdate(p =>
            {
                var rounded = Math.Round(v);
                return p with
                {
                    Npc = p.Npc with
                    {
                        SquadSize = StatSetting.Fixed(rounded),
                        EnableExtraSpawns = p.Npc.EnableExtraSpawns || rounded > 3.0
                    },
                    Modes = p.Modes with
                    {
                        Paratroopers = p.Modes.Paratroopers with { SquadSize = StatSetting.Fixed(rounded) }
                    }
                };
            }),
            () => _isSyncingControls);

        _maxActiveNpcsSlider = DeclarativeUiBuilder.CreateSliderRow(
            "Max Active Plugin NPCs Cap",
            BridgeProtocolConstants.MinActiveNpcCap,
            BridgeProtocolConstants.MaxActiveNpcCap,
            1,
            _draftProfile.Safety.MaxActivePluginNpcs,
            v => $"{(int)Math.Round(v)} max",
            v => ScheduleDraftUpdate(p => p with
            {
                Safety = p.Safety with { MaxActivePluginNpcs = (int)Math.Round(v) }
            }),
            () => _isSyncingControls);

        _boatmanMixSlider = DeclarativeUiBuilder.CreateSliderRow(
            "Armored Boatman Mix",
            0, 100, 5,
            _draftProfile.Npc.BoatmanRatioPercent.RepresentativeValue,
            v => $"{(int)Math.Round(v)}%",
            v => ScheduleDraftUpdate(p => p with
            {
                Npc = p.Npc with { BoatmanRatioPercent = StatSetting.Fixed(Math.Round(v)) }
            }),
            () => _isSyncingControls);

        _jetpackMixSlider = DeclarativeUiBuilder.CreateSliderRow(
            "Jetpack Trooper Mix",
            0, 100, 5,
            _draftProfile.Npc.JetpackRatioPercent.RepresentativeValue,
            v => $"{(int)Math.Round(v)}%",
            v => ScheduleDraftUpdate(p =>
            {
                var rounded = Math.Round(v);
                return p with
                {
                    Npc = p.Npc with { JetpackRatioPercent = StatSetting.Fixed(rounded) },
                    Modes = p.Modes with
                    {
                        Paratroopers = p.Modes.Paratroopers with { JetpackTrooperSharePercent = rounded }
                    }
                };
            }),
            () => _isSyncingControls);

        _enemyHpSlider = DeclarativeUiBuilder.CreateSliderRow(
            "Enemy Health Multiplier",
            0.5, 5.0, 0.1,
            _draftProfile.Npc.HealthMultiplier.RepresentativeValue,
            v => string.Create(CultureInfo.InvariantCulture, $"{v:0.0}x"),
            v => ScheduleDraftUpdate(p => p with
            {
                Npc = p.Npc with { HealthMultiplier = StatSetting.Fixed(Math.Round(v, 1)) }
            }),
            () => _isSyncingControls);

        countStack.Children.Add(_squadSizeSlider.Row);
        countStack.Children.Add(_maxActiveNpcsSlider.Row);
        countStack.Children.Add(_boatmanMixSlider.Row);
        countStack.Children.Add(_jetpackMixSlider.Row);
        countStack.Children.Add(_enemyHpSlider.Row);

        var leftCard = DeclarativeUiBuilder.CreateCard(
            "NPC Spawn Counts & Toughness",
            "Tune how many enemies spawn per wave, total active cap, unit mix, and enemy health.",
            countStack);
        Grid.SetColumn(leftCard, 0);
        twoCol.Children.Add(leftCard);

        // Right Column: Periodic Waves, Voice & Session Cleanliness
        var pacingStack = new StackPanel { Spacing = 10 };

        _wavesEnabledCheck = DeclarativeUiBuilder.CreateCheckBox(
            "Enable Automatic Periodic Siege Waves",
            _draftProfile.Modes.Waves.Enabled,
            isOn => UpdateAndCommitProfile(p => p with
            {
                Modes = p.Modes with { Waves = p.Modes.Waves with { Enabled = isOn } }
            }, isOn ? "Periodic Siege Waves enabled." : "Periodic Siege Waves disabled."),
            () => _isSyncingControls);

        _waveIntervalSlider = DeclarativeUiBuilder.CreateSliderRow(
            "Periodic Wave Interval",
            1, 30, 1,
            _draftProfile.Modes.Waves.IntervalMinutes.RepresentativeValue,
            v => $"{(int)Math.Round(v)} min",
            v => ScheduleDraftUpdate(p => p with
            {
                Modes = p.Modes with
                {
                    Waves = p.Modes.Waves with { IntervalMinutes = StatSetting.Fixed(Math.Round(v)) }
                }
            }),
            () => _isSyncingControls);

        _standaloneVoiceCheck = DeclarativeUiBuilder.CreateCheckBox(
            "Enable Wave Announcer & Valkyrie-1 SWAT Voice Callouts",
            _draftProfile.Audio.EnableWindowsTtsRadioAnnouncer || _draftProfile.Audio.EnableSwatWingmanComms,
            isOn => UpdateAndCommitProfile(p => p with
            {
                Audio = p.Audio with
                {
                    EnableWindowsTtsRadioAnnouncer = isOn,
                    EnableSwatWingmanComms = isOn,
                    EnableCompanionRadioComms = isOn
                }
            }, isOn ? "Voice announcer & SWAT callouts enabled." : "Voice announcer & SWAT callouts muted."),
            () => _isSyncingControls);

        _autoClearLoadCheckTab3 = DeclarativeUiBuilder.CreateCheckBox(
            "Auto-Clear Previous Battles on New / Loaded Game",
            _draftProfile.Safety.AutoClearPreviousOnWorldLoad,
            isOn => UpdateAndCommitProfile(p => p with
            {
                Safety = p.Safety with { AutoClearPreviousOnWorldLoad = isOn }
            }, isOn ? "Clean Slate on world load enabled." : "Clean Slate on world load disabled."),
            () => _isSyncingControls);

        _autoDeploySupportCheckTab3 = DeclarativeUiBuilder.CreateCheckBox(
            "Auto-Deploy Valkyrie-1 & Battle Loadout on World Start",
            _draftProfile.Safety.AutoDeploySupportOnWorldStart,
            isOn => UpdateAndCommitProfile(p => p with
            {
                Safety = p.Safety with { AutoDeploySupportOnWorldStart = isOn }
            }, isOn ? "Auto-support on world start enabled." : "Auto-support on world start disabled."),
            () => _isSyncingControls);

        pacingStack.Children.Add(_wavesEnabledCheck);
        pacingStack.Children.Add(_waveIntervalSlider.Row);
        pacingStack.Children.Add(new Border
        {
            Height = 1,
            Background = InGameTheme.BorderSubtle,
            Margin = new Thickness(0, 4)
        });
        pacingStack.Children.Add(_standaloneVoiceCheck);
        pacingStack.Children.Add(_autoClearLoadCheckTab3);
        pacingStack.Children.Add(_autoDeploySupportCheckTab3);

        var rightCard = DeclarativeUiBuilder.CreateCard(
            "Wave Pacing, Voice & Session Hygiene",
            "Control automatic waves, announcer vocals, and clean-slate startup behavior.",
            pacingStack);
        Grid.SetColumn(rightCard, 2);
        twoCol.Children.Add(rightCard);

        return new ScrollViewer
        {
            Content = twoCol,
            Padding = new Thickness(0, 0, 12, 0)
        };
    }

    private Border BuildFooter()
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto")
        };

        _footerStatusText = new TextBlock
        {
            Text = "Ready — changes apply live and sync with active-profile.json.",
            FontFamily = InGameTheme.UiFontFamily,
            FontSize = InGameTheme.FontBody,
            FontWeight = FontWeight.Normal,
            Foreground = InGameTheme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(_footerStatusText, 0);
        grid.Children.Add(_footerStatusText);

        var hintText = new TextBlock
        {
            Text = "F3 Menu · Ctrl+Alt+F8 WAR DEMO · F9 Preset · F10 Valkyrie-1 · F12 Reset · Esc Close",
            FontFamily = InGameTheme.UiFontFamily,
            FontSize = InGameTheme.FontSubtitle,
            FontWeight = FontWeight.Normal,
            Foreground = InGameTheme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0)
        };
        Grid.SetColumn(hintText, 1);
        grid.Children.Add(hintText);

        return new Border
        {
            Background = InGameTheme.FooterBackground,
            BorderBrush = InGameTheme.BorderSubtle,
            BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(0, 0, 10, 10),
            Padding = new Thickness(20, 12),
            Child = grid
        };
    }

    private void SelectTab(int index)
    {
        _selectedTabIndex = Math.Clamp(index, 0, Math.Max(0, _tabContents.Length - 1));
        for (var i = 0; i < _tabContents.Length; i++)
        {
            _tabContents[i].IsVisible = i == _selectedTabIndex;
        }

        for (var i = 0; i < _tabButtons.Length; i++)
        {
            DeclarativeUiBuilder.ApplyButtonTone(
                _tabButtons[i],
                i == _selectedTabIndex ? TacticalButtonTone.ActiveTab : TacticalButtonTone.InactiveTab);
        }
    }

    private void ApplyHealthTier(int tier)
    {
        var (hp, dmgMult, regen, medHeal, medCd, jetCap, label) = tier switch
        {
            1 => (300.0, 0.55, 8.0, 225.0, 6.0, 180.0, "More Extra Health (300 HP · 45% Armor · 8 HP/s Regen)"),
            2 => (650.0, 0.22, 20.0, 450.0, 3.0, 300.0, "Max Extra Health (650 HP · 78% Armor · 20 HP/s Regen)"),
            _ => (100.0, 1.0, 0.0, 100.0, 10.0, 100.0, "No Extra Health (Vanilla 100 HP · 1.0x Damage · 0 Regen)")
        };

        UpdateAndCommitProfile(p => p with
        {
            Player = p.Player with
            {
                MaxHealth = StatSetting.Fixed(hp),
                DamageTakenMultiplier = StatSetting.Fixed(dmgMult),
                HealthRegenPerSecond = StatSetting.Fixed(regen),
                MedkitHealAmount = StatSetting.Fixed(medHeal),
                MedkitCooldownSeconds = StatSetting.Fixed(medCd),
                JetpackFuelCapacity = StatSetting.Fixed(jetCap)
            }
        }, $"Player Buff Tier -> {label}");
    }

    private void UpdateAndCommitProfile(Func<CombatDirectorProfile, CombatDirectorProfile> mutator, string statusMessage)
    {
        _draftProfile = mutator(_draftProfile);
        CommitDraftProfile(statusMessage);
    }

    private void ScheduleDraftUpdate(Func<CombatDirectorProfile, CombatDirectorProfile> mutator)
    {
        _draftProfile = mutator(_draftProfile);
        _hasPendingSliderCommit = true;
        _sliderCommitTimer ??= CreateSliderCommitTimer();
        _sliderCommitTimer.Stop();
        _sliderCommitTimer.Start();
    }

    private void CommitDraftProfile(string? successOverride)
    {
        var (ok, message) = _controller.ApplyProfile(_draftProfile, persistToDisk: true);
        _draftProfile = _controller.GetCurrentProfile();
        SyncControlsFromProfile(_draftProfile);
        SetFooterStatus(ok ? (successOverride ?? message) : message, ok);
        RefreshLiveStatus();
    }

    private void OnApplySelectedPreset()
    {
        var idx = _presetCombo.SelectedIndex;
        if (idx < 0 || idx >= _presets.Count)
        {
            return;
        }

        var chosen = _presets[idx];
        // Preserve player's chosen Health/Armor Buff Tier and Safety toggles across preset switches
        // so selecting an enemy preset never overrides the player's explicit survivability choice.
        var merged = chosen with
        {
            Player = chosen.Player with
            {
                MaxHealth = _draftProfile.Player.MaxHealth,
                DamageTakenMultiplier = _draftProfile.Player.DamageTakenMultiplier,
                HealthRegenPerSecond = _draftProfile.Player.HealthRegenPerSecond
            },
            Safety = chosen.Safety with
            {
                AllowInCreativeWorlds = _draftProfile.Safety.AllowInCreativeWorlds,
                AutoClearPreviousOnWorldLoad = _draftProfile.Safety.AutoClearPreviousOnWorldLoad,
                AutoDeploySupportOnWorldStart = _draftProfile.Safety.AutoDeploySupportOnWorldStart
            }
        };

        _draftProfile = merged;
        CommitDraftProfile(null);
    }

    private void OnToggleWarDemo()
    {
        var status = _controller.CaptureLiveStatus();
        var action = status.IsWarDemoActive
            ? BridgeProtocolConstants.Actions.StopWarDemo
            : BridgeProtocolConstants.Actions.StartWarDemo;
        RunAction(action);
        _draftProfile = _controller.GetCurrentProfile();
        SyncControlsFromProfile(_draftProfile);
    }

    private void OnClearAllPrevious()
    {
        var (ok, message) = _controller.ClearAllPrevious();
        SetFooterStatus(message, ok);
        RefreshLiveStatus();
    }

    private void OnResetToVanilla()
    {
        var (ok, message) = _controller.ResetToVanilla();
        _draftProfile = _controller.GetCurrentProfile();
        SyncControlsFromProfile(_draftProfile);
        SetFooterStatus(message, ok);
        RefreshLiveStatus();
    }

    private void OnToggleWingman()
    {
        var (ok, message) = _controller.ToggleWingman();
        _draftProfile = _controller.GetCurrentProfile();
        SyncControlsFromProfile(_draftProfile);
        SetFooterStatus(message, ok);
        RefreshLiveStatus();
    }

    private void RunAction(string actionName, JsonElement? parameters = null)
    {
        var (ok, message) = _controller.ExecuteAction(actionName, parameters);
        SetFooterStatus(message, ok);
        RefreshLiveStatus();
    }

    private void SyncControlsFromProfile(CombatDirectorProfile profile)
    {
        if (_tabContents.Length == 0)
        {
            return;
        }

        _isSyncingControls = true;
        try
        {
            // Match preset dropdown
            var presetIndex = -1;
            for (var i = 0; i < _presets.Count; i++)
            {
                if (string.Equals(_presets[i].PresetId, profile.PresetId, StringComparison.OrdinalIgnoreCase))
                {
                    presetIndex = i;
                    break;
                }
            }

            if (presetIndex >= 0 && _presetCombo.SelectedIndex != presetIndex)
            {
                _presetCombo.SelectedIndex = presetIndex;
            }

            // Health tier buttons
            var hp = profile.Player.MaxHealth.RepresentativeValue;
            var dmgTaken = profile.Player.DamageTakenMultiplier.RepresentativeValue;
            var regen = profile.Player.HealthRegenPerSecond.RepresentativeValue;
            var activeTier = hp <= 125.0 ? 0 : hp <= 450.0 ? 1 : 2;
            DeclarativeUiBuilder.ApplyButtonTone(_tierNoneButton, activeTier == 0 ? TacticalButtonTone.Primary : TacticalButtonTone.Neutral);
            DeclarativeUiBuilder.ApplyButtonTone(_tierMoreButton, activeTier == 1 ? TacticalButtonTone.Success : TacticalButtonTone.Neutral);
            DeclarativeUiBuilder.ApplyButtonTone(_tierMaxButton, activeTier == 2 ? TacticalButtonTone.Warning : TacticalButtonTone.Neutral);
            var armorPct = Math.Clamp((int)Math.Round((1.0 - dmgTaken) * 100.0), 0, 99);
            _tierStatsSummary.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"Active Suit: {hp:0} HP · {armorPct}% Damage Reduction ({dmgTaken:0.00}x dmg) · {regen:0.#} HP/s Regen");

            // Tab 1 toggles & loadout
            _sniperCheck.IsChecked = profile.SniperRifle.Enabled;
            _zeroCratersCheck.IsChecked = profile.Grenades.DisableVoxelCraterDamage;
            _allowCreativeCheck.IsChecked = profile.Safety.AllowInCreativeWorlds;
            _autoDeploySupportCheckTab1.IsChecked = profile.Safety.AutoDeploySupportOnWorldStart;
            _autoClearLoadCheckTab1.IsChecked = profile.Safety.AutoClearPreviousOnWorldLoad;

            var loadout = profile.Player.Loadout;
            _grantOnWingmanCheck.IsChecked = loadout.GrantOnWingmanSpawn;
            _rifleCheck.IsChecked = loadout.IncludeRifle;
            _pistolCheck.IsChecked = loadout.IncludePistol;
            _rocketCheck.IsChecked = loadout.IncludeRocketLauncher;
            _rifleAmmoSlider.SetValueSilently(loadout.RifleAmmoCount);
            _pistolAmmoSlider.SetValueSilently(loadout.PistolAmmoCount);
            _rocketAmmoSlider.SetValueSilently(loadout.RocketAmmoCount);
            _fragSlider.SetValueSilently(loadout.FragGrenadeCount);
            _flashSlider.SetValueSilently(loadout.FlashbangCount);
            _medkitSlider.SetValueSilently(loadout.IncludeMedkits ? loadout.MedkitCount : 0);
            _batterySlider.SetValueSilently(loadout.IncludeSuitBatteries ? loadout.SuitBatteryCount : 0);
            _fuelSlider.SetValueSilently(loadout.IncludeJetpackFuel ? loadout.JetpackFuelCount : 0);

            // Tab 3 NPC spawn counts & pacing
            _squadSizeSlider.SetValueSilently(profile.Npc.SquadSize.RepresentativeValue);
            _maxActiveNpcsSlider.SetValueSilently(profile.Safety.MaxActivePluginNpcs);
            _boatmanMixSlider.SetValueSilently(profile.Npc.BoatmanRatioPercent.RepresentativeValue);
            _jetpackMixSlider.SetValueSilently(profile.Npc.JetpackRatioPercent.RepresentativeValue);
            _enemyHpSlider.SetValueSilently(profile.Npc.HealthMultiplier.RepresentativeValue);
            _wavesEnabledCheck.IsChecked = profile.Modes.Waves.Enabled;
            _waveIntervalSlider.SetValueSilently(profile.Modes.Waves.IntervalMinutes.RepresentativeValue);
            _standaloneVoiceCheck.IsChecked = profile.Audio.EnableWindowsTtsRadioAnnouncer || profile.Audio.EnableSwatWingmanComms;
            _autoClearLoadCheckTab3.IsChecked = profile.Safety.AutoClearPreviousOnWorldLoad;
            _autoDeploySupportCheckTab3.IsChecked = profile.Safety.AutoDeploySupportOnWorldStart;
        }
        finally
        {
            _isSyncingControls = false;
        }
    }

    private void RefreshLiveStatus()
    {
        if (_tabContents.Length == 0)
        {
            return;
        }

        var live = _controller.CaptureLiveStatus();

        // Sync if an external caller (WPF app or hotkey) updated the profile while menu is open
        var currentProfile = _controller.GetCurrentProfile();
        if (!_hasPendingSliderCommit && !ReferenceEquals(_draftProfile, currentProfile))
        {
            _draftProfile = currentProfile;
            SyncControlsFromProfile(_draftProfile);
        }

        _threatBadgeText.Text = $"Threat {live.ThreatScore}/100 · {live.ThreatCodename}";
        _threatBadgeBorder.Background = live.ThreatScore >= 70
            ? InGameTheme.BadgeBgDanger
            : live.ThreatScore >= 35
                ? InGameTheme.BadgeBgWarning
                : InGameTheme.BadgeBgDark;

        if (!live.InWorld)
        {
            _statusBadgeText.Text = "Main Menu";
            _statusBadgeBorder.Background = InGameTheme.BadgeBgDark;
            _statusBadgeText.Foreground = InGameTheme.TextSecondary;
        }
        else if (live.IsBlockedByCreativeMode)
        {
            _statusBadgeText.Text = "Creative (Paused)";
            _statusBadgeBorder.Background = InGameTheme.BadgeBgWarning;
            _statusBadgeText.Foreground = InGameTheme.AccentAmber;
        }
        else
        {
            var wingmanStr = live.ActiveWingmenCount > 0 ? $" · Wingman {live.ActiveWingmenCount}" : string.Empty;
            var waveStr = live.CurrentWaveNumber > 0 ? $" · Wave {live.CurrentWaveNumber}" : string.Empty;
            _statusBadgeText.Text = $"Hostiles {live.HostilesAlive}{waveStr}{wingmanStr}";
            _statusBadgeBorder.Background = live.HostilesAlive > 0 ? InGameTheme.BadgeBgDanger : InGameTheme.BadgeBgSuccess;
            _statusBadgeText.Foreground = live.HostilesAlive > 0 ? InGameTheme.AccentRed : InGameTheme.AccentGreen;
        }

        // WAR DEMO button live state
        if (live.IsWarDemoActive)
        {
            var stageLabel = live.WarDemoStage > 0
                ? $"Cancel WAR DEMO ({live.WarDemoStage}/{live.WarDemoTotalStages})"
                : live.WarDemoCountdownSeconds.HasValue
                    ? $"Cancel WAR DEMO ({live.WarDemoCountdownSeconds}s)"
                    : "Cancel WAR DEMO";
            DeclarativeUiBuilder.SetButtonText(_warDemoButton, stageLabel);
            DeclarativeUiBuilder.ApplyButtonTone(_warDemoButton, TacticalButtonTone.Danger);
        }
        else
        {
            DeclarativeUiBuilder.SetButtonText(_warDemoButton, "Launch WAR DEMO");
            DeclarativeUiBuilder.ApplyButtonTone(_warDemoButton, TacticalButtonTone.Success);
        }

        // 360° Surround Explosions live state
        if (live.IsSurroundExplosionsActive)
        {
            var rem = live.SurroundExplosionsRemainingSeconds.HasValue
                ? $" ({live.SurroundExplosionsRemainingSeconds}s)"
                : string.Empty;
            DeclarativeUiBuilder.SetButtonText(_surroundExplosionsButton, $"Stop 360° Explosions{rem}");
            DeclarativeUiBuilder.ApplyButtonTone(_surroundExplosionsButton, TacticalButtonTone.Danger);
        }
        else
        {
            DeclarativeUiBuilder.SetButtonText(_surroundExplosionsButton, "Activate 360° Explosions");
            DeclarativeUiBuilder.ApplyButtonTone(_surroundExplosionsButton, TacticalButtonTone.Warning);
        }

        // Night Vision live state
        DeclarativeUiBuilder.SetButtonText(
            _nightVisionButton,
            live.IsNightVisionActive ? "Suit Night Vision: ON" : "Toggle Suit Night Vision");
        DeclarativeUiBuilder.ApplyButtonTone(
            _nightVisionButton,
            live.IsNightVisionActive ? TacticalButtonTone.Success : TacticalButtonTone.Primary);

        // Meltdown live state
        if (live.IsEvacuationActive && live.EvacuationCountdownSeconds.HasValue)
        {
            DeclarativeUiBuilder.SetButtonText(
                _meltdownStartButton,
                $"Meltdown Active ({(int)Math.Ceiling(live.EvacuationCountdownSeconds.Value)}s)");
        }
        else
        {
            DeclarativeUiBuilder.SetButtonText(_meltdownStartButton, "Start Reactor Meltdown");
        }

        // Valkyrie-1 live state
        if (live.ActiveWingmenCount > 0)
        {
            DeclarativeUiBuilder.SetButtonText(_wingmanToggleButton, $"Dismiss Valkyrie-1 ({live.ActiveWingmenCount})");
            DeclarativeUiBuilder.ApplyButtonTone(_wingmanToggleButton, TacticalButtonTone.Warning);
        }
        else
        {
            DeclarativeUiBuilder.SetButtonText(_wingmanToggleButton, "Deploy Valkyrie-1");
            DeclarativeUiBuilder.ApplyButtonTone(_wingmanToggleButton, TacticalButtonTone.Success);
        }

        _requisitionBalanceText.Text = $"Requisition Points Available: {live.RequisitionPoints} RP";
    }

    private void SetFooterStatus(string message, bool ok)
    {
        _footerStatusText.Text = message;
        _footerStatusText.Foreground = ok ? InGameTheme.AccentGreen : InGameTheme.AccentRed;
    }

    private static JsonElement ParseJson(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        return doc.RootElement.Clone();
    }
}
