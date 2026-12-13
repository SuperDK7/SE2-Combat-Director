namespace SE2CombatDirectorBridge.UI;

using System.Collections.Generic;
using System.Text.Json;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Live telemetry snapshot projected for the in-game Avalonia tactical menu (refreshed every 500 ms only while open).
/// </summary>
internal sealed record InGameMenuLiveStatus(
    bool InWorld,
    bool IsCreativeMode,
    bool IsBlockedByCreativeMode,
    string ActivePresetId,
    string ActiveProfileName,
    int ThreatScore,
    string ThreatCodename,
    int HostilesAlive,
    int TrackedPluginNpcs,
    int CurrentWaveNumber,
    double? NextWaveCountdownSeconds,
    bool IsWarDemoActive,
    int? WarDemoCountdownSeconds,
    int WarDemoStage,
    int WarDemoTotalStages,
    string? WarDemoStatusText,
    bool IsSurroundExplosionsActive,
    int? SurroundExplosionsRemainingSeconds,
    bool IsEvacuationActive,
    double? EvacuationCountdownSeconds,
    bool IsNightVisionActive,
    int ActiveWingmenCount,
    string? WingmanStatusText,
    int RequisitionPoints);

/// <summary>
/// Clean decoupling interface between the pure-Avalonia <see cref="InGameTacticalMenuView"/>
/// and the SE2 game-thread <see cref="CombatDirectorCoordinator"/>.
/// </summary>
internal interface IInGameMenuController
{
    string PluginVersion { get; }

    CombatDirectorProfile GetCurrentProfile();

    IReadOnlyList<CombatDirectorProfile> GetAvailablePresets();

    InGameMenuLiveStatus CaptureLiveStatus();

    (bool Ok, string Message) ApplyProfile(CombatDirectorProfile profile, bool persistToDisk = true);

    (bool Ok, string Message) ExecuteAction(string actionName, JsonElement? parameters = null);

    (bool Ok, string Message) ToggleWingman();

    (bool Ok, string Message) ClearAllPrevious();

    (bool Ok, string Message) ResetToVanilla();
}
