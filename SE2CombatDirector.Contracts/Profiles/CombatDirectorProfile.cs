using System.Text.Json.Serialization;

namespace SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Complete serializable Combat Director configuration profile shared between the WPF desktop control panel,
/// local profile storage (<c>%LocalAppData%\SE2 Combat Director\</c>), and the in-game SE2 companion plugin.
/// </summary>
public sealed record CombatDirectorProfile
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public string PresetId { get; init; } = "vanilla-standard";

    public string ProfileName { get; init; } = "Vanilla Standard";

    public string? Description { get; init; }

    public DateTimeOffset? LastModifiedUtc { get; init; }

    public NpcCombatSettings Npc { get; init; } = new();

    public PlayerCombatSettings Player { get; init; } = new();

    public SniperRifleSettings SniperRifle { get; init; } = new();

    public LootDropSettings Loot { get; init; } = new();

    public SmokeAndWeatherSettings SmokeAndWeather { get; init; } = new();

    public GrenadeSettings Grenades { get; init; } = new();

    public CombatModesSettings Modes { get; init; } = new();

    public WorldOperationsSettings Operations { get; init; } = new();

    public AlliesAndCampaignSettings Campaign { get; init; } = new();

    public TacticalAudioSettings Audio { get; init; } = new();

    public SafetyGuardSettings Safety { get; init; } = new();
}

/// <summary>
/// Enemy NPC perception, engagement range, accuracy, health, squad size, and tactics settings.
/// Defaults match verified Space Engineers 2 vanilla <c>GameData</c> baseline values.
/// </summary>
public sealed record NpcCombatSettings
{
    public StatSetting SightRangeMeters { get; init; } = StatSetting.Fixed(60.0);

    public StatSetting EngagementRangeMeters { get; init; } = StatSetting.Fixed(60.0);

    public StatSetting FieldOfViewDegrees { get; init; } = StatSetting.Fixed(90.0);

    public StatSetting HearingRangeMeters { get; init; } = StatSetting.Fixed(100.0);

    public StatSetting ReactionTimeSeconds { get; init; } = StatSetting.Fixed(0.3);

    public StatSetting AccuracyMultiplier { get; init; } = StatSetting.Fixed(1.0);

    public StatSetting HealthMultiplier { get; init; } = StatSetting.Fixed(1.0);

    public StatSetting MoveSpeedMultiplier { get; init; } = StatSetting.Fixed(1.0);

    public StatSetting SquadAlertRadiusMeters { get; init; } = StatSetting.Fixed(15.0);

    public StatSetting SquadSize { get; init; } = StatSetting.Fixed(3.0);

    public StatSetting BoatmanRatioPercent { get; init; } = StatSetting.Fixed(0.0);

    /// <summary>
    /// Share of spawned hostile Renegades/Boatmen using native SE2 4.1.1 Jetpack NPC variants (0-100%; Vanilla = 0%).
    /// </summary>
    public StatSetting JetpackRatioPercent { get; init; } = StatSetting.Fixed(0.0);

    /// <summary>
    /// Thrust multiplier applied to <c>NPC_JetpackMovementComponentDefinition.MaxThrust</c> (baseline 1500 N).
    /// </summary>
    public StatSetting JetpackThrustMultiplier { get; init; } = StatSetting.Fixed(1.0);

    /// <summary>
    /// Durability multiplier applied to <c>NPCBackpackMalfunctionComponentDefinition.DamageToMalfunction</c> (baseline 90 dmg).
    /// </summary>
    public StatSetting BackpackWeakSpotHealthMultiplier { get; init; } = StatSetting.Fixed(1.0);

    /// <summary>
    /// Scales backpack weak-spot damage threshold proportionally with active <see cref="HealthMultiplier"/>
    /// so higher-HP NPCs do not retain a fragile 90-damage instant backpack pop.
    /// </summary>
    public bool ScaleBackpackWeakSpotWithNpcHealth { get; init; } = true;

    public bool EnableExtraSpawns { get; init; }

    public bool UseGridSizeScaling { get; init; }

    public bool SmarterTactics { get; init; }

    public StatSetting CoverWaitMultiplier { get; init; } = StatSetting.Fixed(1.0);

    public bool CapEngagementToVisibleRange { get; init; } = true;

    public double MaxVisibleEngagementMeters { get; init; } = 165.0;

    public NpcTargetPrioritySettings TargetPriorities { get; init; } = new();

    public GhostSniperSettings GhostSnipers { get; init; } = new();
}

/// <summary>
/// Tactical target priority toggles for hostile squads (antennas, player buildings, vehicles, and anti-grid saboteur rockets).
/// </summary>
public sealed record NpcTargetPrioritySettings
{
    public bool TargetPlayerAntennas { get; init; }

