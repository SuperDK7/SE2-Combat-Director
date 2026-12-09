using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Validation;

namespace SE2CombatDirector.Contracts.Presets;

/// <summary>
/// Built-in Combat Director profiles from Section 7.1 of the Master Plan, plus loot-tier preset application
/// and deterministic/seeded Complete Chaos encounter rolling.
/// </summary>
public static class BuiltInCombatPresets
{
    public const string VanillaStandardId = "vanilla-standard";
    public const string EagleEyePatrolId = "eagle-eye-patrol";
    public const string RifleParityMaxId = "rifle-parity-max";
    public const string GhostReconOverwatchId = "ghost-recon-overwatch";
    public const string BoatmanShockBattalionId = "boatman-shock-battalion";
    public const string VerdureSiegeProtocolId = "verdure-siege-protocol";
    public const string ProtocolRamboId = "protocol-rambo";
    public const string CompleteChaosId = "complete-chaos";
    public const string SpecOpsNightInfiltrationId = "spec-ops-night-infiltration";
    public const string PlanetaryConvoyOutpostWarId = "planetary-convoy-outpost-war";
    public const string NemesisUprisingId = "nemesis-uprising";
    public const string OmegaBaseEvacuationId = "omega-base-evacuation";
    public const string WarDemoId = "war-demo";

    private static readonly SafetyGuardSettings CombatSafetyDefaults = new()
    {
        DeadNpcCleanup = DeadNpcCleanupMode.Every30Seconds
    };

    private static readonly WorldOperationsSettings CombatOperationsDefaults = new()
    {
        GridCapture = new GridCaptureSettings { EnableOffensiveGridCapture = true },
        BaseEscalation = new BaseSiegeEscalationSettings { Enabled = true }
    };

    public static CombatDirectorProfile VanillaStandard { get; } = new()
    {
        PresetId = VanillaStandardId,
        ProfileName = "Vanilla Standard",
        Description = "Unmodified Space Engineers 2 combat defaults (60 m vision, 1x HP, vanilla loot, directors off).",
        Loot = CreateLootPreset(LootPresetMode.Vanilla),
        Grenades = new GrenadeSettings
        {
            DisableGrenadeVoxelDamage = false,
            GrenadeMaxVoxelHardness = 6,
            DisableJetpackExplosionVoxelDamage = false
        },
        Operations = new WorldOperationsSettings
        {
            GridCapture = new GridCaptureSettings { EnableOffensiveGridCapture = false },
            BaseEscalation = new BaseSiegeEscalationSettings { Enabled = false }
        },
        Safety = new SafetyGuardSettings
        {
            DeadNpcCleanup = DeadNpcCleanupMode.Off
        },
        Audio = new TacticalAudioSettings
        {
            MusicMode = CombatMusicMode.VanillaDefault,
            EnableEnhancedNpcVoiceBarks = false,
            EnableCompanionRadioComms = false,
            EnableWindowsTtsRadioAnnouncer = false,
            EnableInGameComputerSuitVocals = false,
            EnableOrdnanceInboundWarnings = false,
            EnableSwatWingmanComms = false,
            EnablePreAmbushEerieSilence = false,
            EnableNightStalkerSpatialAudio = false,
            EnablePeacefulAmbientSoundscape = false
        }
    };

    public static CombatDirectorProfile EagleEyePatrol { get; } = CombatProfileSanitizer.Sanitize(new CombatDirectorProfile
    {
        PresetId = EagleEyePatrolId,
        ProfileName = "Eagle-Eye Patrol (+25 m)",
        Description = "Lightly sharper patrols: 85 m sight, 1-3 squad size, 1 Boatman per 8, 1-1.5x HP, smarter cover, 60 m squad alert, Generous loot.",
        Npc = new NpcCombatSettings
        {
            SightRangeMeters = StatSetting.Fixed(85.0),
            EngagementRangeMeters = StatSetting.Fixed(65.0),
            SquadSize = StatSetting.Random(1.0, 3.0),
            BoatmanRatioPercent = StatSetting.Fixed(12.5),
            HealthMultiplier = StatSetting.Random(1.0, 1.5),
            EnableExtraSpawns = true,
            SmarterTactics = true,
            CoverWaitMultiplier = StatSetting.Fixed(0.75),
            SquadAlertRadiusMeters = StatSetting.Fixed(60.0)
        },
        Loot = CreateLootPreset(LootPresetMode.Generous),
        Grenades = CreateProtectedCombatGrenades(),
        Operations = CombatOperationsDefaults,
        Safety = CombatSafetyDefaults,
        Audio = CreateTacticalAudioPreset(CombatMusicMode.VanillaDefault)
    });

    public static CombatDirectorProfile RifleParityMax { get; } = CombatProfileSanitizer.Sanitize(new CombatDirectorProfile
    {
        PresetId = RifleParityMaxId,
        ProfileName = "Rifle Parity Max",
        Description = "150 m sight & engagement matching 150 m rifle parity, 2-5 grid-scaled squads, 1 Boatman per 5, 1-2x HP, 150 player HP, ambush mode.",
        Npc = new NpcCombatSettings
        {
            SightRangeMeters = StatSetting.Fixed(150.0),
            EngagementRangeMeters = StatSetting.Fixed(150.0),
            SquadSize = StatSetting.Random(2.0, 5.0),
            BoatmanRatioPercent = StatSetting.Fixed(20.0),
            HealthMultiplier = StatSetting.Random(1.0, 2.0),
            EnableExtraSpawns = true,
            UseGridSizeScaling = true,
            SmarterTactics = true,
            CoverWaitMultiplier = StatSetting.Fixed(0.7),
            SquadAlertRadiusMeters = StatSetting.Fixed(65.0)
        },
        Player = new PlayerCombatSettings
        {
            MaxHealth = StatSetting.Fixed(150.0)
        },
        SniperRifle = new SniperRifleSettings
        {
            Enabled = true,
            RangeMeters = StatSetting.Fixed(150.0),
            AdsDeviationRadians = StatSetting.Fixed(0.005),
            MinDeviationRadians = StatSetting.Fixed(0.0075),
            ScopeZoomMultiplier = StatSetting.Fixed(2.5)
        },
        Loot = CreateLootPreset(LootPresetMode.Generous),
        Grenades = CreateProtectedCombatGrenades(enableNpcGrenades: true, enableFlashbangSub: true, frequencySeconds: 22.0),
        Modes = new CombatModesSettings
        {
            Ambush = new AmbushSettings
            {
                Enabled = true,
                LingerMinutes = StatSetting.Fixed(4.0),
                SquadSize = StatSetting.Random(2.0, 5.0)
            }
        },
        Operations = CombatOperationsDefaults,
        Safety = CombatSafetyDefaults,
        Audio = CreateTacticalAudioPreset(CombatMusicMode.ForceInGameCombatTheme)
    });

