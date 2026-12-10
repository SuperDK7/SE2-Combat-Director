using System.Text.Json;
using SE2CombatDirector.Contracts.Campaign;
using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.Contracts.Protocol;

/// <summary>
/// Response payload returned by <c>GET /health</c> on <c>CombatBridgeLoopbackServer</c>.
/// </summary>
public sealed record BridgeHealthResponse
{
    public string Status { get; init; } = string.Empty;

    public string? Plugin { get; init; }

    public string? Phase { get; init; }

    public string? Version { get; init; }

    public bool GameReady { get; init; }

    public int Port { get; init; }

    public string? AppDataPath { get; init; }

    public string? LogPath { get; init; }

    public BridgeCapabilitiesDto? Capabilities { get; init; }
}

/// <summary>
/// Optional runtime capability flags reported by <c>/health</c>.
/// </summary>
public sealed record BridgeCapabilitiesDto
{
    public bool ProfileSync { get; init; }

    public bool Telemetry { get; init; } = true;

    public bool Actions { get; init; } = true;

    public bool NativeKeenGrenadesDetected { get; init; }

    public bool NpcFragSubstituteSupported { get; init; } = BridgeProtocolConstants.IsNpcFragSubstituteSupported;
}

/// <summary>
/// Request payload sent to <c>POST /api/v1/profile</c>.
/// </summary>
public sealed record ApplyProfileRequest
{
    public CombatDirectorProfile Profile { get; init; } = new();

    public bool PersistToDisk { get; init; } = true;
}

/// <summary>
/// Response payload returned by <c>GET /api/v1/profile</c>.
/// </summary>
public sealed record BridgeProfileStateResponse
{
    public bool Ok { get; init; }

    public CombatDirectorProfile? Profile { get; init; }

    public int? ThreatScore { get; init; }

    public string? ThreatCodename { get; init; }

    public string? Error { get; init; }
}

/// <summary>
/// Response payload returned by <c>GET /api/v1/campaign</c> containing the live Nemesis roster and objective summary.
/// </summary>
public sealed record BridgeCampaignStateResponse
{
    public bool Ok { get; init; }

    public NemesisRosterDocument? Roster { get; init; }

    public IReadOnlyList<string> ActiveObjectives { get; init; } = [];

    public string? Error { get; init; }
}

/// <summary>
/// Standard response envelope returned by <c>POST /api/v1/profile</c> and <c>POST /api/v1/reset</c>.
/// </summary>
public sealed record BridgeOperationResponse
{
    public bool Ok { get; init; }

    public string? Message { get; init; }

    public string? Error { get; init; }

    public int RestoredFields { get; init; }

    public int DespawnedNpcs { get; init; }

    public int RemovedSmoke { get; init; }

    public int MutatedFieldsSnapshotted { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public IReadOnlyList<string> FailedRestores { get; init; } = [];
}

/// <summary>
/// Typed request wrapper for invoking bridge actions under <c>/api/v1/actions/{action}</c>.
/// </summary>
public sealed record BridgeActionRequest(string ActionName, JsonElement? Parameters = null);

/// <summary>
/// Typed payload for <see cref="BridgeProtocolConstants.Actions.ReloadSurvivingBoss"/> (<c>B-04</c>).
/// </summary>
public sealed record ReloadNemesisActionRequest(string? NemesisId = null);

/// <summary>
/// Typed payload for <see cref="BridgeProtocolConstants.Actions.CallRequisitionSupport"/> (<c>B-04</c>).
/// </summary>
public sealed record CallRequisitionActionRequest(string SupportKind);

/// <summary>
/// Typed payload for <see cref="BridgeProtocolConstants.Actions.IssueWingmanOrder"/> (<c>B-04</c>).
/// </summary>
public sealed record IssueWingmanOrderActionRequest(string Order);

/// <summary>
/// Typed payload for <see cref="BridgeProtocolConstants.Actions.StartWarDemo"/> (<c>F-01</c>).
/// </summary>
public sealed record StartWarDemoActionRequest(CombatDirectorProfile? Profile = null, int CountdownSeconds = 15);

/// <summary>
/// Response returned by <c>/api/v1/actions/*</c> or <c>/api/v1/spike/run</c>.
/// </summary>
public sealed record BridgeActionResponse
{
    public bool Ok { get; init; }

