using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.Contracts.Audio;

/// <summary>
/// Resolved tactical vocal prompt combining text, default radio persona, and scheduling priority (Phase 8 D8-2 / D8-3).
/// </summary>
public sealed record ResolvedTacticalVocal(
    string CueKey,
    string SpokenText,
    TacticalVoicePersona Persona,
    TacticalCuePriority Priority,
    bool UseRadioSquelch);

/// <summary>
/// Pure, zero-dependency catalog of 100+ categorized war, space-battle, incoming-ordnance, night-ops stealth,
/// world-operations, and allied SWAT/SPERA Wingman radio callouts with female-forward persona routing.
/// </summary>
public static class TacticalVocalCatalog
{
    public static class CueKeys
    {
        public const string ArtilleryInbound = "ArtilleryInbound";
        public const string RequisitionArtillerySplash = "RequisitionArtillerySplash";
        public const string RocketsInbound = "RocketsInbound";
        public const string ShipCombatEvasive = "ShipCombatEvasive";
        public const string GrenadeInbound = "GrenadeInbound";
        public const string RedAlertBattleStations = "RedAlertBattleStations";
        public const string BogiesApproaching = "BogiesApproaching";
        public const string DropPodsAndAirborne = "DropPodsAndAirborne";
        public const string SabotageAndAntennaHack = "SabotageAndAntennaHack";
        public const string TurretsEngaging = "TurretsEngaging";
        public const string TurretsOffline = "TurretsOffline";
        public const string NightOpsTransition = "NightOpsTransition";
        public const string NightStalkerAnomaly = "NightStalkerAnomaly";
        public const string LightDisciplineCompromised = "LightDisciplineCompromised";
        public const string PreAmbushWindSilence = "PreAmbushWindSilence";
        public const string SuitCriticalHealth = "SuitCriticalHealth";
        public const string SuitLowHydrogen = "SuitLowHydrogen";
        public const string SectorAllClear = "SectorAllClear";

        // SWAT / SPERA Wingman Buddy Channel (D8-2)
        public const string WingmanDeployed = "WingmanDeployed";
        public const string WingmanContactIncoming = "WingmanContactIncoming";
        public const string WingmanSixCheck = "WingmanSixCheck";
        public const string WingmanTangoDown = "WingmanTangoDown";
        public const string WingmanTakingFire = "WingmanTakingFire";
        public const string WingmanOrderFollow = "WingmanOrderFollow";
        public const string WingmanOrderHold = "WingmanOrderHold";
        public const string WingmanOrderGuard = "WingmanOrderGuard";
        public const string WingmanOrderMedic = "WingmanOrderMedic";
        public const string WingmanVehicleBoard = "WingmanVehicleBoard";
        public const string WingmanRevive = "WingmanRevive";

        // Phase 7 Operations & Nemesis cues
        public const string ExpeditionDrop = "ExpeditionDrop";
        public const string HostileConvoy = "HostileConvoy";
        public const string FriendlyConvoy = "FriendlyConvoy";
        public const string EnemyBunker = "EnemyBunker";
        public const string EvacuationStarted = "EvacuationStarted";
        public const string EvacuationCountdown120 = "EvacuationCountdown120";
        public const string EvacuationCountdown60 = "EvacuationCountdown60";
        public const string EvacuationCountdown30 = "EvacuationCountdown30";
        public const string EvacuationCountdown10 = "EvacuationCountdown10";
        public const string EvacuationSucceeded = "EvacuationSucceeded";
        public const string EvacuationFailed = "EvacuationFailed";
        public const string VipRescue = "VipRescue";
        public const string VipBoarded = "VipBoarded";
        public const string VipRescued = "VipRescued";
        public const string NemesisArrived = "NemesisArrived";
        public const string NemesisRetreating = "NemesisRetreating";
        public const string NemesisDefeated = "NemesisDefeated";
        public const string ReconScoutSpotted = "ReconScoutSpotted";
        public const string ReconScoutEliminated = "ReconScoutEliminated";
        public const string GridCaptured = "GridCaptured";
        public const string RequisitionOrbitalSmoke = "RequisitionOrbitalSmoke";
        public const string RequisitionSupplyDrop = "RequisitionSupplyDrop";
        public const string RequisitionWingman = "RequisitionWingman";