    public static CombatDirectorProfile GhostReconOverwatch { get; } = CombatProfileSanitizer.Sanitize(new CombatDirectorProfile
    {
        PresetId = GhostReconOverwatchId,
        ProfileName = "Ghost Recon & Overwatch",
        Description = "Long-range tactical duels: 200 m patrols (80 m engage) + 300 m Ghost Snipers (250 m engage), 250 m Sniper Rifle with 4x Scope Zoom.",
        Npc = new NpcCombatSettings
        {
            SightRangeMeters = StatSetting.Fixed(200.0),
            EngagementRangeMeters = StatSetting.Fixed(80.0),
            SquadSize = StatSetting.Random(3.0, 7.0),
            BoatmanRatioPercent = StatSetting.Fixed(16.67),
            HealthMultiplier = StatSetting.Random(1.0, 2.5),
            EnableExtraSpawns = true,
            SmarterTactics = true,
            CoverWaitMultiplier = StatSetting.Fixed(0.65),
            SquadAlertRadiusMeters = StatSetting.Fixed(80.0),
            GhostSnipers = new GhostSniperSettings
            {
                Enabled = true,
                SniperSharePercent = StatSetting.Fixed(25.0),
                SightRangeMeters = StatSetting.Fixed(300.0),
                EngagementRangeMeters = StatSetting.Fixed(250.0),
                AccuracyMultiplier = StatSetting.Fixed(1.8),
                PrioritizeCover = true
            }
        },
        SniperRifle = new SniperRifleSettings
        {
            Enabled = true,
            RangeMeters = StatSetting.Fixed(250.0),
            AdsDeviationRadians = StatSetting.Fixed(0.0025),
            MinDeviationRadians = StatSetting.Fixed(0.003),
            RoundsPerMinute = StatSetting.Fixed(120.0),
            ScopeZoomMultiplier = StatSetting.Fixed(4.0)
        },
        Loot = CreateLootPreset(LootPresetMode.Generous),
        Grenades = CreateProtectedCombatGrenades(),
        Operations = CombatOperationsDefaults,
        Safety = CombatSafetyDefaults,
        Audio = CreateTacticalAudioPreset(CombatMusicMode.VanillaDefault)
    });

    public static CombatDirectorProfile BoatmanShockBattalion { get; } = CombatProfileSanitizer.Sanitize(new CombatDirectorProfile
    {
        PresetId = BoatmanShockBattalionId,
        ProfileName = "Boatman Shock Battalion",
        Description = "Heavy orbital assault: 150 m sight, 100 m engage, 4-12 grid-scaled squads, 50% Boatmen, 1.5-3x HP, paratroopers, 200 player HP & 0.75x damage taken.",
        Npc = new NpcCombatSettings
        {
            SightRangeMeters = StatSetting.Fixed(150.0),
            EngagementRangeMeters = StatSetting.Fixed(100.0),
            SquadSize = StatSetting.Random(4.0, 12.0),
            BoatmanRatioPercent = StatSetting.Fixed(50.0),
            JetpackRatioPercent = StatSetting.Fixed(35.0),
            HealthMultiplier = StatSetting.Random(1.5, 3.0),
            EnableExtraSpawns = true,
            UseGridSizeScaling = true,
            SmarterTactics = true,
            CoverWaitMultiplier = StatSetting.Fixed(0.6),
            SquadAlertRadiusMeters = StatSetting.Fixed(75.0)
        },
        Player = new PlayerCombatSettings
        {
            MaxHealth = StatSetting.Fixed(200.0),
            DamageTakenMultiplier = StatSetting.Fixed(0.75)
        },
        Loot = CreateLootPreset(LootPresetMode.SupplyLine),
        Grenades = CreateProtectedCombatGrenades(enableNpcGrenades: true, enableFlashbangSub: true, frequencySeconds: 20.0),
        Modes = new CombatModesSettings
        {
            Paratroopers = new ParatrooperSettings
            {
                Enabled = true,
                DropTarget = ParatrooperDropTarget.Player,
                DropPattern = ParatrooperDropPattern.Randomize,
                DropHeightMeters = StatSetting.Fixed(35.0),
                SquadSize = StatSetting.Random(4.0, 8.0),
                SpawnArrivalSmokeAndFlare = true,
                UseJetpackAirborneTroopers = true,
                JetpackTrooperSharePercent = 65.0
            }
        },
        Operations = CombatOperationsDefaults,
        Safety = CombatSafetyDefaults,
        Audio = CreateTacticalAudioPreset(CombatMusicMode.ForceInGameCombatTheme)
    });