    public string? Action { get; init; }

    public string? Message { get; init; }

    public string? Error { get; init; }

    public JsonElement? RawPayload { get; init; }
}

/// <summary>
/// Live world and director telemetry snapshot returned by <c>GET /api/v1/telemetry</c>.
/// </summary>
public sealed record CombatTelemetrySnapshot
{
    public bool Ok { get; init; }

    public string? Error { get; init; }

    public bool InWorld { get; init; }

    public bool IsWorldLoading { get; init; }

    public string? WorldReadinessStatus { get; init; }

    /// <summary>
    /// Indicates whether the user has explicitly activated Combat Director for this SE2 session
    /// (<see langword="false"/> while in startup Vanilla Standby or after Reset).
    /// </summary>
    public bool? IsDirectorActive { get; init; }

    /// <summary>
    /// Indicates whether the currently loaded Space Engineers 2 world/player is in Creative Mode.
    /// </summary>
    public bool IsCreativeMode { get; init; }

    /// <summary>
    /// Indicates whether Combat Director is currently paused because the world is in Creative Mode
    /// and <c>Safety.AllowInCreativeWorlds</c> is disabled.
    /// </summary>
    public bool IsBlockedByCreativeMode { get; init; }

    public bool HasClientSession { get; init; }

    public bool HasServerSession { get; init; }

    public bool HasDefinitionManager { get; init; }

    public BridgeServicesStatusDto? Services { get; init; }

    public PlayerTelemetryDto? Player { get; init; }

    public int TrackedPluginNpcs { get; init; }

    public int? TrackedSpikeNpcs { get; init; }

    public int HostilesAlive { get; init; }

    public int BoatmenAlive { get; init; }

    public int JetpackHostilesAlive { get; init; }

    public bool IsNightVisionActive { get; init; }

    public int CurrentWaveNumber { get; init; }

    public double? NextWaveCountdownSeconds { get; init; }

    public string? ResolvedBaseName { get; init; }

    public int? NearestGridBlockCount { get; init; }

    public double NearestGridMultiplier { get; init; } = 1.0;

    public int ActiveSmokeEffects { get; init; }

    public int ActiveParatroopers { get; init; }

    public int ActiveSupplyDrops { get; init; }

    public int DetectedPlayerAntennas { get; init; }

    public bool IsNighttime { get; init; }

    public double SolarElevationDot { get; init; }

    public double BaseThreatTierMultiplier { get; init; } = 1.0;

    public int BasePowerBlocksCount { get; init; }

    public int BaseActiveTurretsCount { get; init; }

    public int ActiveObjectivesCount { get; init; }

    public string? ActiveObjectiveSummary { get; init; }

    public int ActiveWingmenCount { get; init; }

    public string? WingmanStatusText { get; init; }

    public string? ActiveNemesisName { get; init; }

    public int RequisitionPoints { get; init; }

    public double? EvacuationCountdownSeconds { get; init; }

    public bool IsWarDemoActive { get; init; }

    public int? WarDemoCountdownSeconds { get; init; }

    public int WarDemoStage { get; init; }

    public int WarDemoTotalStages { get; init; }

    public string? WarDemoStatusText { get; init; }

    public bool IsSurroundExplosionTestActive { get; init; }

    public int? SurroundExplosionTestRemainingSeconds { get; init; }

    public string InCombatMusicState { get; init; } = "Ambient";

    public string? LatestTacticalEventCue { get; init; }

    public IReadOnlyList<TacticalAudioCueDto> RecentTacticalCues { get; init; } = [];

    public int MutatedFieldsSnapshotted { get; init; }

    public string? ActivePresetId { get; init; }

    public string? ActiveProfileName { get; init; }

    public int? ThreatScore { get; init; }

    public string? ThreatCodename { get; init; }

    public CurrentDefinitionsTelemetryDto? CurrentDefs { get; init; }

    public IReadOnlyList<ActiveNpcTelemetryDto> ActiveNpcs { get; init; } = [];

