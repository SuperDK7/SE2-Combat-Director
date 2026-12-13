namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using Keen.Game2.Client.GameSystems.NightVision;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Sun;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Characters.Stats;
using Keen.VRage.AI.Perception;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.GameSystems.Sun;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2CombatDirector.Contracts.Calculations;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Implements Phase 7 Night-Ops stealth mechanics (Decision D7-11):
/// - Planetary darkness detection via <see cref="SunSessionComponent"/> / <see cref="ISun.GetSunNormal"/>
/// - Night-Stalker ambush mode: hostiles disable suit headlights (<c>HeadLights.def = 0</c>), crouch-walk
///   slowly (<c>SetCrouch / IsCrouching</c>), hold fire until 15 m, then snap headlights ON to ambush
/// - Flashlight-cone stealth outposts: guards sweep narrow 38 deg / 32 m flashlight cones while players
///   who turn OFF suit/vehicle lights can sneak around outside the beam
/// </summary>
internal sealed class NightStealthAndCoverController
{
    private const string NightStealthOverrideKey = "NightStealth";
    private const double NightEnterDotThreshold = -0.10;
    private const double NightExitDotThreshold = -0.02;
    private const int RequiredSolarDebounceTicks = 2;

    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly HashSet<Entity> _stalkingNpcs = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Entity> _ambushTriggeredNpcs = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Entity, float> _originalWalkSpeeds = new(ReferenceEqualityComparer.Instance);

    private NightStealthSettings _settings = new();
    private bool _autoEnabledNightVision;
    private bool? _manualNightVisionOverride;
    private bool _wasNighttimeForNightVision;
    private bool _hasSolarBaseline;
    private int _consecutiveOppositeSolarTicks;

    public NightStealthAndCoverController(NpcDefinitionPatcher npcPatcher)
    {
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
    }

    public bool IsNighttime { get; private set; }

    public bool HasSolarBaseline => _hasSolarBaseline;

    public double SolarElevationDot { get; private set; } = 0.5;

    public bool PlayerLightsActive { get; private set; }

    public bool IsNightVisionActive { get; private set; }

    public event Action<string>? AmbushCueRaised;

    public void Apply(NightStealthSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var newlyEnabled = !_settings.EnableTacticalSuitNightVision && settings.EnableTacticalSuitNightVision;
        _settings = settings;
        if (newlyEnabled)
        {
            // Force immediate darkness evaluation on the next tick even if the world was already nighttime before enabling.
            _wasNighttimeForNightVision = false;
        }
    }

    public (bool Ok, string Message, bool Active) ToggleNightVision(Session? clientSession)
    {
        var nv = TryResolveNightVisionComponent(clientSession);
        if (nv is null)
        {
            IsNightVisionActive = false;
            return (false, "NightVisionSessionComponent unavailable — load into a world first.", false);
        }

        var nextState = !nv.Enabled;
        if (nextState)
        {
            nv.Enable();
        }
        else
        {
            nv.Disable();
        }

        _autoEnabledNightVision = false;
        _manualNightVisionOverride = nextState;
        IsNightVisionActive = nv.Enabled;
        return (true, $"Tactical Suit Night Vision {(nv.Enabled ? "enabled" : "disabled")}.", nv.Enabled);
    }

    public void ProcessRuntimeTick(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            IsNighttime = false;
            SolarElevationDot = 0.5;
            _hasSolarBaseline = false;
            _consecutiveOppositeSolarTicks = 0;
            SyncTacticalNightVision(clientSession);
            return;
        }

        EvaluateSolarState(serverSession, player);
        PlayerLightsActive = EvaluatePlayerLightsOn(serverSession, player);
        SyncTacticalNightVision(clientSession);

        if (!_settings.EnableNightDarknessAmbush && !_settings.EnableFlashlightConeOutposts)
        {
            ClearActiveStealthStates(serverSession);
            return;
        }

        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
        var dm = Singleton<DefinitionManager>.Instance;
        if (identities is null || dm is null) return;