    public static CombatDirectorProfile VerdureSiegeProtocol { get; } = CombatProfileSanitizer.Sanitize(new CombatDirectorProfile
    {
        PresetId = VerdureSiegeProtocolId,
        ProfileName = "Verdure Siege Protocol",
        Description = "Escalating 5-minute siege waves: random 120-250 m sight, 60-120 m engage + snipers, 5-16 squads, 1-4x HP, 200 player HP & 5 s medkit cooldown.",
        Npc = new NpcCombatSettings
        {
            SightRangeMeters = StatSetting.Random(120.0, 250.0),
            EngagementRangeMeters = StatSetting.Random(60.0, 120.0),
            SquadSize = StatSetting.Random(5.0, 16.0),
            BoatmanRatioPercent = StatSetting.Fixed(25.0),
            JetpackRatioPercent = StatSetting.Fixed(25.0),
            HealthMultiplier = StatSetting.Random(1.0, 4.0),
            EnableExtraSpawns = true,
            UseGridSizeScaling = true,
            SmarterTactics = true,
            CoverWaitMultiplier = StatSetting.Fixed(0.55),
            SquadAlertRadiusMeters = StatSetting.Fixed(90.0),
            GhostSnipers = new GhostSniperSettings
            {
                Enabled = true,
                SniperSharePercent = StatSetting.Fixed(20.0),
                SightRangeMeters = StatSetting.Fixed(280.0),
                EngagementRangeMeters = StatSetting.Fixed(220.0),
                AccuracyMultiplier = StatSetting.Fixed(1.75),
                PrioritizeCover = true
            }
        },
        Player = new PlayerCombatSettings
        {
            MaxHealth = StatSetting.Fixed(200.0),
            MedkitCooldownSeconds = StatSetting.Fixed(5.0)
        },
        Loot = CreateLootPreset(LootPresetMode.SupplyLine),
        Grenades = CreateProtectedCombatGrenades(enableNpcGrenades: true, enableFlashbangSub: true, frequencySeconds: 20.0),
        Modes = new CombatModesSettings
        {
            Waves = new WaveDirectorSettings
            {
                Enabled = true,
                IntervalMinutes = StatSetting.Fixed(5.0),
                Formation = WaveFormationMode.Pincer,
                Target = WaveTargetMode.Base,
                EscalateOverTime = true,
                EscalationPercentPerWave = 15.0
            }
        },
        Operations = CombatOperationsDefaults,
        Safety = CombatSafetyDefaults,
        Audio = CreateTacticalAudioPreset(CombatMusicMode.ForceInGameCombatTheme)
    });

    public static CombatDirectorProfile ProtocolRambo { get; } = CombatProfileSanitizer.Sanitize(new CombatDirectorProfile
    {
        PresetId = ProtocolRamboId,
        ProfileName = "Protocol: RAMBO",
        Description = "Boss hunt: 3,300 HP Rambo Boatman (120 m sight, Heavy Rifle LMG default) with 0-4 guards, 250 player HP, 250 m Sniper Rifle, Supply Line loot.",
        Npc = new NpcCombatSettings
        {
            SightRangeMeters = StatSetting.Fixed(120.0),
            EngagementRangeMeters = StatSetting.Fixed(80.0),
            SquadSize = StatSetting.Random(1.0, 5.0),
            BoatmanRatioPercent = StatSetting.Fixed(100.0),
            HealthMultiplier = StatSetting.Fixed(2.0),
            EnableExtraSpawns = true,
            SmarterTactics = true,
            SquadAlertRadiusMeters = StatSetting.Fixed(100.0)
        },
        Player = new PlayerCombatSettings
        {
            MaxHealth = StatSetting.Fixed(250.0)
        },
        SniperRifle = new SniperRifleSettings
        {
            Enabled = true,
            RangeMeters = StatSetting.Fixed(250.0),
            AdsDeviationRadians = StatSetting.Fixed(0.0025),
            MinDeviationRadians = StatSetting.Fixed(0.003),
            RoundsPerMinute = StatSetting.Fixed(120.0),
            ScopeZoomMultiplier = StatSetting.Fixed(4.0)
        },
        Loot = CreateLootPreset(LootPresetMode.SupplyLine),
        Grenades = CreateProtectedCombatGrenades(enableNpcGrenades: true, enableFlashbangSub: true, frequencySeconds: 20.0),
        Modes = new CombatModesSettings
        {
            Boss = new BossSettings
            {
                Enabled = true,
                WeaponMode = RamboWeaponMode.HeavyRifle,
                BossHealth = new StatSetting
                {
                    Mode = StatSettingMode.Fixed,
                    Value = 3300.0,
                    Min = 1500.0,
                    Max = 5000.0
                },
                BossSightRangeMeters = StatSetting.Fixed(120.0),
                BossAccuracyMultiplier = StatSetting.Fixed(1.6),
                BossSpeedMultiplier = StatSetting.Fixed(1.25),
                EscortGuardCount = StatSetting.Random(0.0, 4.0)
            }
        },
        Operations = CombatOperationsDefaults,
        Safety = CombatSafetyDefaults,
        Audio = CreateTacticalAudioPreset(CombatMusicMode.ForceInGameCombatTheme)
    });