        // 4.1.1.84 Jetpack & Malfunction tactical cues
        public const string JetpackHostileInbound = "JetpackHostileInbound";
        public const string BackpackMalfunction = "BackpackMalfunction";

        // F-01 War Demo & Talkative Buddy Comms cues
        public const string WingmanWarDemoReady = "WingmanWarDemoReady";
        public const string WingmanSniperCallout = "WingmanSniperCallout";
        public const string WingmanParatrooperCallout = "WingmanParatrooperCallout";
        public const string WingmanStormCallout = "WingmanStormCallout";
        public const string WingmanSupplyCallout = "WingmanSupplyCallout";
        public const string WingmanBossCallout = "WingmanBossCallout";
        public const string WingmanGrenadeCallout = "WingmanGrenadeCallout";
        public const string WingmanCooldownClear = "WingmanCooldownClear";

        // Guided War Demo 5-Wave Male Announcer Broadcasts
        public const string WarDemoAnnouncePrep = "WarDemoAnnouncePrep";
        public const string WarDemoAnnounceWave1 = "WarDemoAnnounceWave1";
        public const string WarDemoAnnounceWave2 = "WarDemoAnnounceWave2";
        public const string WarDemoAnnounceWave3 = "WarDemoAnnounceWave3";
        public const string WarDemoAnnounceWave4 = "WarDemoAnnounceWave4";
        public const string WarDemoAnnounceWave5 = "WarDemoAnnounceWave5";
        public const string WarDemoAnnounceCooldown = "WarDemoAnnounceCooldown";
        public const string WarDemoAnnounceComplete = "WarDemoAnnounceComplete";
        public const string WarDemoAnnounceSurroundExplosions = "WarDemoAnnounceSurroundExplosions";
    }

    private sealed record CuePoolDefinition(
        TacticalVoicePersona DefaultPersona,
        TacticalCuePriority Priority,
        bool UseRadioSquelch,
        string[] Lines);