    public bool AttackPlayerBuildings { get; init; }

    public bool AttackPlayerVehicles { get; init; }

    public bool AllowAntiGridSaboteurRockets { get; init; }
}

/// <summary>
/// Specialized sniper role settings using the vanilla rifle with long sight, long engagement range, and cover priority.
/// </summary>
public sealed record GhostSniperSettings
{
    public bool Enabled { get; init; }

    public StatSetting SniperSharePercent { get; init; } = StatSetting.Fixed(20.0);

    public StatSetting SightRangeMeters { get; init; } = StatSetting.Fixed(300.0);

    public StatSetting EngagementRangeMeters { get; init; } = StatSetting.Fixed(250.0);

    public StatSetting AccuracyMultiplier { get; init; } = StatSetting.Fixed(1.75);

    public bool PrioritizeCover { get; init; } = true;
}

/// <summary>
/// Player survivability, damage scaling, consumable effectiveness, and regeneration settings.
/// Defaults match verified SE2 vanilla player stats.
/// </summary>
public sealed record PlayerCombatSettings
{
    public StatSetting MaxHealth { get; init; } = StatSetting.Fixed(100.0);

    public StatSetting DamageTakenMultiplier { get; init; } = StatSetting.Fixed(1.0);

    public StatSetting BulletDamageVsNpcMultiplier { get; init; } = StatSetting.Fixed(1.0);

    public StatSetting MedkitHealAmount { get; init; } = StatSetting.Fixed(100.0);

    public StatSetting MedkitCooldownSeconds { get; init; } = StatSetting.Fixed(10.0);

    public StatSetting MedkitDurationSeconds { get; init; } = StatSetting.Fixed(5.0);

    public StatSetting JetpackFuelRestoreAmount { get; init; } = StatSetting.Fixed(100.0);

    public StatSetting JetpackFuelCapacity { get; init; } = StatSetting.Fixed(100.0);

    public StatSetting OxygenCapacityMultiplier { get; init; } = StatSetting.Fixed(1.0);

    public StatSetting SuitEnergyCapacityMultiplier { get; init; } = StatSetting.Fixed(1.0);

    public StatSetting HealthRegenPerSecond { get; init; } = StatSetting.Fixed(0.0);

    public StatSetting MoveSpeedMultiplier { get; init; } = StatSetting.Fixed(1.0);

    public PlayerLoadoutSettings Loadout { get; init; } = new();
}

/// <summary>
/// Configurable Player Battle Loadout &amp; Starting Gear settings (top-up-to-minimum inventory provisioning).
/// Grants gear when SPERA Wingmen deploy, optionally on world load, or on-demand via the Give Loadout Now button.
/// </summary>
public sealed record PlayerLoadoutSettings
{
    public bool GrantOnWingmanSpawn { get; init; } = true;

    public bool AutoGrantStartingGear { get; init; }

    public bool IncludeRifle { get; init; } = true;

    public int RifleAmmoCount { get; init; } = 5;

    public bool IncludePistol { get; init; }

    public int PistolAmmoCount { get; init; }

    public bool IncludeRocketLauncher { get; init; }

    public int RocketAmmoCount { get; init; }

    public int FragGrenadeCount { get; init; }

    public int FlashbangCount { get; init; }

    public bool IncludeMedkits { get; init; } = true;

    public int MedkitCount { get; init; } = 1;

    public bool IncludeSuitBatteries { get; init; } = true;

    public int SuitBatteryCount { get; init; } = 1;

    public bool IncludeJetpackFuel { get; init; } = true;

    public int JetpackFuelCount { get; init; } = 1;
}

/// <summary>
/// Long-range Sniper Rifle overrides for vanilla rifle projectile range, spread, cadence, ADS scope zoom, and HUD distance.
/// </summary>
public sealed record SniperRifleSettings
{
    public bool Enabled { get; init; }

    public StatSetting RangeMeters { get; init; } = StatSetting.Fixed(60.0);

    public StatSetting AdsDeviationRadians { get; init; } = StatSetting.Fixed(0.0232);

    public StatSetting MinDeviationRadians { get; init; } = StatSetting.Fixed(0.0309);

    public StatSetting RoundsPerMinute { get; init; } = StatSetting.Fixed(600.0);

    public StatSetting ScopeZoomMultiplier { get; init; } = StatSetting.Fixed(1.5);

    public bool ScaleAdsSensitivityWithZoom { get; init; } = true;

    public bool MatchHudHealthBarDistanceToRange { get; init; } = true;
}

/// <summary>
/// NPC backpack/body loot tier overrides and optional secondary ground drop settings (Q7, D6-1).
/// Defaults match Space Engineers 2 vanilla loot tables so <c>new CombatDirectorProfile()</c> is 100% vanilla-inert (<c>B-02</c>).
/// </summary>
public sealed record LootDropSettings
{
    public LootPresetMode PresetMode { get; init; } = LootPresetMode.Vanilla;