    public static CombatDirectorProfile CompleteChaos { get; } = CombatProfileSanitizer.Sanitize(new CombatDirectorProfile
    {
        PresetId = CompleteChaosId,
        ProfileName = "Complete Chaos",
        Description = "Randomized encounter doctrine: random NPC sight/HP/Boatmen, 1 sniper to 20-man swarm, random player buffs, smoke/weather, and surprise bosses.",
        Npc = new NpcCombatSettings
        {
            SightRangeMeters = StatSetting.Random(80.0, 280.0),
            EngagementRangeMeters = StatSetting.Random(50.0, 150.0),
            FieldOfViewDegrees = StatSetting.Random(75.0, 160.0),
            ReactionTimeSeconds = StatSetting.Random(0.15, 0.45),
            AccuracyMultiplier = StatSetting.Random(0.8, 1.7),
            HealthMultiplier = StatSetting.Random(0.8, 4.0),
            MoveSpeedMultiplier = StatSetting.Random(0.95, 1.3),
            SquadAlertRadiusMeters = StatSetting.Random(20.0, 120.0),
            SquadSize = StatSetting.Random(1.0, 20.0),
            BoatmanRatioPercent = StatSetting.Random(0.0, 100.0),
            JetpackRatioPercent = StatSetting.Random(0.0, 60.0),
            EnableExtraSpawns = true,
            UseGridSizeScaling = true,
            SmarterTactics = true,
            CoverWaitMultiplier = StatSetting.Random(0.4, 1.0),
            GhostSnipers = new GhostSniperSettings
            {
                Enabled = true,
                SniperSharePercent = StatSetting.Random(10.0, 50.0),
                SightRangeMeters = StatSetting.Random(200.0, 350.0),
                EngagementRangeMeters = StatSetting.Random(150.0, 280.0),
                AccuracyMultiplier = StatSetting.Random(1.4, 2.2),
                PrioritizeCover = true
            }
        },
        Player = new PlayerCombatSettings
        {
            MaxHealth = StatSetting.Random(100.0, 280.0),
            DamageTakenMultiplier = StatSetting.Random(0.5, 1.25),
            BulletDamageVsNpcMultiplier = StatSetting.Random(1.0, 2.5),
            MedkitHealAmount = StatSetting.Random(100.0, 200.0),
            MedkitCooldownSeconds = StatSetting.Random(3.0, 10.0),
            JetpackFuelCapacity = StatSetting.Random(100.0, 220.0),
            HealthRegenPerSecond = StatSetting.Random(0.0, 2.5)
        },
        SniperRifle = new SniperRifleSettings
        {
            Enabled = true,
            RangeMeters = StatSetting.Random(120.0, 320.0),
            AdsDeviationRadians = StatSetting.Fixed(0.003),
            MinDeviationRadians = StatSetting.Fixed(0.004),
            ScopeZoomMultiplier = StatSetting.Random(2.0, 4.5)
        },
        Loot = CreateLootPreset(LootPresetMode.SupplyLine),
        Grenades = CreateProtectedCombatGrenades(enableNpcGrenades: true, enableFlashbangSub: true, frequencySeconds: 18.0),
        SmokeAndWeather = new SmokeAndWeatherSettings
        {
            EnableNpcSmoke = true,
            SmokeOnWaveArrival = true,
            SmokeDurationSeconds = StatSetting.Random(12.0, 35.0),
            SmokeRadiusMeters = StatSetting.Random(5.0, 12.0),
            WeatherMode = WeatherDirectiveMode.Random,
            StormRollsInWithWave = true,
            FogDensityMultiplier = StatSetting.Random(1.0, 3.0)
        },
        Modes = new CombatModesSettings
        {
            Waves = new WaveDirectorSettings
            {
                Enabled = true,
                IntervalMinutes = StatSetting.Random(3.0, 8.0),
                Formation = WaveFormationMode.Random,
                Target = WaveTargetMode.Nearest,
                EscalateOverTime = true
            },
            Ambush = new AmbushSettings
            {
                Enabled = true,
                LingerMinutes = StatSetting.Random(2.0, 10.0),
                SquadSize = StatSetting.Random(2.0, 12.0)
            },
            Paratroopers = new ParatrooperSettings
            {
                Enabled = true,
                DropTarget = ParatrooperDropTarget.Random,
                DropPattern = ParatrooperDropPattern.Randomize,
                SquadSize = StatSetting.Random(2.0, 8.0)
            },
            Chaos = new ChaosSettings
            {
                Enabled = true,
                RandomizeDoctrinePerEncounter = true
            }
        },
        Operations = CombatOperationsDefaults,
        Safety = CombatSafetyDefaults,
        Audio = CreateTacticalAudioPreset(CombatMusicMode.ForceInGameCombatTheme)
    });

    public static CombatDirectorProfile SpecOpsNightInfiltration { get; } = CombatProfileSanitizer.Sanitize(new CombatDirectorProfile
    {
        PresetId = SpecOpsNightInfiltrationId,
        ProfileName = "Spec-Ops Night Infiltration",
        Description = "Nighttime crouch-stalking ambushes, flashlight-cone stealth outposts, tactical cover bounding, and sniper overwatch.",
        Npc = new NpcCombatSettings
        {
            SightRangeMeters = StatSetting.Fixed(120.0),
            EngagementRangeMeters = StatSetting.Fixed(95.0),
            SquadSize = StatSetting.Random(2.0, 5.0),
            BoatmanRatioPercent = StatSetting.Fixed(25.0),
            HealthMultiplier = StatSetting.Random(1.1, 1.8),
            EnableExtraSpawns = true,
            SmarterTactics = true,
            CoverWaitMultiplier = StatSetting.Fixed(0.6),
            GhostSnipers = GhostReconOverwatch.Npc.GhostSnipers with
            {
                Enabled = true,
                SniperSharePercent = StatSetting.Fixed(25.0)
            }
        },
        SniperRifle = GhostReconOverwatch.SniperRifle,
        Loot = CreateLootPreset(LootPresetMode.Generous),
        Grenades = CreateProtectedCombatGrenades(enableNpcGrenades: true, enableFlashbangSub: true, frequencySeconds: 22.0),
        Operations = new WorldOperationsSettings
        {
            EnemyBunkers = new EnemyBunkerSettings
            {
                Enabled = true,
                MaxActiveBunkers = 2,
                EnableEmconRadioSilenceBonus = true
            },
            GridCapture = new GridCaptureSettings { EnableOffensiveGridCapture = true },
            BaseEscalation = new BaseSiegeEscalationSettings { Enabled = true },
            NightStealth = new NightStealthSettings
            {
                EnableNightDarknessAmbush = true,
                NightCrouchStalking = true,
                EnableFlashlightConeOutposts = true,
                CoverDoctrine = CoverMovementDoctrine.TacticalCoverBound
            }
        },
        Safety = CombatSafetyDefaults,
        Audio = CreateTacticalAudioPreset(CombatMusicMode.ForceInGameCombatTheme, peacefulAmbient: true)
    });

    public static CombatDirectorProfile PlanetaryConvoyOutpostWar { get; } = CombatProfileSanitizer.Sanitize(new CombatDirectorProfile
    {
        PresetId = PlanetaryConvoyOutpostWarId,
        ProfileName = "Planetary Convoy & Outpost War",
        Description = "Mobile armored convoys, fortified command bunkers, long-range crashed satellites, grid capture, and an allied SPERA Wingwoman.",
        Npc = BoatmanShockBattalion.Npc with
        {
            SquadSize = StatSetting.Random(3.0, 6.0),
            BoatmanRatioPercent = StatSetting.Fixed(30.0)
        },
        Loot = CreateLootPreset(LootPresetMode.Generous),
        Grenades = CreateProtectedCombatGrenades(enableNpcGrenades: true, enableFlashbangSub: true, frequencySeconds: 22.0),
        Modes = new CombatModesSettings
        {
            Waves = new WaveDirectorSettings { Enabled = true, IntervalMinutes = StatSetting.Fixed(7.0) },
            Paratroopers = new ParatrooperSettings { Enabled = true, SquadSize = StatSetting.Random(2.0, 5.0) }
        },
        Operations = new WorldOperationsSettings
        {
            ExpeditionDrops = new ExpeditionSupplyDropSettings { Enabled = true, IncludeDerelictSatellites = true },
            GridCapture = new GridCaptureSettings { EnableOffensiveGridCapture = true, EnableDefendBaseAntennaFlag = true },
            Convoys = new ConvoySettings { Enabled = true, MissionType = ConvoyMissionType.Random },
            EnemyBunkers = new EnemyBunkerSettings { Enabled = true, MaxActiveBunkers = 3 },
            VipRescue = new VipRescueSettings { Enabled = true, PromoteRescuedVipToWingman = true },
            BaseEscalation = new BaseSiegeEscalationSettings { Enabled = true },
            NightStealth = new NightStealthSettings { CoverDoctrine = CoverMovementDoctrine.TacticalCoverBound }
        },
        Campaign = new AlliesAndCampaignSettings
        {
            Wingman = new WingmanSettings { Enabled = true, GenderMode = WingmanGenderMode.Female, Callsign = "Valkyrie-1" }
        },
        Safety = CombatSafetyDefaults,
        Audio = CreateTacticalAudioPreset(CombatMusicMode.HybridBoth, peacefulAmbient: true)
    });