    /// <summary>
    /// Resolves total tracked plugin NPCs across Phase 0 (<c>trackedSpikeNpcs</c>) and Phase 2+ (<c>trackedPluginNpcs</c>) telemetry payloads.
    /// </summary>
    public int EffectiveTrackedPluginNpcs => TrackedPluginNpcs > 0 ? TrackedPluginNpcs : (TrackedSpikeNpcs ?? 0);
}

public sealed record BridgeServicesStatusDto
{
    public bool NpcSpawner { get; init; }

    public bool Perception { get; init; }

    public bool Ownership { get; init; }

    public bool FloatingObjectSpawner { get; init; }

    public bool Explosions { get; init; }

    public bool ParticleEffects { get; init; }

    public int PlanetWeatherCount { get; init; }

    public bool NativeGrenadesDetected { get; init; }
}

public sealed record PlayerTelemetryDto
{
    public bool HasPosition { get; init; }

    public double? X { get; init; }

    public double? Y { get; init; }

    public double? Z { get; init; }

    public string? LocalOwnerId { get; init; }
}

public sealed record CurrentDefinitionsTelemetryDto
{
    public double? VisionMaxDistance { get; init; }

    public double? HearingMaxDistance { get; init; }

    public double? RifleProjectileRange { get; init; }

    public double? RifleMaxAdsDeviation { get; init; }

    public double? RifleMinDeviation { get; init; }

    public double? RenegadeMinOpenFireHitChance { get; init; }

    public double? RenegadePreferredHitChance { get; init; }

    public double? RenegadeShootingAccuracy { get; init; }
}

public sealed record ActiveNpcTelemetryDto
{
    public string? ControllerEntityId { get; init; }

    public string? BodyEntityId { get; init; }

    public string? OwnerId { get; init; }

    public bool? IsHostileNpc { get; init; }

    public bool? IsAlive { get; init; }

    public double? Health { get; init; }

    public double? MaxHealth { get; init; }

    public double? VirtualHealth { get; init; }

    public double? VirtualMaxHealth { get; init; }

    public double? DistanceMeters { get; init; }

    public string? Alertness { get; init; }

    public double? AlertnessLevel { get; init; }

    public bool? TakingFire { get; init; }

    public double? ProfileVisionMaxDistance { get; init; }
}

/// <summary>
/// Monotonically sequenced tactical audio cue emitted by the in-game bridge for lossless priority radio playback (Phase 8 D8-6).
/// </summary>
public sealed record TacticalAudioCueDto
{
    public long SequenceId { get; init; }

    public string CueKey { get; init; } = string.Empty;

    public TacticalCuePriority Priority { get; init; } = TacticalCuePriority.Operations;

    public TacticalVoicePersona Persona { get; init; } = TacticalVoicePersona.AthenaShipAi;

    public string? SpokenText { get; init; }

    public double StereoPan { get; init; }

    public bool IsPilotingGrid { get; init; }
}

/// <summary>
/// Ephemeral user-local launch session handoff written by the desktop launcher so
/// Steam's automatic <c>SteamAPI_RestartAppIfNecessary</c> relaunch preserves loopback Bearer authentication
/// even when custom environment variables are dropped across the Steam restart.
/// </summary>
public sealed record BridgeLaunchHandoff
{
    public int Port { get; init; } = BridgeProtocolConstants.DefaultPort;

    public string BearerToken { get; init; } = string.Empty;

    public DateTimeOffset IssuedUtc { get; init; }

    public static bool IsValidTokenFormat(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var trimmed = token.Trim();
        foreach (var ch in trimmed)
        {
            if (ch <= 0x20 || ch >= 0x7F)
            {
                return false;
            }
        }

        return trimmed.Length > 0;
    }

    public bool IsFreshAndValid(
        DateTimeOffset nowUtc,
        int maxAgeSeconds = BridgeProtocolConstants.LaunchHandoffMaxAgeSeconds)
    {
        if (Port is <= 0 or > 65535 || !IsValidTokenFormat(BearerToken))
        {
            return false;
        }

        if (IssuedUtc == default)
        {
            return false;
        }

        var age = nowUtc - IssuedUtc;
        return age >= TimeSpan.FromSeconds(-60) && age <= TimeSpan.FromSeconds(Math.Max(1, maxAgeSeconds));
    }
}