    public int AmmoMinStack { get; init; } = 1;

    public int AmmoMaxStack { get; init; } = 5;

    public double ConsumableNoItemProbability { get; init; } = 0.7;

    public int ConsumableMinPicks { get; init; }

    public int ConsumableMaxPicks { get; init; } = 1;

    public double MedkitWeight { get; init; } = 1.0;

    public int MedkitMinStack { get; init; }

    public int MedkitMaxStack { get; init; } = 1;

    public double JetpackFuelWeight { get; init; } = 1.0;

    public int JetpackFuelMinStack { get; init; }

    public int JetpackFuelMaxStack { get; init; } = 1;

    public double SuitBatteryWeight { get; init; } = 1.0;

    public int SuitBatteryMinStack { get; init; }

    public int SuitBatteryMaxStack { get; init; } = 1;

    public bool EnableBoatmanRicherLoot { get; init; }

    public bool AlsoDropFloatingItems { get; init; }

    public double FloatingAutoPickupRadiusMeters { get; init; }

    /// <summary>
    /// Seeds authentic SE2 4.1.1 Frag &amp; Flashbang throwables into hostile NPC drop inventories and Supply Drops.
    /// </summary>
    public bool EnableGrenadeLootDrops { get; init; }

    public int FragGrenadeLootMaxStack { get; init; }

    public int FlashbangLootMaxStack { get; init; }

    /// <summary>
    /// Grants rare T2/T3 <c>BlockSchematicItemDefinition</c> rewards in Expedition Cargo Pods, Convoys, and Nemesis War-Chests.
    /// </summary>
    public bool EnableBlockSchematicRewards { get; init; }

    public double BlockSchematicRewardChancePercent { get; init; }
}

/// <summary>
/// Tactical smoke particle clouds (with NPC LOS occlusion) and planet weather/fog overrides.
/// </summary>
public sealed record SmokeAndWeatherSettings
{
    public bool EnableNpcSmoke { get; init; }

    public bool SmokeOnWaveArrival { get; init; }

    public StatSetting SmokeDurationSeconds { get; init; } = StatSetting.Fixed(20.0);

    public StatSetting SmokeRadiusMeters { get; init; } = StatSetting.Fixed(8.0);

    public StatSetting SmokeParticleScale { get; init; } = StatSetting.Fixed(2.5);

    public bool SmokeBlocksNpcSight { get; init; } = true;

    public WeatherDirectiveMode WeatherMode { get; init; } = WeatherDirectiveMode.Off;

    public bool StormRollsInWithWave { get; init; }

    public StatSetting WeatherDurationMinutes { get; init; } = StatSetting.Fixed(5.0);

    public StatSetting FogDensityMultiplier { get; init; } = StatSetting.Fixed(1.0);

    public bool WeatherReducesNpcSight { get; init; } = true;
}

/// <summary>
/// Grenade support settings, including automatic native Keen grenade detection and the Phase 0 <c>P0-15</c> NO-GO flag.
/// </summary>
public sealed record GrenadeSettings
{
    public bool EnableNativeKeenGrenadesWhenDetected { get; init; } = true;

    public bool EnableNpcGrenades { get; init; }

    public StatSetting GrenadeFrequencySeconds { get; init; } = StatSetting.Fixed(25.0);

    public StatSetting GrenadeFuseSeconds { get; init; } = StatSetting.Fixed(3.0);

    public StatSetting GrenadeDamageMultiplier { get; init; } = StatSetting.Fixed(1.0);

    /// <summary>
    /// Disabled due to Phase 0 <c>P0-15</c> NO-GO (<c>CreateExplosionAsync</c> produced no visible/audible explosion).
    /// Always forced to <c>false</c> by <see cref="Validation.CombatProfileSanitizer"/>.
    /// </summary>
    public bool EnableNpcFragSubstitute { get; init; }

    [JsonIgnore]
    public bool IsNpcFragSubstituteSupported => BridgeProtocolConstants.IsNpcFragSubstituteSupported;

    [JsonIgnore]
    public string NpcFragSubstituteDisabledReason => BridgeProtocolConstants.NpcFragSubstituteDisabledReason;

    public bool EnableNpcFlashbangSubstitute { get; init; }

    public StatSetting FlashbangDurationSeconds { get; init; } = StatSetting.Fixed(3.0);

    public StatSetting FlashbangRadiusMeters { get; init; } = StatSetting.Fixed(8.0);

    public bool EnableSimulatedGrenadeExplosions { get; init; }

    public bool ProtectPlayerGridsFromSimulatedGrenades { get; init; } = true;