    public static CombatDirectorProfile NemesisUprising { get; } = CombatProfileSanitizer.Sanitize(new CombatDirectorProfile
    {
        PresetId = NemesisUprisingId,
        ProfileName = "Nemesis Uprising",
        Description = "Persistent Nemesis bosses, dynamic base-footprint escalation, pre-siege recon scouts, artillery strikes, and Requisition support.",
        Npc = VerdureSiegeProtocol.Npc,
        Player = new PlayerCombatSettings
        {
            MaxHealth = StatSetting.Fixed(150.0),
            MoveSpeedMultiplier = StatSetting.Fixed(1.1)
        },
        Loot = CreateLootPreset(LootPresetMode.SupplyLine),
        Grenades = CreateProtectedCombatGrenades(enableNpcGrenades: true, enableFlashbangSub: true, frequencySeconds: 20.0),
        Modes = new CombatModesSettings
        {
            Waves = new WaveDirectorSettings { Enabled = true, IntervalMinutes = StatSetting.Fixed(5.5), EscalateOverTime = true },
            Boss = ProtocolRambo.Modes.Boss with { Enabled = true },
            SupplyDrops = new SupplyDropSettings { Enabled = true }
        },
        Operations = new WorldOperationsSettings
        {
            ExpeditionDrops = new ExpeditionSupplyDropSettings { Enabled = true },
            GridCapture = new GridCaptureSettings { EnableOffensiveGridCapture = true },
            LandingEncounters = new LandingEncounterSettings { Enabled = true, SquadSize = StatSetting.Fixed(5.0) },
            BaseEscalation = new BaseSiegeEscalationSettings
            {
                Enabled = true,
                ScaleByBlockFootprint = true,
                ScaleByPowerOutput = true,
                ScaleByActiveTurrets = true,
                EnablePreSiegeReconScout = true,
                EnableArtilleryBombardmentAtHighTier = true,
                EnableJumpPackRoofFlankers = true
            },
            NightStealth = new NightStealthSettings { CoverDoctrine = CoverMovementDoctrine.AggressiveLeapfrog }
        },
        Campaign = new AlliesAndCampaignSettings
        {
            Wingman = new WingmanSettings { Enabled = true, GenderMode = WingmanGenderMode.Female, Callsign = "Valkyrie-1" },
            Nemesis = new NemesisSystemSettings { Enabled = true, AutoAmbushReturningNemesis = true, EnableRequisitionSupport = true }
        },
        Safety = CombatSafetyDefaults,
        Audio = CreateTacticalAudioPreset(CombatMusicMode.ForceInGameCombatTheme)
    });

    public static CombatDirectorProfile OmegaBaseEvacuation { get; } = CombatProfileSanitizer.Sanitize(new CombatDirectorProfile
    {
        PresetId = OmegaBaseEvacuationId,
        ProfileName = "Omega Base Evacuation",
        Description = "10-minute reactor meltdown evacuation race against orbital drop-pods, blackout saboteurs, and nonstop siege waves with a SPERA Duo.",
        Npc = VerdureSiegeProtocol.Npc with
        {
            SquadSize = StatSetting.Random(5.0, 9.0),
            BoatmanRatioPercent = StatSetting.Fixed(35.0),
            JetpackRatioPercent = StatSetting.Fixed(30.0),
            HealthMultiplier = StatSetting.Random(1.5, 2.5)
        },
        Player = new PlayerCombatSettings
        {
            MaxHealth = StatSetting.Fixed(175.0),
            JetpackFuelCapacity = StatSetting.Fixed(150.0)
        },
        Loot = CreateLootPreset(LootPresetMode.SupplyLine),
        SmokeAndWeather = VerdureSiegeProtocol.SmokeAndWeather,
        Grenades = CreateProtectedCombatGrenades(enableNpcGrenades: true, enableFlashbangSub: true, frequencySeconds: 18.0),
        Modes = new CombatModesSettings
        {
            Waves = new WaveDirectorSettings { Enabled = true, IntervalMinutes = StatSetting.Fixed(4.0), EscalateOverTime = true },
            Paratroopers = new ParatrooperSettings { Enabled = true, SquadSize = StatSetting.Random(4.0, 7.0), UseJetpackAirborneTroopers = true }
        },
        Operations = new WorldOperationsSettings
        {
            GridCapture = new GridCaptureSettings { EnableOffensiveGridCapture = true },
            Evacuation = new EmergencyEvacuationSettings { Enabled = true, CountdownMinutes = StatSetting.Fixed(10.0), ExtractionDistanceKilometers = StatSetting.Fixed(2.5) },
            LandingEncounters = new LandingEncounterSettings { Enabled = true, IntervalMinutes = StatSetting.Fixed(6.0), SquadSize = StatSetting.Fixed(6.0) },
            BaseEscalation = new BaseSiegeEscalationSettings
            {
                Enabled = true,
                EnableArtilleryBombardmentAtHighTier = true,
                EnableJumpPackRoofFlankers = true,
                EnablePowerBlackoutSaboteurs = true
            },
            NightStealth = new NightStealthSettings
            {
                EnableNightDarknessAmbush = true,
                CoverDoctrine = CoverMovementDoctrine.AggressiveLeapfrog
            }
        },
        Campaign = new AlliesAndCampaignSettings
        {
            Wingman = new WingmanSettings { Enabled = true, GenderMode = WingmanGenderMode.DuoMaleAndFemale, Callsign = "Fireteam-Omega" },
            Nemesis = new NemesisSystemSettings { Enabled = true }
        },
        Safety = CombatSafetyDefaults,
        Audio = CreateTacticalAudioPreset(CombatMusicMode.ForceInGameCombatTheme)
    });