        var headLightsDef = Se2DefinitionHelper.TryGetDef<StatDefinition>(dm, Se2DefinitionHelper.VanillaGuids.HeadLightsStat);
        var autoLightsDef = Se2DefinitionHelper.TryGetDef<StatDefinition>(dm, Se2DefinitionHelper.VanillaGuids.HeadLightsAutoEnableStat);
        var hostiles = Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities);
        var playerPos = player.PlayerPosition.Value;

        if (_settings.EnableNightDarknessAmbush && IsNighttime)
        {
            TickNightStalkers(serverSession, hostiles, perception, headLightsDef, autoLightsDef, playerPos);
        }
        else if (_settings.EnableFlashlightConeOutposts)
        {
            TickFlashlightOutpostGuards(serverSession, hostiles, perception, headLightsDef, playerPos);
        }
        else
        {
            ClearActiveStealthStates(serverSession);
        }
    }

    public void Reset(Session? serverSession, Session? clientSession = null)
    {
        ClearActiveStealthStates(serverSession);
        var nv = TryResolveNightVisionComponent(clientSession);
        if (nv is not null && (_autoEnabledNightVision || _manualNightVisionOverride == true) && nv.Enabled)
        {
            try { nv.Disable(); } catch { }
        }

        _autoEnabledNightVision = false;
        _manualNightVisionOverride = null;
        _wasNighttimeForNightVision = false;
        _hasSolarBaseline = false;
        _consecutiveOppositeSolarTicks = 0;
        IsNightVisionActive = false;
        IsNighttime = false;
        SolarElevationDot = 0.5;
        PlayerLightsActive = false;
    }

    private void SyncTacticalNightVision(Session? clientSession)
    {
        var nv = TryResolveNightVisionComponent(clientSession);
        if (nv is null)
        {
            IsNightVisionActive = false;
            return;
        }

        try
        {
            if (!_settings.EnableTacticalSuitNightVision)
            {
                if (_autoEnabledNightVision && _manualNightVisionOverride != true && nv.Enabled)
                {
                    nv.Disable();
                }

                _autoEnabledNightVision = false;
                _wasNighttimeForNightVision = IsNighttime;
                IsNightVisionActive = nv.Enabled;
                return;
            }

            if (!_wasNighttimeForNightVision && IsNighttime && _manualNightVisionOverride != false && !nv.Enabled)
            {
                nv.Enable();
                _autoEnabledNightVision = true;
            }
            else if (_wasNighttimeForNightVision && !IsNighttime && _autoEnabledNightVision && nv.Enabled && _manualNightVisionOverride != true)
            {
                nv.Disable();
                _autoEnabledNightVision = false;
            }

            _wasNighttimeForNightVision = IsNighttime;
            IsNightVisionActive = nv.Enabled;
        }
        catch
        {
            IsNightVisionActive = false;
        }
    }

    private static NightVisionSessionComponent? TryResolveNightVisionComponent(Session? clientSession)
    {
        var activeClient = clientSession is { IsUnloading: false }
            ? clientSession
            : Se2WorldContextScanner.TryGetActiveClientSession(Se2WorldContextScanner.TryResolveGameCoreScene());
        return activeClient is { IsUnloading: false }
            ? Se2WorldContextScanner.TryFindComponent<NightVisionSessionComponent>(activeClient)
            : null;
    }

    private void EvaluateSolarState(Session serverSession, Se2WorldContextScanner.PlayerContextInfo player)
    {
        try
        {
            if (!Se2DefinitionHelper.TryResolvePlanetaryRadialUp(serverSession, player.PlayerPosition!.Value, out var planetaryUp))
            {
                var wasNight = IsNighttime;
                SolarElevationDot = 0.5;
                (IsNighttime, _consecutiveOppositeSolarTicks) = CombatDirectorMath.EvaluatePlanetaryNightState(
                    hasPlanet: false,
                    SolarElevationDot,
                    IsNighttime,
                    _consecutiveOppositeSolarTicks,
                    NightEnterDotThreshold,
                    NightExitDotThreshold,
                    RequiredSolarDebounceTicks);
                if (!_hasSolarBaseline || wasNight)
                {
                    _hasSolarBaseline = true;
                    BridgeDiagnosticsLogger.Info("NightStealth", "Solar state set to Daylight (open space / outside planetary influence).");
                }

                return;
            }

            var sunComp = Se2WorldContextScanner.TryFindComponent<SunSessionComponent>(serverSession);
            if (sunComp is ISun sun)
            {
                // ISun.GetSunNormal() returns the directional light ray vector (from sun toward planet).
                // Keen's SolarGeneratorComponent.DirectionToSun and MeteorShowerSpawnerComponent negate it.
                var rawSunNormal = sun.GetSunNormal();
                var dirToSun = new Vector3D(-rawSunNormal.X, -rawSunNormal.Y, -rawSunNormal.Z);
                if (!double.IsFinite(dirToSun.X) || !double.IsFinite(dirToSun.Y) || !double.IsFinite(dirToSun.Z) ||
                    dirToSun.Normalize() <= 1e-4)
                {
                    return;
                }

                SolarElevationDot = Math.Round(Vector3D.Dot(dirToSun, planetaryUp), 3);
                var prevNight = IsNighttime;
                if (!_hasSolarBaseline)
                {
                    IsNighttime = SolarElevationDot < NightEnterDotThreshold;
                    _consecutiveOppositeSolarTicks = 0;
                    _hasSolarBaseline = true;
                    BridgeDiagnosticsLogger.Info(
                        "NightStealth",
                        $"Solar baseline initialized on planet: dot={SolarElevationDot:0.000}, isNight={IsNighttime}, dirToSun=({dirToSun.X:0.00},{dirToSun.Y:0.00},{dirToSun.Z:0.00}), radialUp=({planetaryUp.X:0.00},{planetaryUp.Y:0.00},{planetaryUp.Z:0.00}).");
                    return;
                }

                (IsNighttime, _consecutiveOppositeSolarTicks) = CombatDirectorMath.EvaluatePlanetaryNightState(
                    hasPlanet: true,
                    SolarElevationDot,
                    IsNighttime,
                    _consecutiveOppositeSolarTicks,
                    NightEnterDotThreshold,
                    NightExitDotThreshold,
                    RequiredSolarDebounceTicks);

                if (IsNighttime != prevNight)
                {
                    BridgeDiagnosticsLogger.Info(
                        "NightStealth",
                        $"Planetary day/night transition: {(IsNighttime ? "Daylight -> Night" : "Night -> Daylight")} (dot={SolarElevationDot:0.000}, dirToSun=({dirToSun.X:0.00},{dirToSun.Y:0.00},{dirToSun.Z:0.00}), radialUp=({planetaryUp.X:0.00},{planetaryUp.Y:0.00},{planetaryUp.Z:0.00})).");
                }

                return;
            }
        }
        catch
        {
        }

        SolarElevationDot = 0.5;
        IsNighttime = false;
        _consecutiveOppositeSolarTicks = 0;
    }

    private static bool EvaluatePlayerLightsOn(Session serverSession, Se2WorldContextScanner.PlayerContextInfo player)
    {
        try
        {
            var dm = Singleton<DefinitionManager>.Instance;
            var headLightsDef = Se2DefinitionHelper.TryGetDef<StatDefinition>(dm, Se2DefinitionHelper.VanillaGuids.HeadLightsStat);
            var playerChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition);
            if (playerChar is not null && headLightsDef is not null)
            {
                var stats = Se2DefinitionHelper.FindComponentOnEntity<StatCollectionComponent>(playerChar);
                if (stats is not null && stats.TryGetStat(headLightsDef) is { } stat && stat.Value > 0.5f)
                {
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    private void TickNightStalkers(
        Session serverSession,
        IReadOnlyList<CharacterLifeComponent> hostiles,
        PerceptionSessionComponent? perception,
        StatDefinition? headLightsDef,
        StatDefinition? autoLightsDef,
        Vector3D playerPos)
    {
        var holdFireDist = Math.Clamp(_settings.NightAmbushHoldFireMeters.Value, 3.0, 100.0);
        var stalkSpeed = Math.Clamp((float)_settings.NightStalkSpeedMultiplier.Value, 0.15f, 1.5f);

        foreach (var life in hostiles)
        {
            var entity = life.Entity;
            if (entity is null || !Se2DefinitionHelper.IsEntityActive(entity)) continue;
            if (_ambushTriggeredNpcs.Contains(entity)) continue;
            if (!Se2WorldContextScanner.TryReadWorldTransform(entity, out var wt)) continue;

            var dist = Se2DefinitionHelper.DistanceBetween(wt.Position, playerPos);
            var percState = perception?.GetPerceptionState(entity);
            var takingFire = percState?.TakingFire ?? false;

            if (dist <= holdFireDist || takingFire)
            {
                // Spring the night ambush!
                TriggerAmbushReveal(entity, serverSession, headLightsDef, autoLightsDef);
                continue;
            }

            // Creep silently in the dark toward the player
            _stalkingNpcs.Add(entity);
            SetNpcHeadlights(entity, headLightsDef, autoLightsDef, enabled: false);

            if (_settings.NightCrouchStalking)
            {
                SetNpcCrouch(entity, crouch: true);
            }

            var aiMove = Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(entity);
            if (aiMove is not null)
            {
                if (!_originalWalkSpeeds.ContainsKey(entity))
                {
                    _originalWalkSpeeds[entity] = aiMove.WalkSpeedMultiplier;
                }

                aiMove.WalkSpeedMultiplier = Math.Max(0.15f, _originalWalkSpeeds[entity] * stalkSpeed);
                Se2DefinitionHelper.TryMoveNpcTo(aiMove, playerPos, true, true, MoveSpeed.Walk, 0f, (float)holdFireDist * 0.8f);
            }
        }
    }

    private void TickFlashlightOutpostGuards(
        Session serverSession,
        IReadOnlyList<CharacterLifeComponent> hostiles,
        PerceptionSessionComponent? perception,
        StatDefinition? headLightsDef,
        Vector3D playerPos)
    {
        var coneDeg = Math.Clamp(_settings.GuardFlashlightConeDegrees.Value, 10.0, 150.0);
        var coneRange = Math.Clamp(_settings.GuardFlashlightRangeMeters.Value, 5.0, 150.0);
        var lightsOnRange = Math.Clamp(_settings.PlayerLightsOnDetectionMeters.Value, 10.0, 300.0);

        foreach (var life in hostiles)
        {
            var entity = life.Entity;
            if (entity is null || !Se2DefinitionHelper.IsEntityActive(entity)) continue;
            if (!Se2WorldContextScanner.TryReadWorldTransform(entity, out var wt)) continue;

            // Guards sweep headlights ON in the dark
            SetNpcHeadlights(entity, headLightsDef, autoLightsDef: null, enabled: true);

            var percState = perception?.GetPerceptionState(entity);
            if (percState?.TakingFire == true)
            {
                _npcPatcher.ClearTemporaryPerceptionOverride(entity, NightStealthOverrideKey, serverSession);
                continue;
            }

            var fwd3 = Vector3.Transform(Vector3.Forward, wt.Orientation);
            var detected = CombatDirectorMath.IsPointInsideFlashlightCone(
                wt.Position.X, wt.Position.Y, wt.Position.Z,
                fwd3.X, fwd3.Y, fwd3.Z,
                playerPos.X, playerPos.Y, playerPos.Z,
                coneRange,
                coneDeg,
                PlayerLightsActive,
                lightsOnRange);

            if (detected)
            {
                _npcPatcher.ClearTemporaryPerceptionOverride(entity, NightStealthOverrideKey, serverSession);
            }
            else
            {
                _npcPatcher.SetTemporaryPerceptionOverride(
                    entity,
                    NightStealthOverrideKey,
                    maxVisionMeters: 4.0f,
                    maxHearingMeters: 14.0f,
                    serverSession);
            }
        }
    }

    private void TriggerAmbushReveal(
        Entity entity,
        Session serverSession,
        StatDefinition? headLightsDef,
        StatDefinition? autoLightsDef)
    {
        _stalkingNpcs.Remove(entity);
        _ambushTriggeredNpcs.Add(entity);

        SetNpcHeadlights(entity, headLightsDef, autoLightsDef, enabled: true);
        SetNpcCrouch(entity, crouch: false);
        RestoreNpcWalkSpeed(entity);
        _npcPatcher.ClearTemporaryPerceptionOverride(entity, NightStealthOverrideKey, serverSession);
        AmbushCueRaised?.Invoke("NightAmbush");
    }

    private void ClearActiveStealthStates(Session? serverSession)
    {
        foreach (var entity in _stalkingNpcs)
        {
            if (Se2DefinitionHelper.IsEntityActive(entity))
            {
                SetNpcCrouch(entity, crouch: false);
                RestoreNpcWalkSpeed(entity);
            }
        }

        _stalkingNpcs.Clear();
        _ambushTriggeredNpcs.Clear();
        _originalWalkSpeeds.Clear();
        _npcPatcher.ClearAllTemporaryPerceptionOverrides(NightStealthOverrideKey, serverSession);
    }

    private void RestoreNpcWalkSpeed(Entity entity)
    {
        if (_originalWalkSpeeds.TryGetValue(entity, out var origWalk))
        {
            var aiMove = Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(entity);
            if (aiMove is not null)
            {
                aiMove.WalkSpeedMultiplier = origWalk;
            }

            _originalWalkSpeeds.Remove(entity);
        }
    }

    private static void SetNpcHeadlights(Entity entity, StatDefinition? headLightsDef, StatDefinition? autoLightsDef, bool enabled)
    {
        if (headLightsDef is null) return;
        try
        {
            var stats = Se2DefinitionHelper.FindComponentOnEntity<StatCollectionComponent>(entity);
            if (stats is null) return;

            var targetVal = enabled ? 1f : 0f;
            if (autoLightsDef is not null)
            {
                stats.TrySetValue(autoLightsDef, targetVal, ignoreCreative: true);
            }

            stats.TrySetValue(headLightsDef, targetVal, ignoreCreative: true);
        }
        catch
        {
        }
    }

    private static void SetNpcCrouch(Entity entity, bool crouch)
    {
        try
        {
            var move = Se2DefinitionHelper.FindComponentOnEntity<CharacterMovementComponent>(entity);
            if (move is not null)
            {
                BridgeReflectionHelpers.SetMemberValue(move, "IsCrouching", crouch);
            }
        }
        catch
        {
        }
    }
}
