using System.Text.Json.Serialization;

namespace SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Controls whether a stat uses a single fixed value or rolls uniformly between <see cref="StatSetting.Min"/> and <see cref="StatSetting.Max"/>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StatSettingMode
{
    Fixed = 0,
    Random = 1
}

/// <summary>
/// Built-in and custom loot tier behavior modes for NPC kill drops.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LootPresetMode
{
    Vanilla = 0,
    Generous = 1,
    SupplyLine = 2,
    Custom = 3
}

/// <summary>
/// Weather directive modes supported via SE2's <c>PlanetWeatherComponent</c>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WeatherDirectiveMode
{
    Off = 0,
    Rain = 1,
    DenseRain = 2,
    AcidRain = 3,
    Snow = 4,
    Snowstorm = 5,
    Sandstorm = 6,
    MeteorShower = 7,
    Random = 8
}

/// <summary>
/// Spawn geometry formations used by <c>WaveDirector</c>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WaveFormationMode
{
    Approach = 0,
    Pincer = 1,
    Surround360 = 2,
    Random = 3
}

/// <summary>
/// Primary target anchor used by <c>WaveDirector</c>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WaveTargetMode
{
    Base = 0,
    Player = 1,
    Nearest = 2,
    Antenna = 3,
    PlayerVehicle = 4,
    PriorityAuto = 5
}

/// <summary>
/// Target selection mode for paratrooper drops (D6).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ParatrooperDropTarget
{
    Player = 0,
    Base = 1,
    Random = 2,
    Antenna = 3,
    PlayerVehicle = 4
}

/// <summary>
/// Drop-zone dispersion pattern for paratrooper drops (D6).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ParatrooperDropPattern
{
    Randomize = 0,
    BullseyeCenter = 1,
    PerimeterCircle = 2,
    HighGroundHilltop = 3,
    TightCluster = 4,
    ScatterRandom = 5
}

/// <summary>
/// Weapon loadout selectable for the Rambo boss encounter (D4).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RamboWeaponMode
{
    HeavyRifle = 0,
    RocketAndRifleHybrid = 1,
    RocketBarrage = 2
}

/// <summary>
/// Allied SPERA Wingman/Wingwoman composition mode (Phase 7 D7-8).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WingmanGenderMode
{
    Male = 0,
    Female = 1,
    DuoMaleAndFemale = 2,
    Random = 3
}

/// <summary>
/// Tactical behavior orders for friendly SPERA Wingmen (Phase 7 D7-8).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WingmanOrderMode
{
    FollowAndAssist = 0,
    HoldPosition = 1,
    GuardBase = 2,
    FieldMedic = 3
}

/// <summary>
/// Mission variant for planetary surface convoy encounters (Phase 7 D7-3).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConvoyMissionType
{
    HostileAmbushTarget = 0,
    FriendlyEscort = 1,
    Random = 2
}

/// <summary>
/// Cover-to-cover bounding doctrine for NPC squads (Phase 7 D7-11).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CoverMovementDoctrine
{
    Vanilla = 0,
    TacticalCoverBound = 1,
    AggressiveLeapfrog = 2
}

/// <summary>
/// Combat music playback mode across SE2's native playlist and the WPF custom audio deck (Phase 7 D7-12).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CombatMusicMode
{
    VanillaDefault = 0,
    ForceInGameCombatTheme = 1,
    CompanionCustomSoundtrack = 2,
    HybridBoth = 3
}

/// <summary>
/// Archetype specialization for recurring Bounty/Nemesis rivals (Phase 7 D7-6).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NemesisArchetype
{
    IroncladJuggernaut = 0,
    GhostSniper = 1,
    PyroRocketeer = 2,
    NightStalker = 3,
    ShockCommander = 4
}

/// <summary>
/// Spendable tactical call-in types purchased with Nemesis/Operation Requisition Points (Phase 7 D7-6).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RequisitionSupportKind
{
    AlliedSupplyDrop = 0,
    WingmanReinforcement = 1,
    OrbitalSmokeScreen = 2,
    DangerCloseArtillery = 3
}

/// <summary>
/// Radio cast voice routing style for tactical HUD/comms callouts (Phase 8 D8-1).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TacticalRadioVoiceStyle
{
    MixedFemaleForwardCrew = 0,
    ShipAiAthenaOnly = 1,
    MilitaryCommandAndSwat = 2
}

/// <summary>
/// Distinct spoken radio persona profiles (Phase 8 D8-1).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TacticalVoicePersona
{
    AthenaShipAi = 0,
    ArtemisOverwatch = 1,
    ValkyrieFemaleSwat = 2,
    ReaperMaleSwat = 3,
    WarAnnouncerMale = 4
}

/// <summary>
/// Priority tier for lossless combat cue scheduling so critical ordnance warnings preempt chatter (Phase 8 D8-6).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TacticalCuePriority
{
    Ambient = 0,
    SquadChatter = 1,
    Operations = 2,
    HighAlert = 3,
    CriticalOrdnance = 4
}

/// <summary>
/// Controls automatic removal of dead NPC ragdoll corpses while preserving living NPCs and dropped loot backpacks.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DeadNpcCleanupMode
{
    Off = 0,
    Immediate = 1,
    Every30Seconds = 2
}

/// <summary>
/// Vertical placement for Emergency Evacuation / Meltdown physics detonation centers relative to planetary terrain.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MeltdownDetonationPlacement
{
    BelowGround = 0,
    GroundLevel = 1
}

/// <summary>
/// Origin anchor used when locking the <c>MELTDOWN CORE</c> epicenter on Emergency Evacuation start.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MeltdownCenterMode
{
    PlayerActivationPosition = 0,
    NearestPlayerBase = 1
}