    /// <summary>
    /// Builds the 1-button "WAR DEMO — Operation: Shock &amp; Awe" live showcase profile (<c>F-01</c>):
    /// heavily buffed player survivability (650 HP, 78% damage reduction, fast regen/medkits, scoped sniper rifle),
    /// talkative SPERA Wingman buddy (Valkyrie-1), randomized hostile squads + Ghost Snipers + Jetpack troopers,
    /// storms/fog, smoke, grenades, paratroopers, supply air-drops, and voxel-safe explosions.
    /// </summary>
    public static CombatDirectorProfile CreateWarDemoProfile() => CombatProfileSanitizer.Sanitize(new CombatDirectorProfile
    {
        PresetId = WarDemoId,
        ProfileName = "WAR DEMO — Shock & Awe",
        Description = "Guided 5-wave battlefield showcase (1-min waves, 12 NPC max, 30s cooldown between waves, Male Wave Announcer, downward rocket bombardment): starter Rifle/Ammo/Medkit loadout, 650 HP hero survivability, talkative Valkyrie-1 buddy, auto Night Vision when dark, and random storms/fog.",
        Npc = new NpcCombatSettings
        {
            SightRangeMeters = StatSetting.Random(95.0, 135.0),
            EngagementRangeMeters = StatSetting.Random(62.0, 92.0),
            FieldOfViewDegrees = StatSetting.Fixed(125.0),
            HearingRangeMeters = StatSetting.Fixed(140.0),
            ReactionTimeSeconds = StatSetting.Random(0.22, 0.42),
            AccuracyMultiplier = StatSetting.Random(0.70, 0.96),
            HealthMultiplier = StatSetting.Random(0.8, 2.1),
            MoveSpeedMultiplier = StatSetting.Random(0.95, 1.3),
            SquadAlertRadiusMeters = StatSetting.Fixed(95.0),
            SquadSize = StatSetting.Random(8.0, 10.0),
            BoatmanRatioPercent = StatSetting.Random(25.0, 45.0),
            JetpackRatioPercent = StatSetting.Random(30.0, 55.0),
            EnableExtraSpawns = false,
            UseGridSizeScaling = false,
            SmarterTactics = true,
            CoverWaitMultiplier = StatSetting.Fixed(0.6),
            GhostSnipers = new GhostSniperSettings
            {
                Enabled = true,
                SniperSharePercent = StatSetting.Fixed(30.0),
                SightRangeMeters = StatSetting.Fixed(175.0),
                EngagementRangeMeters = StatSetting.Fixed(130.0),
                AccuracyMultiplier = StatSetting.Fixed(1.18),
                PrioritizeCover = true
            }
        },
        Player = new PlayerCombatSettings
        {
            MaxHealth = StatSetting.Fixed(650.0),
            DamageTakenMultiplier = StatSetting.Fixed(0.22),
            BulletDamageVsNpcMultiplier = StatSetting.Fixed(1.65),
            MedkitHealAmount = StatSetting.Fixed(400.0),
            MedkitCooldownSeconds = StatSetting.Fixed(2.0),
            MedkitDurationSeconds = StatSetting.Fixed(1.5),
            JetpackFuelCapacity = StatSetting.Fixed(250.0),
            JetpackFuelRestoreAmount = StatSetting.Fixed(200.0),
            OxygenCapacityMultiplier = StatSetting.Fixed(2.5),
            SuitEnergyCapacityMultiplier = StatSetting.Fixed(2.5),
            HealthRegenPerSecond = StatSetting.Fixed(20.0),
            MoveSpeedMultiplier = StatSetting.Fixed(1.18)
        },
        SniperRifle = new SniperRifleSettings
        {
            Enabled = true,
            RangeMeters = StatSetting.Fixed(260.0),
            AdsDeviationRadians = StatSetting.Fixed(0.003),
            MinDeviationRadians = StatSetting.Fixed(0.005),
            RoundsPerMinute = StatSetting.Fixed(680.0),
            ScopeZoomMultiplier = StatSetting.Fixed(2.25),
            ScaleAdsSensitivityWithZoom = true,
            MatchHudHealthBarDistanceToRange = true
        },
        Loot = CreateLootPreset(LootPresetMode.SupplyLine),
        SmokeAndWeather = new SmokeAndWeatherSettings
        {
            EnableNpcSmoke = false,
            SmokeOnWaveArrival = false,
            SmokeDurationSeconds = StatSetting.Fixed(22.0),
            SmokeRadiusMeters = StatSetting.Fixed(9.0),
            SmokeParticleScale = StatSetting.Fixed(2.6),
            SmokeBlocksNpcSight = true,
            WeatherMode = WeatherDirectiveMode.Off,
            StormRollsInWithWave = false,
            WeatherDurationMinutes = StatSetting.Fixed(2.0),
            FogDensityMultiplier = StatSetting.Fixed(1.0),
            WeatherReducesNpcSight = true
        },
        Grenades = new GrenadeSettings
        {
            EnableNativeKeenGrenadesWhenDetected = true,
            EnableNpcGrenades = true,
            GrenadeFrequencySeconds = StatSetting.Fixed(12.0),
            GrenadeFuseSeconds = StatSetting.Fixed(2.2),
            GrenadeDamageMultiplier = StatSetting.Fixed(1.0),
            EnableNpcFlashbangSubstitute = true,
            EnableSimulatedGrenadeExplosions = true,
            SimulatedExplosionScatterMeters = StatSetting.Random(12.0, 20.0),
            ProtectPlayerGridsFromSimulatedGrenades = true,
            DisableGrenadeVoxelDamage = true,
            DisableVoxelCraterDamage = true,
            DisableJetpackExplosionVoxelDamage = true,
            GrenadeMaxVoxelHardness = 0,
            MaxRocketVoxelHardness = 0
        },
        Modes = new CombatModesSettings
        {
            Waves = new WaveDirectorSettings
            {
                Enabled = false,
                IntervalMinutes = StatSetting.Fixed(3.0),
                Formation = WaveFormationMode.Pincer,
                Target = WaveTargetMode.Player,
                EscalateOverTime = false,
                EscalationPercentPerWave = 0.0
            },
            Paratroopers = new ParatrooperSettings
            {
                Enabled = false,
                DropTarget = ParatrooperDropTarget.Player,
                DropPattern = ParatrooperDropPattern.PerimeterCircle,
                DropHeightMeters = StatSetting.Fixed(105.0),
                SquadSize = StatSetting.Fixed(10.0),
                SpawnArrivalSmokeAndFlare = false,
                UseJetpackAirborneTroopers = true,
                JetpackTrooperSharePercent = 65.0
            },
            Boss = new BossSettings
            {
                Enabled = false,
                WeaponMode = RamboWeaponMode.RocketAndRifleHybrid,
                BossHealth = StatSetting.Fixed(1600.0),
                BossSightRangeMeters = StatSetting.Fixed(140.0),
                BossAccuracyMultiplier = StatSetting.Fixed(1.35),
                BossSpeedMultiplier = StatSetting.Fixed(1.2),
                EscortGuardCount = StatSetting.Fixed(6.0),
                EnableJetpackBoss = true,
                JetpackEscortSharePercent = 100.0
            },
            SupplyDrops = new SupplyDropSettings
            {
                Enabled = false,
                IntervalMinutes = StatSetting.Fixed(4.0),
                DropMinDistanceMeters = 32.0,
                DropMaxDistanceMeters = 52.0
            }
        },
        Operations = new WorldOperationsSettings
        {
            GridCapture = new GridCaptureSettings { EnableOffensiveGridCapture = false },
            BaseEscalation = new BaseSiegeEscalationSettings
            {
                Enabled = false,
                EnableArtilleryBombardmentAtHighTier = false,
                EnableJumpPackRoofFlankers = false,
                UseNativeJetpackRoofFlankers = true
            },
            NightStealth = new NightStealthSettings
            {
                EnableTacticalSuitNightVision = true,
                CoverDoctrine = CoverMovementDoctrine.TacticalCoverBound
            }
        },
        Campaign = new AlliesAndCampaignSettings
        {
            Wingman = new WingmanSettings
            {
                Enabled = true,
                GenderMode = WingmanGenderMode.Female,
                Callsign = "Valkyrie-1",
                Order = WingmanOrderMode.FollowAndAssist,
                HealthMultiplier = StatSetting.Fixed(6.5),
                AccuracyMultiplier = StatSetting.Fixed(1.65),
                AutoBoardPlayerVehicle = true,
                EnableLastStandPlayerRevive = true,
                RespawnCooldownSeconds = StatSetting.Fixed(30.0),
                EnableTalkativeComms = true
            }
        },
        Safety = new SafetyGuardSettings
        {
            MaxActivePluginNpcs = 12,
            AutoDespawnDistanceMeters = 350.0,
            MaxSpawnsPerFrame = BridgeProtocolConstants.MaxSpawnsPerFrame,
            DespawnPluginNpcsOnSaveOrUnload = true,
            DeadNpcCleanup = DeadNpcCleanupMode.Every30Seconds
        },
        Audio = CreateTacticalAudioPreset(CombatMusicMode.HybridBoth, peacefulAmbient: false) with
        {
            RadioCalloutCooldownSeconds = 2.8
        }
    });