    public StatSetting SimulatedExplosionScatterMeters { get; init; } = StatSetting.Random(4.0, 9.0);

    /// <summary>
    /// Maximum simulated grenades each individual hostile NPC may throw in combat (1–20; default 5).
    /// Prevents stealth or ambush NPCs from throwing unlimited grenades.
    /// </summary>
    public int MaxGrenadesPerNpc { get; init; } = 5;

    /// <summary>
    /// Blast radius in meters applied to simulated NPC ground grenades (0.5–4.0 m; default 1.5 m).
    /// </summary>
    public double SimulatedGrenadeExplosionRadiusMeters { get; init; } = 1.5;

    /// <summary>
    /// When <c>true</c>, NPC grenades deal zero planetary voxel crater damage
    /// while preserving flash, audio, and combat splash damage. Defaults to <c>false</c> for vanilla parity (<c>B-02</c>).
    /// </summary>
    public bool DisableGrenadeVoxelDamage { get; init; }

    /// <summary>
    /// Maximum SE2 voxel material hardness carved by grenades when <see cref="DisableGrenadeVoxelDamage"/> is <c>false</c>
    /// (0 = None, 4 = Soft ground, 6 = Vanilla FragGrenade, 8 = Stone, 10 = All).
    /// </summary>
    public int GrenadeMaxVoxelHardness { get; init; } = 6;

    /// <summary>
    /// Global explosion radius &amp; blast-wave scale multiplier for <c>RocketExplosion</c> and <c>ProjectileRocketLauncher</c>
    /// (0.10–1.50×; Vanilla = 1.00×).
    /// </summary>
    public double ExplosionRadiusScale { get; init; } = 1.0;

    /// <summary>
    /// When <c>true</c>, forces <c>MaximumVoxelHardnessAffected = 0</c> on <c>RocketExplosion</c> and <c>ProjectileRocketLauncher</c>
    /// so rockets, artillery, and grenades cause zero planetary terrain craters while keeping combat damage intact.
    /// </summary>
    public bool DisableVoxelCraterDamage { get; init; }

    /// <summary>
    /// Opt-in: allows native grenade throwers to mix real <c>FlashGrenadeItem_Server</c> throws alongside Frags.
    /// </summary>
    public bool EnableNpcNativeFlashbangs { get; init; }

    /// <summary>
    /// Share of native NPC grenade throws replaced with <c>FlashGrenade_Server</c> when <see cref="EnableNpcNativeFlashbangs"/> is enabled (0-100%).
    /// </summary>
    public double NpcNativeFlashbangSharePercent { get; init; } = 25.0;

    /// <summary>
    /// When <see cref="EnableNpcGrenades"/> is <c>false</c>, strips vanilla grenade items from spawned hostile NPC inventories.
    /// </summary>
    public bool StripVanillaNpcGrenadesWhenDisabled { get; init; }

    /// <summary>
    /// When <c>true</c>, sets <c>MaximumVoxelHardnessAffected = 0</c> on <c>JetpackExplosion</c> so exploding jetpacks carve zero craters.
    /// Defaults to <c>false</c> for vanilla parity (<c>B-02</c>).
    /// </summary>
    public bool DisableJetpackExplosionVoxelDamage { get; init; }

    /// <summary>
    /// Maximum SE2 voxel material hardness affected by rockets and artillery when <see cref="DisableVoxelCraterDamage"/> is <c>false</c>
    /// (0 = None, 4 = Soft ground only [Snow/Sand/Soil], 8 = Stone, 10 = Vanilla Max).
    /// </summary>
    public int MaxRocketVoxelHardness { get; init; } = 10;

    /// <summary>
    /// Randomized delay range (in seconds) between blasts during the 60-second 360° surround explosion test
    /// (0.5–15.0 s; default random 0.5–3.0 s).
    /// </summary>
    public StatSetting SurroundExplosionTestIntervalSeconds { get; init; } = StatSetting.Random(0.5, 3.0);
}

/// <summary>
/// Encounter director mode toggles and tuning parameters.
/// </summary>
public sealed record CombatModesSettings
{
    public WaveDirectorSettings Waves { get; init; } = new();

    public AmbushSettings Ambush { get; init; } = new();

    public ParatrooperSettings Paratroopers { get; init; } = new();

    public BossSettings Boss { get; init; } = new();

    public ChaosSettings Chaos { get; init; } = new();

    public SupplyDropSettings SupplyDrops { get; init; } = new();
}

/// <summary>
/// Contested supply drop crate scheduling, hovering beacon height, and NPC interception settings (D6-3).
/// </summary>
public sealed record SupplyDropSettings
{
    public bool Enabled { get; init; }

    public StatSetting IntervalMinutes { get; init; } = StatSetting.Fixed(6.0);

