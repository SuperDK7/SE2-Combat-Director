namespace SE2CombatDirector.Contracts;

/// <summary>
/// Shared loopback bridge, protocol route, performance guardrail, and profile storage constants
/// used by both the desktop app and the in-game companion plugin.
/// </summary>
public static class BridgeProtocolConstants
{
    public const string LoopbackHost = "127.0.0.1";
    public const int DefaultPort = 58422;
    public const string DefaultBaseUrl = "http://127.0.0.1:58422";
    public const string PortEnvironmentVariable = "SE2_COMBAT_DIRECTOR_PORT";
    public const string TokenEnvironmentVariable = "SE2_COMBAT_DIRECTOR_TOKEN";

    public const string AppDataFolderName = "SE2 Combat Director";
    public const string ActiveProfileFileName = "active-profile.json";
    public const string NemesisRosterFileName = "nemesis-roster.json";
    public const string UiSettingsFileName = "ui-settings.json";
    public const string LaunchHandoffFileName = "bridge-session.json";
    public const string LaunchSessionFileName = "launch-session.json";
    public const string SessionTokenFileName = "bridge.token";
    public const int MaxSessionTokenFileBytes = 4096;
    public const int MaxProfileFileBytes = 1024 * 1024;
    public const int LaunchHandoffMaxAgeSeconds = 180;
    public const string PresetsFolderName = "presets";
    public const string LogsFolderName = "logs";
    public const string AudioFolderName = "audio";
    public const string DefaultBridgeLogFileName = "bridge.log";
    public const string DefaultAppLogFileName = "app.log";

    public const int MinActiveNpcCap = 8;
    public const int MaxActiveNpcCap = 60;
    public const int DefaultActiveNpcCap = 28;

    public const double MinAutoDespawnDistanceMeters = 250.0;
    public const double MaxAutoDespawnDistanceMeters = 450.0;
    public const double DefaultAutoDespawnDistanceMeters = 350.0;

    public const int MaxSpawnsPerFrame = 2;

    public const double DefaultBaseDetectionRadiusMeters = 300.0;
    public const int MinBaseFallbackBlockCount = 50;

    public const bool IsNpcFragSubstituteSupported = false;
    public const string NpcFragSubstituteDisabledReason =
        "Disabled (Phase 0 P0-15 NO-GO): CreateExplosionAsync with Warhead50 produced no visible or audible explosion in SE2 VS4.1.";

    /// <summary>
    /// HTTP route paths exposed by <c>CombatBridgeLoopbackServer</c>.
    /// </summary>
    public static class Routes
    {
        public const string Health = "/health";
        public const string Profile = "/api/v1/profile";
        public const string Telemetry = "/api/v1/telemetry";
        public const string Campaign = "/api/v1/campaign";
        public const string Reset = "/api/v1/reset";
        public const string ActionsPrefix = "/api/v1/actions/";
        public const string SpikeRun = "/api/v1/spike/run";
        public const string SpikeStatus = "/api/v1/spike/status";
    }

    /// <summary>
    /// Named bridge action identifiers dispatched under <see cref="Routes.ActionsPrefix"/>.
    /// </summary>
    public static class Actions
    {
        public const string SpawnWave = "spawn-wave";
        public const string SpawnParatroopers = "spawn-paratroopers";
        public const string UnleashRambo = "unleash-rambo";
        public const string ClearPluginNpcs = "clear-plugin-npcs";
        public const string ClearWeather = "clear-weather";
        public const string ChaosRoll = "chaos-roll";
        public const string SpawnSupplyDrop = "spawn-supply-drop";
        public const string TriggerGrenadeExplosion = "grenade-explosion";
        public const string SurroundExplosionTest = "surround-explosion-test";
        public const string Flashbang = "flashbang";
        public const string SpawnExpeditionDrop = "spawn-expedition-drop";
        public const string SpawnConvoy = "spawn-convoy";
        public const string SpawnEnemyBunker = "spawn-enemy-bunker";
        public const string StartEvacuation = "start-evacuation";
        public const string CancelEvacuation = "cancel-evacuation";
        public const string SpawnVipRescue = "spawn-vip-rescue";
        public const string SpawnLandingPod = "spawn-landing-pod";
        public const string SpawnWingman = "spawn-wingman";
        public const string DespawnWingman = "despawn-wingman";
        public const string IssueWingmanOrder = "issue-wingman-order";
        public const string SpawnNemesis = "spawn-nemesis";
        public const string ReloadSurvivingBoss = "reload-surviving-boss";
        public const string ResetNemesisRoster = "reset-nemesis-roster";
        public const string CallRequisitionSupport = "call-requisition-support";
        public const string ClearEncounters = "clear-encounters";
        public const string ToggleNightVision = "toggle-night-vision";
        public const string StartWarDemo = "start-war-demo";
        public const string StopWarDemo = "stop-war-demo";
        public const string GrantPlayerLoadout = "grant-player-loadout";
        public const string ClearAllPrevious = "clear-all-previous";
    }
}