    private static readonly IReadOnlyDictionary<string, CuePoolDefinition> Pools =
        new Dictionary<string, CuePoolDefinition>(StringComparer.OrdinalIgnoreCase)
        {
            [CueKeys.ArtilleryInbound] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Warning. Artillery shells inbound! Take cover immediately!",
                    "Trajectory alert. Incoming artillery barrage — brace for impact!",
                    "High-angle artillery shells inbound on your grid! Clear the impact zone!",
                    "Ballistic warning. Enemy mortar fire dropping on perimeter!",
                    "Artillery inbound! Move off target coordinates now!"
                ]),

            [CueKeys.RequisitionArtillerySplash] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: true,
                [
                    "Danger close! Friendly artillery splash in three seconds!",
                    "Overwatch to Ground Lead — shells away, keep heads down!",
                    "Fire mission live. Impact on marked hostile coordinates!"
                ]),

            [CueKeys.RocketsInbound] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Rockets inbound! Evasive maneuvers!",
                    "Warning — missiles inbound! Break, break!",
                    "High-velocity warhead inbound! Evade immediately!",
                    "Incoming rocket launch detected — boost lateral now!",
                    "Missile alert! Hostile heavy ordnance tracking your vector!"
                ]),

            [CueKeys.ShipCombatEvasive] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Helm, evasive maneuvers! Hostile lock on hull!",
                    "Battle stations! Thrusters hot — execute evasive pattern delta!",
                    "Incoming ordnance on vessel — roll and burn!",
                    "Missiles inbound on craft! Hard bank, evasive maneuvers!",
                    "Hostile fire tracking ship hull — engage evasive burn!"
                ]),

            [CueKeys.GrenadeInbound] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Grenade out — clear the blast zone!",
                    "Live explosive nearby — move, move!",
                    "Proximity alert — frag charge landing close!",
                    "Warning! Grenade fuse hot near your position!"
                ]),

            [CueKeys.RedAlertBattleStations] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: false,
                [
                    "Red Alert! All hands to battle stations!",
                    "Condition Red! Hostile assault force breaching perimeter!",
                    "Battle stations! Tactical threat level critical!",
                    "Red Alert! Defense grid hot — prepare to repel hostiles!",
                    "Combat alert! Multiple hostile signatures converging on sector!"
                ]),

            [CueKeys.BogiesApproaching] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: true,
                [
                    "Bogies approaching! Multiple hostile signatures on radar.",
                    "Overwatch to Ground Lead — bogies inbound on your vector.",
                    "Radar contact! Hostile strike team closing fast.",
                    "Perimeter sensors tripped — bandits approaching from flank.",
                    "Heads up, Lead — fresh hostile wave moving into range."
                ]),

            [CueKeys.DropPodsAndAirborne] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: true,
                [
                    "Orbital drop-pods inbound — impact imminent!",
                    "Thermal spikes in upper atmosphere — drop-pods incoming!",
                    "Airborne paratroopers descending on your sector — eyes up!",
                    "Bogies dropping from high altitude! Watch the sky!",
                    "Raider assault pods breaching cloud cover — weapons free!"
                ]),

            [CueKeys.SabotageAndAntennaHack] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: false,
                [
                    "Warning — blackout saboteurs targeting base power grid!",
                    "Security alert! Unauthorized enemy hack on base communications antenna!",
                    "Base power brownout detected — backup batteries discharging!",
                    "Saboteur team infiltrating generator array — intercept immediately!"
                ]),

            [CueKeys.TurretsEngaging] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.Operations,
                UseRadioSquelch: false,
                [
                    "Point-defense turrets engaging hostile targets.",
                    "Automated base defenses tracking incoming bogies.",
                    "Perimeter turrets live — opening fire."
                ]),

            [CueKeys.TurretsOffline] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: false,
                [
                    "Warning — perimeter defense turrets offline!",
                    "Base turret grid unpowered — manual defense required!"
                ]),

            [CueKeys.NightOpsTransition] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.Operations,
                UseRadioSquelch: false,
                [
                    "Nightfall across sector. Engaging low-light stealth protocol.",
                    "Solar elevation below horizon — hostile night-stalker risk elevated.",
                    "Darkness confirmed. Recommend light discipline on open terrain."
                ]),

            [CueKeys.NightStalkerAnomaly] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: true,
                [
                    "Acoustic sensor anomaly... quiet movement detected in the dark.",
                    "Low-light thermal ghost nearby — check your corners.",
                    "Stay sharp, Lead — stealth contacts creeping in the shadows."
                ]),

            [CueKeys.LightDisciplineCompromised] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: false,
                [
                    "Light discipline compromised! Enemy spotters have your suit beam!",
                    "Warning — headlights detected by hostile night patrols!"
                ]),

            [CueKeys.PreAmbushWindSilence] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.Ambient,
                UseRadioSquelch: true,
                [
                    "Hold up... everything just went quiet. Stay frosty."
                ]),

            [CueKeys.SuitCriticalHealth] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: false,
                [
                    "Vital signs critical — administer medkit immediately!",
                    "Suit integrity failing — seek hard cover now!",
                    "Medical warning — trauma threshold reached!"
                ]),

            [CueKeys.SuitLowHydrogen] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.Operations,
                UseRadioSquelch: false,
                [
                    "Jetpack hydrogen reserves critical — watch your altitude!",
                    "Thruster fuel low — conserve burns!"
                ]),

            [CueKeys.SectorAllClear] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.SquadChatter,
                UseRadioSquelch: false,
                [
                    "Sector clear. Standing down from Red Alert.",
                    "All hostile contacts neutralized. Returning to normal watch.",
                    "Perimeter secure. Threat status downgraded to green."
                ]),

            // === SWAT / SPERA Companion Buddy Channel (D8-2) ===
            [CueKeys.WingmanDeployed] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Valkyrie-1 on station. On your six, Lead.",
                    "Squad link green — stay fluid, I'm right behind you.",
                    "Locked and loaded. Lead the way, Commander.",
                    "Fireteam checks in — rifles hot and ready."
                ]),

            [CueKeys.WingmanContactIncoming] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: true,
                [
                    "We've got incoming! Weapons up!",
                    "Contacts closing fast — check your sectors!",
                    "Hostiles front! Stay fluid, moving to engage!",
                    "Eyes sharp — we've got bogies pushing our flank!",
                    "Contact! Shifting angles, stay fluid!"
                ]),

            [CueKeys.WingmanSixCheck] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.SquadChatter,
                UseRadioSquelch: true,
                [
                    "On your six.",
                    "Right with you — stay fluid, check corners.",
                    "Covering your flank — keep moving.",
                    "Rear sector clear. Push up when ready.",
                    "Stacking on your six — eyes peeled."
                ]),

            [CueKeys.WingmanTangoDown] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.SquadChatter,
                UseRadioSquelch: true,
                [
                    "Tango down!",
                    "Scratch one hostile!",
                    "Target neutralized — scanning for next!",
                    "Threat dropped! Keep pressure on them!",
                    "Hostile down — shifting fire!"
                ]),

            [CueKeys.WingmanTakingFire] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: true,
                [
                    "Taking fire on your flank — shifting cover!",
                    "Contact pinning me down — returning fire!",
                    "Took a hit — suit holding, stay on target!",
                    "Changing mags — cover me!"
                ]),

            [CueKeys.WingmanOrderFollow] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.SquadChatter,
                UseRadioSquelch: true,
                [
                    "Copy, forming on your six — staying fluid.",
                    "Roger that — moving with you, Lead."
                ]),

            [CueKeys.WingmanOrderHold] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.SquadChatter,
                UseRadioSquelch: true,
                [
                    "Copy that — holding overwatch right here.",
                    "Anchor set — locking down this lane."
                ]),

            [CueKeys.WingmanOrderGuard] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.SquadChatter,
                UseRadioSquelch: true,
                [
                    "Roger, locking down base perimeter.",
                    "Defending base grid — nothing gets past us."
                ]),

            [CueKeys.WingmanOrderMedic] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.SquadChatter,
                UseRadioSquelch: true,
                [
                    "Copy, trauma kit ready — sticking close to you.",
                    "Field medic active — call out if you take heavy fire."
                ]),

            [CueKeys.WingmanVehicleBoard] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.SquadChatter,
                UseRadioSquelch: true,
                [
                    "In the seat — punch it!",
                    "Aboard and strapped in — roll out, Lead!",
                    "Passenger seat secure — let's move!"
                ]),

            [CueKeys.WingmanRevive] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: true,
                [
                    "You're hit hard! Popping smoke — applying medkit now!",
                    "I've got you, Lead! Smoke out — medkit applied!",
                    "Hold tight — smoke deployed, patching you up with a medkit!"
                ]),

            // === Phase 7 World Operations & Nemesis ===
            [CueKeys.ExpeditionDrop] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Long-range telemetry — high-value crashed supply pod detected. Salvage clock ticking.",
                    "Derelict orbital crate spotted on radar — enemy salvage teams converging."
                ]),

            [CueKeys.HostileConvoy] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Warning. Armored Renegade convoy moving across sector — intercept authorized.",
                    "Hostile supply rover spotted on surface route — weapons free."
                ]),

            [CueKeys.FriendlyConvoy] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Allied SPERA supply convoy requesting close escort across sector.",
                    "Friendly transport rolling out — keep raiders off their hull."
                ]),

            [CueKeys.EnemyBunker] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Forward Renegade command bunker constructed nearby — neutralize or capture its antenna.",
                    "Hostile fortified outpost detected on ridge — expect scout patrols."
                ]),

            [CueKeys.EvacuationStarted] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Red Alert! Emergency evacuation sequence initiated — clear the meltdown core and proceed to extraction!",
                    "Reactor meltdown klaxon active! Evacuate the blast zone and reach extraction immediately!"
                ]),

            [CueKeys.EvacuationCountdown120] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Reactor instability escalating! Two minutes to core meltdown — clear the blast zone!",
                    "Warning. Two minutes remaining before catastrophic reactor breach!"
                ]),

            [CueKeys.EvacuationCountdown60] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Warning! Sixty seconds to reactor meltdown! Reach the extraction safe zone immediately!",
                    "One minute to core detonation! Clear the meltdown perimeter now!"
                ]),

            [CueKeys.EvacuationCountdown30] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Critical alert! Thirty seconds to meltdown detonation! Move, move!",
                    "Thirty seconds to core breach! Containment failing rapidly!"
                ]),

            [CueKeys.EvacuationCountdown10] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Final warning! Ten seconds to meltdown detonation! Brace for impact!",
                    "Core containment lost — ten seconds to catastrophic detonation!"
                ]),

            [CueKeys.EvacuationSucceeded] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Extraction complete! You are clear of the blast radius — eyes on the meltdown core!",
                    "Safe zone reached — extraction cache deployed. Stand clear for distant core detonation!"
                ]),

            [CueKeys.EvacuationFailed] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Warning — meltdown containment lost! Detonation on base grid!",
                    "Critical failure! Reactor core breach — brace for shockwave!",
                    "Evacuation window expired — catastrophic core detonation detected!"
                ]),

            [CueKeys.VipRescue] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: true,
                [
                    "Mayday beacon active! Downed SPERA pilot requesting immediate extraction!",
                    "Friendly shuttle down — hostile squads closing on crash site!"
                ]),

            [CueKeys.VipBoarded] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Downed pilot aboard and strapped in — punch it for extraction!",
                    "VIP secure in passenger seat — get us back to safe perimeter, Lead!",
                    "Survivor loaded up! Clear the hot zone and head for base!"
                ]),

            [CueKeys.VipRescued] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Downed pilot extracted safely! Rescue reward cache deployed on your position.",
                    "VIP recovery confirmed — SPERA Command sends their regards and supply drop!",
                    "Extraction successful! Survivor safe — Requisition points credited."
                ]),

            [CueKeys.NemesisArrived] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: false,
                [
                    "Priority bounty alert! Nemesis commander has entered the combat zone!",
                    "High-threat boss signature confirmed — Nemesis rival on grid!"
                ]),

            [CueKeys.NemesisRetreating] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Enemy commander popping smoke to retreat — don't let them escape!",
                    "Nemesis disengaging under cover — pursue or secure the area!"
                ]),

            [CueKeys.NemesisDefeated] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Nemesis eliminated! Legendary bounty war-chest unlocked.",
                    "High-value target confirmed down — Requisition points awarded."
                ]),

            [CueKeys.ReconScoutSpotted] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: true,
                [
                    "Enemy recon scout spotted near base perimeter — take them out before they signal!",
                    "Forward spotter detected! Eliminate the scout to cancel the incoming siege!"
                ]),

            [CueKeys.ReconScoutEliminated] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Recon scout neutralized! Incoming siege wave disrupted.",
                    "Spotter down — intel coordinates recovered."
                ]),

            [CueKeys.GridCaptured] = new(
                TacticalVoicePersona.AthenaShipAi,
                TacticalCuePriority.Operations,
                UseRadioSquelch: false,
                [
                    "Command antenna override complete. Grid ownership transferred to you.",
                    "Hostile outpost secured — structure is now under your command."
                ]),

            [CueKeys.RequisitionOrbitalSmoke] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Overwatch copy — deploying orbital smoke screen on your coordinates.",
                    "Smoke canisters away! Concealment cloud blanketing your perimeter.",
                    "Tactical smoke screen inbound — break line of sight!"
                ]),

            [CueKeys.RequisitionSupplyDrop] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Allied supply pod inbound on your beacon — stand clear of drop zone.",
                    "Overwatch to Ground Lead — emergency resupply crate touching down nearby.",
                    "Logistics drop confirmed! Fresh ammo and medical supplies on deck."
                ]),

            [CueKeys.RequisitionWingman] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "SPERA reinforcement unit deploying to your position — cover their insertion.",
                    "Allied combat specialist inbound to reinforce your squad!",
                    "Copy, Lead — dispatching SPERA Wingman backup to your sector."
                ]),

            [CueKeys.JetpackHostileInbound] = new(
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: true,
                [
                    "Eyes up! Jetpack-equipped hostiles closing from above — watch the skyline!",
                    "Airborne contact! Enemy jetpack troopers boosting over your perimeter!",
                    "Watch the roofs and ridge lines — hostile jump-pack units inbound!"
                ]),

            [CueKeys.BackpackMalfunction] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.SquadChatter,
                UseRadioSquelch: true,
                [
                    "Direct hit on their thruster pack! Hostile jetpack is going haywire!",
                    "Pack ruptured — hostile thruster array is cooking off!",
                    "Got their backpack! Watch out for the jetpack detonation!"
                ]),

            // === F-01 War Demo & Talkative SWAT Buddy Comms ===
            [CueKeys.WingmanWarDemoReady] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: true,
                [
                    "Valkyrie-1 here! Rifle, ammo, and medkits in your pack — arm up!",
                    "On your six! Rifle and medkits stocked — equip your weapon!",
                    "Valkyrie-1 ready! Grab your rifle from inventory — fifteen seconds!"
                ]),

            [CueKeys.WingmanSniperCallout] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: true,
                [
                    "Sniper on the ridgeline — watch your cover! Riflemen closing in!",
                    "Heads up, sniper on the ridgeline and a pincer squad pushing close!",
                    "Incoming threat: close pincer squad with three Ghost Snipers on the ridgeline!"
                ]),

            [CueKeys.WingmanParatrooperCallout] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: true,
                [
                    "Heads up, incoming paratroopers — look up at a hundred meters!",
                    "Incoming paratroopers! Ten gliding down slow overhead!",
                    "Eyes to the sky — incoming paratroopers descending from a hundred meters!"
                ]),

            [CueKeys.WingmanStormCallout] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Weather alert — storm front and fog rolling in for this wave!",
                    "Storm and heavy fog moving in — watch for muzzle flashes!",
                    "Low visibility ahead — storm front hitting our sector!"
                ]),

            [CueKeys.WingmanSupplyCallout] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: true,
                [
                    "Incoming threat: supply drop landing with enemy raiders contesting!",
                    "Supply beacon ahead — hostile grenade squad racing for the crate!",
                    "Next wave: contested supply air-drop and flanking raiders!"
                ]),

            [CueKeys.WingmanBossCallout] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: true,
                [
                    "Final threat incoming: heavy Boatman commander with jetpack guards!",
                    "Boss wave inbound — armored Boatman vanguard and escorts!",
                    "Priority threat ahead! Heavy Boatman commander entering the field!"
                ]),

            [CueKeys.WingmanGrenadeCallout] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.HighAlert,
                UseRadioSquelch: true,
                [
                    "Incoming threat: downward rocket strikes and armored Boatman jetpack squad!",
                    "Next wave: ground and jetpack Boatmen pushing in — stay mobile!",
                    "Brace up — armored Boatman assault and downward rocket bombardment inbound!"
                ]),

            [CueKeys.WingmanCooldownClear] = new(
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalCuePriority.Operations,
                UseRadioSquelch: true,
                [
                    "Wave clear! Thirty-second breather — reload and check medkits.",
                    "Area clear! Taking a thirty-second cooldown — ammo topped up.",
                    "Hostiles cleared! Thirty seconds until next threat — catch your breath."
                ]),

            // === Guided War Demo Male Wave Announcer Broadcasts ===
            [CueKeys.WarDemoAnnouncePrep] = new(
                TacticalVoicePersona.WarAnnouncerMale,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Attention! War Demo active. Fifteen seconds to equip your rifle and medkits. Wave one imminent!"
                ]),

            [CueKeys.WarDemoAnnounceWave1] = new(
                TacticalVoicePersona.WarAnnouncerMale,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Wave one! Pincer riflemen and three Ghost Snipers advancing!"
                ]),

            [CueKeys.WarDemoAnnounceWave2] = new(
                TacticalVoicePersona.WarAnnouncerMale,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Wave two! Ten paratroopers dropping overhead!"
                ]),

            [CueKeys.WarDemoAnnounceWave3] = new(
                TacticalVoicePersona.WarAnnouncerMale,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Wave three! Contested supply air-drop inbound — raiders closing fast!"
                ]),

            [CueKeys.WarDemoAnnounceWave4] = new(
                TacticalVoicePersona.WarAnnouncerMale,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Wave four! Heavy Boatmen and jetpack squad inbound!"
                ]),

            [CueKeys.WarDemoAnnounceWave5] = new(
                TacticalVoicePersona.WarAnnouncerMale,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Final wave! Heavy Boatman Commander and escort guards entering the battle!"
                ]),

            [CueKeys.WarDemoAnnounceCooldown] = new(
                TacticalVoicePersona.WarAnnouncerMale,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Wave clear! Thirty-second cooldown. Gather supplies and prepare for the next wave."
                ]),

            [CueKeys.WarDemoAnnounceComplete] = new(
                TacticalVoicePersona.WarAnnouncerMale,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "War Demo complete! Outstanding combat performance, pilot!"
                ]),

            [CueKeys.WarDemoAnnounceSurroundExplosions] = new(
                TacticalVoicePersona.WarAnnouncerMale,
                TacticalCuePriority.CriticalOrdnance,
                UseRadioSquelch: false,
                [
                    "Warning! Three-hundred-sixty-degree explosions activated! Watch your perimeter!",
                    "360-degree explosions activated! Heavy bombardment all around your position!"
                ])
        };

    public static int TotalUniqueLineCount => Pools.Values.Sum(static p => p.Lines.Length);

    public static IReadOnlyCollection<string> AllCueKeys => Pools.Keys.ToArray();

    public static ResolvedTacticalVocal Resolve(
        string cueKey,
        TacticalRadioVoiceStyle voiceStyle = TacticalRadioVoiceStyle.MixedFemaleForwardCrew,
        bool isPilotingGrid = false,
        TacticalVoicePersona? preferredPersona = null,
        string? explicitSpokenText = null,
        Random? rng = null)
    {
        var effectiveKey = string.IsNullOrWhiteSpace(cueKey) ? CueKeys.BogiesApproaching : cueKey.Trim();
        if (isPilotingGrid && string.Equals(effectiveKey, CueKeys.RocketsInbound, StringComparison.OrdinalIgnoreCase))
        {
            effectiveKey = CueKeys.ShipCombatEvasive;
        }

        if (Pools.TryGetValue(effectiveKey, out var pool))
        {
            var picker = rng ?? Random.Shared;
            var line = string.IsNullOrWhiteSpace(explicitSpokenText)
                ? pool.Lines[picker.Next(pool.Lines.Length)]
                : explicitSpokenText.Trim();
            var persona = ApplyVoiceStyle(preferredPersona ?? pool.DefaultPersona, voiceStyle);
            var isDirectVoice = persona is TacticalVoicePersona.AthenaShipAi or TacticalVoicePersona.WarAnnouncerMale;
            var squelch = !isDirectVoice && (pool.UseRadioSquelch || persona != pool.DefaultPersona);
            return new ResolvedTacticalVocal(effectiveKey, line, persona, pool.Priority, squelch);
        }

        var fallbackText = string.IsNullOrWhiteSpace(explicitSpokenText)
            ? effectiveKey.Replace('_', ' ')
            : explicitSpokenText.Trim();
        var fallbackPersona = ApplyVoiceStyle(preferredPersona ?? TacticalVoicePersona.AthenaShipAi, voiceStyle);
        var isDirectFallback = fallbackPersona is TacticalVoicePersona.AthenaShipAi or TacticalVoicePersona.WarAnnouncerMale;
        return new ResolvedTacticalVocal(
            effectiveKey,
            fallbackText,
            fallbackPersona,
            TacticalCuePriority.Operations,
            !isDirectFallback);
    }

    public static bool IsSwatBuddyCue(string cueKey) =>
        cueKey.StartsWith("Wingman", StringComparison.OrdinalIgnoreCase);

    public static bool IsWarDemoAnnouncerCue(string cueKey) =>
        !string.IsNullOrWhiteSpace(cueKey) &&
        cueKey.StartsWith("WarDemoAnnounce", StringComparison.OrdinalIgnoreCase);

    public static bool IsOrdnanceCue(string cueKey) =>
        string.Equals(cueKey, CueKeys.ArtilleryInbound, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(cueKey, CueKeys.RequisitionArtillerySplash, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(cueKey, CueKeys.RocketsInbound, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(cueKey, CueKeys.ShipCombatEvasive, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(cueKey, CueKeys.GrenadeInbound, StringComparison.OrdinalIgnoreCase);

    private static TacticalVoicePersona ApplyVoiceStyle(TacticalVoicePersona candidate, TacticalRadioVoiceStyle style)
    {
        if (candidate == TacticalVoicePersona.WarAnnouncerMale)
        {
            return TacticalVoicePersona.WarAnnouncerMale;
        }

        return style switch
        {
            TacticalRadioVoiceStyle.ShipAiAthenaOnly => TacticalVoicePersona.AthenaShipAi,
            TacticalRadioVoiceStyle.MilitaryCommandAndSwat => candidate == TacticalVoicePersona.AthenaShipAi
                ? TacticalVoicePersona.ArtemisOverwatch
                : candidate,
            _ => candidate
        };
    }
}