    public double SignalHoverHeightMeters { get; init; } = 3.5;

    public double NpcContestRadiusMeters { get; init; } = 85.0;

    public double DropMinDistanceMeters { get; init; } = 45.0;

    public double DropMaxDistanceMeters { get; init; } = 95.0;

    /// <summary>
    /// Duration in seconds for the single non-repeating arrival fire/smoke beacon before extinguishing and despawning the crate (default 90 s).
    /// </summary>
    public double FireBurnDurationSeconds { get; init; } = 90.0;
}

/// <summary>
/// Periodic siege wave schedule, formation, target anchor, and escalation settings.
/// </summary>
public sealed record WaveDirectorSettings
{
    public bool Enabled { get; init; }

    public StatSetting IntervalMinutes { get; init; } = StatSetting.Fixed(5.0);

    public WaveFormationMode Formation { get; init; } = WaveFormationMode.Approach;

    public WaveTargetMode Target { get; init; } = WaveTargetMode.Base;

    public double SpawnMinRadiusMeters { get; init; } = 80.0;

    public double SpawnMaxRadiusMeters { get; init; } = 130.0;

    public bool EscalateOverTime { get; init; } = true;

    public double EscalationPercentPerWave { get; init; } = 15.0;
}

/// <summary>
/// False-Safety ambush director settings when lingering in a cleared grid.
/// </summary>
public sealed record AmbushSettings
{
    public bool Enabled { get; init; }

    public StatSetting LingerMinutes { get; init; } = StatSetting.Fixed(5.0);

    public StatSetting SquadSize { get; init; } = StatSetting.Random(2.0, 6.0);
}

/// <summary>
/// Paratrooper drop director settings (D6).
/// </summary>
public sealed record ParatrooperSettings
{
    public bool Enabled { get; init; }

    public ParatrooperDropTarget DropTarget { get; init; } = ParatrooperDropTarget.Player;

    public ParatrooperDropPattern DropPattern { get; init; } = ParatrooperDropPattern.Randomize;

    public StatSetting DropHeightMeters { get; init; } = StatSetting.Fixed(35.0);

    public StatSetting SquadSize { get; init; } = StatSetting.Random(3.0, 6.0);

    public bool SpawnArrivalSmokeAndFlare { get; init; } = true;

    /// <summary>
    /// Uses native SE2 4.1.1 Jetpack NPC variants for aerial paratrooper drops instead of purely gravity-falling ground troops.
    /// </summary>
    public bool UseJetpackAirborneTroopers { get; init; }

    public double JetpackTrooperSharePercent { get; init; } = 60.0;
}

/// <summary>
/// Protocol: RAMBO boss encounter settings with dedicated boss HP and selectable loadout (D4).
/// </summary>
public sealed record BossSettings
{
    public bool Enabled { get; init; }

    public RamboWeaponMode WeaponMode { get; init; } = RamboWeaponMode.HeavyRifle;

    public StatSetting BossHealth { get; init; } = new()
    {
        Mode = StatSettingMode.Fixed,
        Value = 3300.0,
        Min = 1500.0,
        Max = 5000.0
    };

    public StatSetting BossSightRangeMeters { get; init; } = StatSetting.Fixed(120.0);

    public StatSetting BossAccuracyMultiplier { get; init; } = StatSetting.Fixed(1.6);

    public StatSetting BossSpeedMultiplier { get; init; } = StatSetting.Fixed(1.25);

    public StatSetting EscortGuardCount { get; init; } = StatSetting.Random(0.0, 4.0);

    public bool RocketsOnlyAgainstShipsAndBases { get; init; } = true;

    public StatSetting RocketCooldownSeconds { get; init; } = StatSetting.Fixed(3.8);

    public bool DropBonusWeaponAndSuppliesOnDeath { get; init; } = true;

    /// <summary>
    /// Enables a native SE2 4.1.1 Jetpack suit for the Rambo boss unit.
    /// </summary>
    public bool EnableJetpackBoss { get; init; }

    /// <summary>
    /// Share of Rambo's escort guards spawned as native Jetpack troopers (0-100%).
    /// </summary>
    public double JetpackEscortSharePercent { get; init; } = 50.0;

    /// <summary>
    /// Scales or shields the Rambo boss's jetpack weak-spot durability proportionally to boss health.
    /// </summary>
    public bool ScaleBossBackpackWeakSpot { get; init; } = true;

    /// <summary>
    /// Prevents instant backpack malfunction shoot-downs against the active Jetpack Rambo boss.
    /// </summary>
    public bool DisableBackpackInstantMalfunction { get; init; } = true;
}

/// <summary>
/// Complete Chaos encounter doctrine randomizer settings.
/// </summary>
public sealed record ChaosSettings
{
    public bool Enabled { get; init; }

