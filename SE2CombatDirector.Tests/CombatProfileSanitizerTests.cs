using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Validation;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class CombatProfileSanitizerTests
{
    [Fact]
    public void Sanitize_NullProfile_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => CombatProfileSanitizer.Sanitize(null!));
    }

    [Fact]
    public void Sanitize_PreservesHighUserValues_WithoutGameplayHardCaps_PerD7()
    {
        var custom = new CombatDirectorProfile
        {
            PresetId = "extreme-custom",
            ProfileName = "Extreme Custom",
            Npc = new NpcCombatSettings
            {
                SightRangeMeters = StatSetting.Fixed(2500.0),
                EngagementRangeMeters = StatSetting.Fixed(1200.0),
                HealthMultiplier = StatSetting.Random(5.0, 25.0),
                SquadSize = StatSetting.Fixed(50.0)
            },
            Player = new PlayerCombatSettings
            {
                MaxHealth = StatSetting.Fixed(10000.0),
                BulletDamageVsNpcMultiplier = StatSetting.Fixed(15.0)
            },
            SniperRifle = new SniperRifleSettings
            {
                Enabled = true,
                RangeMeters = StatSetting.Fixed(1800.0),
                ScopeZoomMultiplier = StatSetting.Fixed(12.0)
            },
            Modes = new CombatModesSettings
            {
                Boss = new BossSettings
                {
                    Enabled = true,
                    BossHealth = StatSetting.Fixed(250000.0)
                }
            }
        };

        var result = CombatProfileSanitizer.SanitizeWithReport(custom);

        Assert.Empty(result.Warnings);
        Assert.Equal(2500.0, result.Profile.Npc.SightRangeMeters.Value);
        Assert.Equal(1200.0, result.Profile.Npc.EngagementRangeMeters.Value);
        Assert.Equal(25.0, result.Profile.Npc.HealthMultiplier.Max);
        Assert.Equal(50.0, result.Profile.Npc.SquadSize.Value);
        Assert.Equal(10000.0, result.Profile.Player.MaxHealth.Value);
        Assert.Equal(15.0, result.Profile.Player.BulletDamageVsNpcMultiplier.Value);
        Assert.Equal(1800.0, result.Profile.SniperRifle.RangeMeters.Value);
        Assert.Equal(12.0, result.Profile.SniperRifle.ScopeZoomMultiplier.Value);
        Assert.Equal(250000.0, result.Profile.Modes.Boss.BossHealth.Value);
    }

    [Fact]
    public void Sanitize_FixesNonFiniteNegativesAndInvertedMinMax()
    {
        var dirty = new CombatDirectorProfile
        {
            PresetId = "  ",
            ProfileName = "",
            Npc = new NpcCombatSettings
            {
                SightRangeMeters = new StatSetting { Mode = StatSettingMode.Random, Value = 500.0, Min = 200.0, Max = 80.0 },
                FieldOfViewDegrees = StatSetting.Fixed(540.0),
                ReactionTimeSeconds = StatSetting.Fixed(double.NaN),
                BoatmanRatioPercent = StatSetting.Fixed(150.0),
                HealthMultiplier = StatSetting.Fixed(-3.0)
            },
            Player = new PlayerCombatSettings
            {
                MaxHealth = StatSetting.Fixed(0.0),
                DamageTakenMultiplier = StatSetting.Fixed(double.PositiveInfinity)
            },
            SniperRifle = new SniperRifleSettings
            {
                ScopeZoomMultiplier = StatSetting.Fixed(0.2)
            },
            Loot = new LootDropSettings
            {
                AmmoMinStack = 8,
                AmmoMaxStack = 2,
                ConsumableNoItemProbability = 1.8,
                ConsumableMinPicks = -2,
                ConsumableMaxPicks = -1
            }
        };

        var result = CombatProfileSanitizer.SanitizeWithReport(dirty);
        var p = result.Profile;

        Assert.NotEmpty(result.Warnings);
        Assert.Equal("custom", p.PresetId);
        Assert.Equal("Custom Profile", p.ProfileName);
        Assert.Equal(80.0, p.Npc.SightRangeMeters.Min);
        Assert.Equal(200.0, p.Npc.SightRangeMeters.Max);
        Assert.InRange(p.Npc.SightRangeMeters.Value, 80.0, 200.0);
        Assert.Equal(360.0, p.Npc.FieldOfViewDegrees.Value);
        Assert.Equal(0.3, p.Npc.ReactionTimeSeconds.Value);
        Assert.Equal(100.0, p.Npc.BoatmanRatioPercent.Value);
        Assert.Equal(0.05, p.Npc.HealthMultiplier.Value);
        Assert.Equal(1.0, p.Player.MaxHealth.Value);
        Assert.Equal(1.0, p.Player.DamageTakenMultiplier.Value);
        Assert.Equal(1.0, p.SniperRifle.ScopeZoomMultiplier.Value);
        Assert.Equal(2, p.Loot.AmmoMinStack);
        Assert.Equal(8, p.Loot.AmmoMaxStack);
        Assert.Equal(1.0, p.Loot.ConsumableNoItemProbability);
        Assert.Equal(0, p.Loot.ConsumableMinPicks);
        Assert.Equal(0, p.Loot.ConsumableMaxPicks);
    }

    [Fact]
    public void Sanitize_EnforcesD5PerformanceCapsAndP0_15FragNoGoFlag()
    {
        var unsafeProfile = new CombatDirectorProfile
        {
            Grenades = new GrenadeSettings
            {
                EnableNpcFragSubstitute = true,
                EnableNpcFlashbangSubstitute = true
            },
            Safety = new SafetyGuardSettings
            {
                MaxActivePluginNpcs = 250,
                AutoDespawnDistanceMeters = 100.0,
                MaxSpawnsPerFrame = 10,
                BaseDetectionRadiusMeters = 5.0
            }
        };

        var result = CombatProfileSanitizer.SanitizeWithReport(unsafeProfile);

        Assert.False(result.Profile.Grenades.EnableNpcFragSubstitute);
        Assert.False(result.Profile.Grenades.IsNpcFragSubstituteSupported);
        Assert.True(result.Profile.Grenades.EnableNpcFlashbangSubstitute);
        Assert.Equal(BridgeProtocolConstants.MaxActiveNpcCap, result.Profile.Safety.MaxActivePluginNpcs);
        Assert.Equal(BridgeProtocolConstants.MinAutoDespawnDistanceMeters, result.Profile.Safety.AutoDespawnDistanceMeters);
        Assert.Equal(BridgeProtocolConstants.MaxSpawnsPerFrame, result.Profile.Safety.MaxSpawnsPerFrame);
        Assert.Equal(50.0, result.Profile.Safety.BaseDetectionRadiusMeters);
        Assert.Contains(result.Warnings, w => w.Contains("P0-15", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Sanitize_ClampsPhase6VisibleRangeBossCooldownSupplyDropsAndGrenadeScatter()
    {
        var dirty = new CombatDirectorProfile
        {
            Npc = new NpcCombatSettings
            {
                MaxVisibleEngagementMeters = 10.0,
                TargetPriorities = null!
            },
            Grenades = new GrenadeSettings
            {
                SimulatedExplosionScatterMeters = StatSetting.Random(0.2, 100.0)
            },
            Modes = new CombatModesSettings
            {
                Boss = new BossSettings
                {
                    RocketCooldownSeconds = StatSetting.Fixed(0.2)
                },
                SupplyDrops = new SupplyDropSettings
                {
                    Enabled = true,
                    IntervalMinutes = StatSetting.Fixed(0.05),
                    SignalHoverHeightMeters = 60.0,
                    NpcContestRadiusMeters = 900.0,
                    DropMinDistanceMeters = 120.0,
                    DropMaxDistanceMeters = 40.0
                }
            }
        };

        var result = CombatProfileSanitizer.SanitizeWithReport(dirty);
        var p = result.Profile;

        Assert.NotEmpty(result.Warnings);
        Assert.Equal(40.0, p.Npc.MaxVisibleEngagementMeters);
        Assert.NotNull(p.Npc.TargetPriorities);
        Assert.Equal(1.5, p.Grenades.SimulatedExplosionScatterMeters.Min);
        Assert.Equal(40.0, p.Grenades.SimulatedExplosionScatterMeters.Max);
        Assert.Equal(1.5, p.Modes.Boss.RocketCooldownSeconds.Value);
        Assert.Equal(0.25, p.Modes.SupplyDrops.IntervalMinutes.Value);
        Assert.Equal(25.0, p.Modes.SupplyDrops.SignalHoverHeightMeters);
        Assert.Equal(350.0, p.Modes.SupplyDrops.NpcContestRadiusMeters);
        Assert.Equal(40.0, p.Modes.SupplyDrops.DropMinDistanceMeters);
        Assert.Equal(120.0, p.Modes.SupplyDrops.DropMaxDistanceMeters);
    }

    [Fact]
    public void Sanitize_ClampsExplosionRadiusVoxelHardnessAndMaxGrenadesPerNpc()
    {
        var dirty = new CombatDirectorProfile
        {
            Grenades = new GrenadeSettings
            {
                MaxGrenadesPerNpc = 99,
                SimulatedGrenadeExplosionRadiusMeters = 10.0,
                GrenadeMaxVoxelHardness = -3,
                ExplosionRadiusScale = 0.01,
                MaxRocketVoxelHardness = 25
            }
        };

        var result = CombatProfileSanitizer.SanitizeWithReport(dirty);
        var g = result.Profile.Grenades;

        Assert.Equal(20, g.MaxGrenadesPerNpc);
        Assert.Equal(4.0, g.SimulatedGrenadeExplosionRadiusMeters);
        Assert.Equal(0, g.GrenadeMaxVoxelHardness);
        Assert.Equal(0.10, g.ExplosionRadiusScale);
        Assert.Equal(10, g.MaxRocketVoxelHardness);
        Assert.Equal(5, result.Warnings.Count);

        var defaults = new GrenadeSettings();
        Assert.False(defaults.DisableGrenadeVoxelDamage);
        Assert.False(defaults.DisableVoxelCraterDamage);
        Assert.Equal(1.5, defaults.SimulatedGrenadeExplosionRadiusMeters);
        Assert.Equal(6, defaults.GrenadeMaxVoxelHardness);
        Assert.Equal(5, defaults.MaxGrenadesPerNpc);
        Assert.Equal(1.0, defaults.ExplosionRadiusScale);
        Assert.Equal(10, defaults.MaxRocketVoxelHardness);
    }

    [Fact]
    public void Sanitize_ClampsPhase8PreAmbushSilenceAndRadioCooldown()
    {
        var dirty = new CombatDirectorProfile
        {
            Audio = new TacticalAudioSettings
            {
                PreAmbushSilenceSeconds = 0.2,
                RadioCalloutCooldownSeconds = 99.0
            }
        };

        var result = CombatProfileSanitizer.SanitizeWithReport(dirty);
        Assert.Equal(2.0, result.Profile.Audio.PreAmbushSilenceSeconds);
        Assert.Equal(30.0, result.Profile.Audio.RadioCalloutCooldownSeconds);
        Assert.Equal(2, result.Warnings.Count);
    }

    [Fact]
    public void Sanitize_ValidatesDeadNpcCleanupModeAndSupplyDropSingleBurnSeconds()
    {
        var defaults = new CombatDirectorProfile();
        Assert.Equal(DeadNpcCleanupMode.Off, defaults.Safety.DeadNpcCleanup);
        Assert.Equal(90.0, defaults.Modes.SupplyDrops.FireBurnDurationSeconds);
        Assert.Equal(DeadNpcCleanupMode.Off, SE2CombatDirector.Contracts.Presets.BuiltInCombatPresets.VanillaStandard.Safety.DeadNpcCleanup);
        Assert.Equal(DeadNpcCleanupMode.Every30Seconds, SE2CombatDirector.Contracts.Presets.BuiltInCombatPresets.EagleEyePatrol.Safety.DeadNpcCleanup);

        var dirty = new CombatDirectorProfile
        {
            Modes = new CombatModesSettings
            {
                SupplyDrops = new SupplyDropSettings
                {
                    FireBurnDurationSeconds = 2.0
                }
            },
            Safety = new SafetyGuardSettings
            {
                DeadNpcCleanup = (DeadNpcCleanupMode)999
            }
        };

        var result = CombatProfileSanitizer.SanitizeWithReport(dirty);
        Assert.Equal(10.0, result.Profile.Modes.SupplyDrops.FireBurnDurationSeconds);
        Assert.Equal(DeadNpcCleanupMode.Every30Seconds, result.Profile.Safety.DeadNpcCleanup);
        Assert.Equal(2, result.Warnings.Count);
    }

    [Fact]
    public void Sanitize_ClampsAndSwapsSurroundExplosionTestIntervalSeconds()
    {
        var defaults = new GrenadeSettings();
        Assert.Equal(StatSettingMode.Random, defaults.SurroundExplosionTestIntervalSeconds.Mode);
        Assert.Equal(0.5, defaults.SurroundExplosionTestIntervalSeconds.Min);
        Assert.Equal(3.0, defaults.SurroundExplosionTestIntervalSeconds.Max);

        var dirty = new CombatDirectorProfile
        {
            Grenades = new GrenadeSettings
            {
                SurroundExplosionTestIntervalSeconds = new StatSetting
                {
                    Mode = StatSettingMode.Random,
                    Value = 20.0,
                    Min = 25.0,
                    Max = 0.1
                }
            }
        };

        var result = CombatProfileSanitizer.SanitizeWithReport(dirty);
        var sanitized = result.Profile.Grenades.SurroundExplosionTestIntervalSeconds;
        Assert.Equal(StatSettingMode.Random, sanitized.Mode);
        Assert.Equal(0.5, sanitized.Min);
        Assert.Equal(15.0, sanitized.Max);
        Assert.InRange(sanitized.Value, 0.5, 15.0);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void Sanitize_ClampsMeltdownSettingsAndPlayerBattleLoadoutCounts()
    {
        var defaults = new CombatDirectorProfile();
        Assert.Equal(45.0, defaults.Operations.Evacuation.MeltdownBlastRadiusMeters);
        Assert.Equal(MeltdownDetonationPlacement.BelowGround, defaults.Operations.Evacuation.DetonationPlacement);
        Assert.Equal(4.0, defaults.Operations.Evacuation.SubsurfaceDepthMeters);
        Assert.Equal(MeltdownCenterMode.PlayerActivationPosition, defaults.Operations.Evacuation.CoreCenterMode);
        Assert.True(defaults.Operations.Evacuation.SpawnFalloutWindstormOnDetonation);

        var defaultLoadout = defaults.Player.Loadout;
        Assert.True(defaultLoadout.GrantOnWingmanSpawn);
        Assert.False(defaultLoadout.AutoGrantStartingGear);
        Assert.True(defaultLoadout.IncludeRifle);
        Assert.Equal(5, defaultLoadout.RifleAmmoCount);
        Assert.True(defaultLoadout.IncludeMedkits);
        Assert.Equal(1, defaultLoadout.MedkitCount);
        Assert.True(defaultLoadout.IncludeSuitBatteries);
        Assert.Equal(1, defaultLoadout.SuitBatteryCount);
        Assert.True(defaultLoadout.IncludeJetpackFuel);
        Assert.Equal(1, defaultLoadout.JetpackFuelCount);

        var dirty = new CombatDirectorProfile
        {
            Player = new PlayerCombatSettings
            {
                Loadout = new PlayerLoadoutSettings
                {
                    RifleAmmoCount = 999,
                    PistolAmmoCount = -5,
                    RocketAmmoCount = 50,
                    FragGrenadeCount = 40,
                    FlashbangCount = -2,
                    MedkitCount = 100,
                    SuitBatteryCount = -1,
                    JetpackFuelCount = 99
                }
            },
            Operations = new WorldOperationsSettings
            {
                Evacuation = new EmergencyEvacuationSettings
                {
                    MeltdownBlastRadiusMeters = 500.0,
                    SubsurfaceDepthMeters = 0.1,
                    DetonationPlacement = (MeltdownDetonationPlacement)99,
                    CoreCenterMode = (MeltdownCenterMode)99
                }
            }
        };

        var result = CombatProfileSanitizer.SanitizeWithReport(dirty);
        var l = result.Profile.Player.Loadout;
        Assert.Equal(30, l.RifleAmmoCount);
        Assert.Equal(0, l.PistolAmmoCount);
        Assert.Equal(15, l.RocketAmmoCount);
        Assert.Equal(10, l.FragGrenadeCount);
        Assert.Equal(0, l.FlashbangCount);
        Assert.Equal(20, l.MedkitCount);
        Assert.Equal(0, l.SuitBatteryCount);
        Assert.Equal(20, l.JetpackFuelCount);

        var e = result.Profile.Operations.Evacuation;
        Assert.Equal(80.0, e.MeltdownBlastRadiusMeters);
        Assert.Equal(1.0, e.SubsurfaceDepthMeters);
        Assert.Equal(MeltdownDetonationPlacement.BelowGround, e.DetonationPlacement);
        Assert.Equal(MeltdownCenterMode.PlayerActivationPosition, e.CoreCenterMode);
        Assert.NotEmpty(result.Warnings);
    }
}