    public static IReadOnlyList<CombatDirectorProfile> All { get; } =
    [
        VanillaStandard,
        EagleEyePatrol,
        RifleParityMax,
        GhostReconOverwatch,
        BoatmanShockBattalion,
        VerdureSiegeProtocol,
        ProtocolRambo,
        CompleteChaos,
        SpecOpsNightInfiltration,
        PlanetaryConvoyOutpostWar,
        NemesisUprising,
        OmegaBaseEvacuation
    ];

    public static CombatDirectorProfile? TryGetById(string? presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId))
        {
            return null;
        }

        var normalized = presetId.Trim();
        foreach (var preset in All)
        {
            if (preset.PresetId.Equals(normalized, StringComparison.OrdinalIgnoreCase) ||
                preset.ProfileName.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            {
                return preset;
            }
        }

        return null;
    }

    public static CombatDirectorProfile GetByIdOrVanilla(string? presetId) =>
        TryGetById(presetId) ?? VanillaStandard;

    public static LootDropSettings CreateLootPreset(LootPresetMode mode) => mode switch
    {
        LootPresetMode.Vanilla => new LootDropSettings
        {
            PresetMode = LootPresetMode.Vanilla,
            AmmoMinStack = 1,
            AmmoMaxStack = 5,
            ConsumableNoItemProbability = 0.7,
            ConsumableMinPicks = 0,
            ConsumableMaxPicks = 1,
            MedkitWeight = 1.0,
            MedkitMinStack = 0,
            MedkitMaxStack = 1,
            JetpackFuelWeight = 1.0,
            JetpackFuelMinStack = 0,
            JetpackFuelMaxStack = 1,
            SuitBatteryWeight = 1.0,
            SuitBatteryMinStack = 0,
            SuitBatteryMaxStack = 1,
            EnableBoatmanRicherLoot = false,
            EnableGrenadeLootDrops = false,
            FragGrenadeLootMaxStack = 0,
            FlashbangLootMaxStack = 0,
            EnableBlockSchematicRewards = false,
            BlockSchematicRewardChancePercent = 0.0
        },
        LootPresetMode.Generous => new LootDropSettings
        {
            PresetMode = LootPresetMode.Generous,
            AmmoMinStack = 1,
            AmmoMaxStack = 5,
            ConsumableNoItemProbability = 0.0,
            ConsumableMinPicks = 1,
            ConsumableMaxPicks = 2,
            MedkitWeight = 3.0,
            MedkitMinStack = 1,
            MedkitMaxStack = 2,
            JetpackFuelWeight = 3.0,
            JetpackFuelMinStack = 1,
            JetpackFuelMaxStack = 2,
            SuitBatteryWeight = 3.0,
            SuitBatteryMinStack = 1,
            SuitBatteryMaxStack = 2,
            EnableBoatmanRicherLoot = true,
            EnableGrenadeLootDrops = true,
            FragGrenadeLootMaxStack = 2,
            FlashbangLootMaxStack = 1,
            EnableBlockSchematicRewards = true,
            BlockSchematicRewardChancePercent = 20.0
        },
        LootPresetMode.SupplyLine => new LootDropSettings
        {
            PresetMode = LootPresetMode.SupplyLine,
            AmmoMinStack = 1,
            AmmoMaxStack = 5,
            ConsumableNoItemProbability = 0.0,
            ConsumableMinPicks = 2,
            ConsumableMaxPicks = 3,
            MedkitWeight = 5.0,
            MedkitMinStack = 2,
            MedkitMaxStack = 4,
            JetpackFuelWeight = 5.0,
            JetpackFuelMinStack = 2,
            JetpackFuelMaxStack = 4,
            SuitBatteryWeight = 5.0,
            SuitBatteryMinStack = 2,
            SuitBatteryMaxStack = 4,
            EnableBoatmanRicherLoot = true,
            EnableGrenadeLootDrops = true,
            FragGrenadeLootMaxStack = 3,
            FlashbangLootMaxStack = 2,
            EnableBlockSchematicRewards = true,
            BlockSchematicRewardChancePercent = 30.0
        },
        _ => new LootDropSettings()
    };

    /// <summary>
    /// Rolls a concrete randomized encounter doctrine for Complete Chaos mode using one of the 5 named archetypes.
    /// </summary>
    public static CombatDirectorProfile RollChaosEncounter(Random? random = null)
    {
        var rng = random ?? Random.Shared;
        var baseChaos = CompleteChaos;
        var roll = rng.Next(5);

        return roll switch
        {
            0 => CombatProfileSanitizer.Sanitize(baseChaos with
            {
                ProfileName = "Chaos: Lone Ghost Sniper",
                Npc = baseChaos.Npc with
                {
                    SquadSize = StatSetting.Fixed(1.0),
                    BoatmanRatioPercent = StatSetting.Fixed(0.0),
                    GhostSnipers = baseChaos.Npc.GhostSnipers with
                    {
                        Enabled = true,
                        SniperSharePercent = StatSetting.Fixed(100.0),
                        SightRangeMeters = StatSetting.Fixed(320.0),
                        EngagementRangeMeters = StatSetting.Fixed(260.0)
                    }
                }
            }),
            1 => CombatProfileSanitizer.Sanitize(baseChaos with
            {
                ProfileName = "Chaos: Twin Boatman Juggernauts",
                Npc = baseChaos.Npc with
                {
                    SquadSize = StatSetting.Fixed(2.0),
                    BoatmanRatioPercent = StatSetting.Fixed(100.0),
                    HealthMultiplier = StatSetting.Fixed(3.5)
                }
            }),
            2 => CombatProfileSanitizer.Sanitize(baseChaos with
            {
                ProfileName = "Chaos: 14-Man Light Swarm",
                Npc = baseChaos.Npc with
                {
                    SquadSize = StatSetting.Fixed(14.0),
                    BoatmanRatioPercent = StatSetting.Fixed(10.0),
                    HealthMultiplier = StatSetting.Fixed(0.85),
                    MoveSpeedMultiplier = StatSetting.Fixed(1.25)
                }
            }),
            3 => CombatProfileSanitizer.Sanitize(baseChaos with
            {
                ProfileName = "Chaos: Drop Ambush",
                Modes = baseChaos.Modes with
                {
                    Paratroopers = baseChaos.Modes.Paratroopers with
                    {
                        Enabled = true,
                        DropTarget = ParatrooperDropTarget.Player,
                        DropPattern = ParatrooperDropPattern.BullseyeCenter,
                        SquadSize = StatSetting.Random(4.0, 8.0)
                    },
                    Ambush = baseChaos.Modes.Ambush with { Enabled = true }
                }
            }),
            _ => CombatProfileSanitizer.Sanitize(baseChaos with
            {
                ProfileName = "Chaos: Surprise Rambo",
                Modes = baseChaos.Modes with
                {
                    Boss = ProtocolRambo.Modes.Boss with
                    {
                        Enabled = true,
                        WeaponMode = (RamboWeaponMode)rng.Next(3)
                    }
                }
            })
        };
    }

    private static GrenadeSettings CreateProtectedCombatGrenades(
        bool enableNpcGrenades = false,
        bool enableFlashbangSub = false,
        double frequencySeconds = 25.0) => new()
    {
        EnableNativeKeenGrenadesWhenDetected = true,
        EnableNpcGrenades = enableNpcGrenades,
        EnableNpcFlashbangSubstitute = enableFlashbangSub,
        EnableSimulatedGrenadeExplosions = enableNpcGrenades,
        GrenadeFrequencySeconds = StatSetting.Fixed(frequencySeconds),
        DisableGrenadeVoxelDamage = true,
        DisableVoxelCraterDamage = true,
        GrenadeMaxVoxelHardness = 4,
        DisableJetpackExplosionVoxelDamage = true
    };

    private static TacticalAudioSettings CreateTacticalAudioPreset(
        CombatMusicMode musicMode,
        bool peacefulAmbient = false) => new()
    {
        MusicMode = musicMode,
        EnableEnhancedNpcVoiceBarks = true,
        EnableCompanionRadioComms = true,
        EnableWindowsTtsRadioAnnouncer = true,
        EnableInGameComputerSuitVocals = true,
        EnableOrdnanceInboundWarnings = true,
        EnableSwatWingmanComms = true,
        EnablePreAmbushEerieSilence = true,
        PreAmbushSilenceSeconds = 5.5,
        EnableNightStalkerSpatialAudio = true,
        EnablePeacefulAmbientSoundscape = peacefulAmbient,
        RadioVoiceStyle = TacticalRadioVoiceStyle.MixedFemaleForwardCrew,
        RadioCalloutCooldownSeconds = 4.0,
        AddRadioSquelchFilter = true
    };
}