    public bool RandomizeDoctrinePerEncounter { get; init; } = true;
}

/// <summary>
/// Runtime performance and save-safety guardrails (D5, D9, Section 4).
/// </summary>
public sealed record SafetyGuardSettings
{
    public int MaxActivePluginNpcs { get; init; } = BridgeProtocolConstants.DefaultActiveNpcCap;

    public double AutoDespawnDistanceMeters { get; init; } = BridgeProtocolConstants.DefaultAutoDespawnDistanceMeters;

    public int MaxSpawnsPerFrame { get; init; } = BridgeProtocolConstants.MaxSpawnsPerFrame;

    public bool DespawnPluginNpcsOnSaveOrUnload { get; init; } = true;

    public double BaseDetectionRadiusMeters { get; init; } = BridgeProtocolConstants.DefaultBaseDetectionRadiusMeters;

    public DeadNpcCleanupMode DeadNpcCleanup { get; init; } = DeadNpcCleanupMode.Off;

    /// <summary>
    /// When <see langword="false"/> (default), Combat Director stays paused in Vanilla Standby inside Creative worlds
    /// so ship-building sessions (e.g. launched via Grid Designer) never spawn wingmen, loadouts, or hostiles.
    /// </summary>
    public bool AllowInCreativeWorlds { get; init; }

    /// <summary>
    /// When <see langword="true"/> (default), automatically clears leftover plugin NPCs, unclaimed plugin encounter grids,
    /// supply drops, and plugin weather/smoke whenever starting a new game or loading a saved world (player-owned grids are never touched).
    /// </summary>
    public bool AutoClearPreviousOnWorldLoad { get; init; } = true;

    /// <summary>
    /// When <see langword="true"/> (default), automatically equips the configured Battle Loadout and deploys <c>Valkyrie-1</c>
    /// once per Survival world load with a 12-second anti-ambush grace window.
    /// </summary>
    public bool AutoDeploySupportOnWorldStart { get; init; } = true;
}

/// <summary>
/// Phase 7 planetary operations, long-range objectives, grid capture, base escalation, and night stealth settings.
/// </summary>
public sealed record WorldOperationsSettings
{
    public ExpeditionSupplyDropSettings ExpeditionDrops { get; init; } = new();

    public GridCaptureSettings GridCapture { get; init; } = new();

    public ConvoySettings Convoys { get; init; } = new();

    public EnemyBunkerSettings EnemyBunkers { get; init; } = new();

    public EmergencyEvacuationSettings Evacuation { get; init; } = new();

    public VipRescueSettings VipRescue { get; init; } = new();

    public LandingEncounterSettings LandingEncounters { get; init; } = new();

    public BaseSiegeEscalationSettings BaseEscalation { get; init; } = new();

    public NightStealthSettings NightStealth { get; init; } = new();
}

/// <summary>
/// Long-range high-value crashed cargo pods and derelict satellites contested by NPC salvage squads (D7-1).
/// </summary>
public sealed record ExpeditionSupplyDropSettings
{
    public bool Enabled { get; init; }

    public StatSetting IntervalMinutes { get; init; } = StatSetting.Fixed(12.0);

    public StatSetting DistanceKilometers { get; init; } = StatSetting.Random(1.5, 3.2);

    public StatSetting SalvageCountdownMinutes { get; init; } = StatSetting.Fixed(5.0);

    public bool IncludeDerelictSatellites { get; init; } = true;

    public StatSetting SalvageSquadSize { get; init; } = StatSetting.Fixed(4.0);
}

/// <summary>
/// Offensive grid capture and optional defensive base-antenna flag defense settings (D7-2).
/// </summary>
public sealed record GridCaptureSettings
{
    public bool EnableOffensiveGridCapture { get; init; }

    public StatSetting CaptureHoldSeconds { get; init; } = StatSetting.Fixed(25.0);

    public double CaptureRadiusMeters { get; init; } = 6.5;

    public bool EnableDefendBaseAntennaFlag { get; init; }

    public StatSetting EnemyAntennaHackSeconds { get; init; } = StatSetting.Fixed(30.0);
}

/// <summary>
/// Planetary surface convoy ambush &amp; friendly escort mission settings (D7-3).
/// </summary>
public sealed record ConvoySettings
{
    public bool Enabled { get; init; }

    public StatSetting IntervalMinutes { get; init; } = StatSetting.Fixed(15.0);

    public ConvoyMissionType MissionType { get; init; } = ConvoyMissionType.HostileAmbushTarget;

    public StatSetting RouteLengthKilometers { get; init; } = StatSetting.Random(1.8, 3.2);

    public StatSetting ConvoySpeedMetersPerSecond { get; init; } = StatSetting.Fixed(10.0);

    public StatSetting EscortGuardCount { get; init; } = StatSetting.Fixed(4.0);
}

/// <summary>
/// Forward prefabricated vanilla-block enemy command bunkers dispatching scouting parties (D7-5).
/// </summary>
public sealed record EnemyBunkerSettings
{
    public bool Enabled { get; init; }

    public int MaxActiveBunkers { get; init; } = 2;

    public StatSetting SpawnDistanceMeters { get; init; } = StatSetting.Random(900.0, 1800.0);

    public StatSetting ScoutIntervalMinutes { get; init; } = StatSetting.Fixed(6.0);

    public bool EnableEmconRadioSilenceBonus { get; init; } = true;
}

/// <summary>
/// Catastrophic base evacuation countdown and extraction safe-zone settings (D7-9).
/// </summary>
public sealed record EmergencyEvacuationSettings
{
    public bool Enabled { get; init; }

    public StatSetting CountdownMinutes { get; init; } = StatSetting.Fixed(10.0);

    public StatSetting ExtractionDistanceKilometers { get; init; } = StatSetting.Fixed(2.5);

    public bool HardcoreDestroyGridOnMeltdown { get; init; }

    /// <summary>
    /// Target meltdown destruction &amp; shockwave radius in meters (15–80 m; default 45 m).
    /// </summary>
    public double MeltdownBlastRadiusMeters { get; init; } = 45.0;

    /// <summary>
    /// Whether meltdown detonation physics centers are buried below ground (maximum cratering) or at ground level (0 m).
    /// </summary>
    public MeltdownDetonationPlacement DetonationPlacement { get; init; } = MeltdownDetonationPlacement.BelowGround;

    /// <summary>
    /// Burial depth in meters below terrain surface when <see cref="DetonationPlacement"/> is <see cref="MeltdownDetonationPlacement.BelowGround"/> (1–15 m; default 4 m).
    /// </summary>
    public double SubsurfaceDepthMeters { get; init; } = 4.0;

    /// <summary>
    /// Where <c>MELTDOWN CORE</c> locks when Evacuation starts (default: exact player activation position).
    /// </summary>
    public MeltdownCenterMode CoreCenterMode { get; init; } = MeltdownCenterMode.PlayerActivationPosition;

    /// <summary>
    /// Spawns a Ground-Zero Fallout Windstorm (<c>SandStormWeatherEvent</c>) expanding outward from <c>MELTDOWN CORE</c>
    /// to the extraction safe zone radius on detonation (~75 s, auto-clears cleanly).
    /// </summary>
    public bool SpawnFalloutWindstormOnDetonation { get; init; } = true;
}

/// <summary>
/// Crashed friendly SPERA pilot rescue and passenger-seat extraction settings (D7-10).
/// </summary>
public sealed record VipRescueSettings
{
    public bool Enabled { get; init; }

    public StatSetting IntervalMinutes { get; init; } = StatSetting.Fixed(18.0);

    public StatSetting CrashDistanceKilometers { get; init; } = StatSetting.Random(1.2, 2.5);

    public bool PromoteRescuedVipToWingman { get; init; } = true;
}

/// <summary>
/// Orbital drop-pod and landing encounter grid settings (D7-7).
/// </summary>
public sealed record LandingEncounterSettings
{
    public bool Enabled { get; init; }

    public StatSetting IntervalMinutes { get; init; } = StatSetting.Fixed(14.0);

    public bool EnableExplosiveDropPodTouchdown { get; init; } = true;

    public StatSetting SquadSize { get; init; } = StatSetting.Fixed(4.0);
}

/// <summary>
/// Dynamic siege scaling from player base footprint, power output, and turrets plus sabotage/artillery/flankers (D7-4, D7-5).
/// </summary>
public sealed record BaseSiegeEscalationSettings
{
    public bool Enabled { get; init; }

    public bool ScaleByBlockFootprint { get; init; } = true;

    public bool ScaleByPowerOutput { get; init; } = true;

    public bool ScaleByActiveTurrets { get; init; } = true;

    public bool EnablePreSiegeReconScout { get; init; } = true;

    public bool EnableArtilleryBombardmentAtHighTier { get; init; } = true;

    public bool EnableJumpPackRoofFlankers { get; init; } = true;

    /// <summary>
    /// Upgrades high-tier roof flankers to native SE2 4.1.1 Jetpack NPCs when detected.
    /// </summary>
    public bool UseNativeJetpackRoofFlankers { get; init; } = true;

    public bool EnablePowerBlackoutSaboteurs { get; init; }
}

/// <summary>
/// Nighttime darkness crouch-ambush, flashlight-cone outpost stealth, and cover-to-cover movement doctrine (D7-11).
/// </summary>
public sealed record NightStealthSettings
{
    public bool EnableNightDarknessAmbush { get; init; }

    public StatSetting NightAmbushHoldFireMeters { get; init; } = StatSetting.Fixed(15.0);

    public StatSetting NightStalkSpeedMultiplier { get; init; } = StatSetting.Fixed(0.42);

    public bool NightCrouchStalking { get; init; } = true;

    public bool EnableFlashlightConeOutposts { get; init; }

    public StatSetting GuardFlashlightConeDegrees { get; init; } = StatSetting.Fixed(38.0);

    public StatSetting GuardFlashlightRangeMeters { get; init; } = StatSetting.Fixed(32.0);

    public StatSetting PlayerLightsOnDetectionMeters { get; init; } = StatSetting.Fixed(95.0);

    public CoverMovementDoctrine CoverDoctrine { get; init; } = CoverMovementDoctrine.Vanilla;

    /// <summary>
    /// Enables native SE2 4.1.1 tactical suit Night Vision (<c>NightVisionSessionComponent</c>) while profile is active.
    /// </summary>
    public bool EnableTacticalSuitNightVision { get; init; }
}

/// <summary>
/// Allied SPERA Wingmen and persistent Bounty/Nemesis campaign settings (D7-6, D7-8).
/// </summary>
public sealed record AlliesAndCampaignSettings
{
    public WingmanSettings Wingman { get; init; } = new();

    public NemesisSystemSettings Nemesis { get; init; } = new();
}

/// <summary>
/// Friendly SPERA Wingman/Wingwoman ally settings (D7-8).
/// </summary>
public sealed record WingmanSettings
{
    public bool Enabled { get; init; }

    public WingmanGenderMode GenderMode { get; init; } = WingmanGenderMode.Female;

    public string Callsign { get; init; } = "Valkyrie-1";

    public WingmanOrderMode Order { get; init; } = WingmanOrderMode.FollowAndAssist;

    public StatSetting HealthMultiplier { get; init; } = StatSetting.Fixed(3.0);

    public StatSetting AccuracyMultiplier { get; init; } = StatSetting.Fixed(1.35);

    public bool AutoBoardPlayerVehicle { get; init; } = true;

    public bool EnableLastStandPlayerRevive { get; init; } = true;

    public StatSetting RespawnCooldownSeconds { get; init; } = StatSetting.Fixed(90.0);

    /// <summary>
    /// Enables high-frequency SWAT buddy radio callouts and 3D spatial combat chatter (<c>F-01</c>).
    /// </summary>
    public bool EnableTalkativeComms { get; init; }
}

/// <summary>
/// Recurring Bounty &amp; Nemesis rival progression and Requisition support settings (D7-6).
/// </summary>
public sealed record NemesisSystemSettings
{
    public bool Enabled { get; init; }

    public bool AutoAmbushReturningNemesis { get; init; } = true;

    public double RetreatHealthThresholdPercent { get; init; } = 18.0;

    public StatSetting LegendaryLootMultiplier { get; init; } = StatSetting.Fixed(3.0);

    public bool EnableRequisitionSupport { get; init; } = true;

    /// <summary>
    /// Allows high-threat Nemesis bosses to spawn in native SE2 4.1.1 Jetpack combat suits.
    /// </summary>
    public bool AllowJetpackNemesis { get; init; } = true;
}

/// <summary>
/// Dynamic in-game combat music, 3D NPC voice barks, and WPF custom soundtrack/radio deck settings (D7-12).
/// </summary>
public sealed record TacticalAudioSettings
{
    public CombatMusicMode MusicMode { get; init; } = CombatMusicMode.VanillaDefault;

    public bool EnableEnhancedNpcVoiceBarks { get; init; }

    public bool EnableCompanionRadioComms { get; init; }

    public bool EnableWindowsTtsRadioAnnouncer { get; init; }

    public double CompanionMusicVolumePercent { get; init; } = 65.0;

    public double CompanionCommsVolumePercent { get; init; } = 80.0;

    public string? CustomMusicFolderPath { get; init; }

    public string? CustomCommsFolderPath { get; init; }

    public bool EnableInGameComputerSuitVocals { get; init; }

    public bool EnableOrdnanceInboundWarnings { get; init; }

    public bool EnableSwatWingmanComms { get; init; }

    public bool EnablePreAmbushEerieSilence { get; init; }

    public double PreAmbushSilenceSeconds { get; init; } = 5.5;

    public bool EnableNightStalkerSpatialAudio { get; init; }

    public bool EnablePeacefulAmbientSoundscape { get; init; }

    public TacticalRadioVoiceStyle RadioVoiceStyle { get; init; } = TacticalRadioVoiceStyle.MixedFemaleForwardCrew;

    public double RadioCalloutCooldownSeconds { get; init; } = 4.0;

    public bool AddRadioSquelchFilter { get; init; } = true;
}
