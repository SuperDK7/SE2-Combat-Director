namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Text.Json;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Calculations;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Implements Phase 3 periodic siege wave scheduling, D9 target resolution
/// (<c>Base</c> / <c>Player</c> / <c>Nearest</c>), escalating squad sizing via
/// <see cref="CombatDirectorMath.ComputeWaveSquadCount"/>, formations via
/// <see cref="CombatDirectorMath.ComputeWaveSpawnOffsets"/>, wave arrival smoke/storm hooks,
/// and manual <c>spawn-wave</c> triggering.
/// </summary>
internal sealed class WaveDirector
{
    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly SmokeAndWeatherDirector _smokeAndWeather;

    private WaveDirectorSettings _settings = new();
    private DateTime? _nextWaveAtUtc;

    public WaveDirector(
        NpcDefinitionPatcher npcPatcher,
        SmokeAndWeatherDirector smokeAndWeather)
    {
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
        _smokeAndWeather = smokeAndWeather ?? throw new ArgumentNullException(nameof(smokeAndWeather));
    }

    public int CurrentWaveNumber { get; private set; }

    public double? NextWaveCountdownSeconds { get; private set; }

    public double ExternalBaseEscalationMultiplier { get; set; } = 1.0;

    public void DelayNextWaveBySeconds(double delaySeconds)
    {
        if (!_settings.Enabled || !_nextWaveAtUtc.HasValue) return;
        _nextWaveAtUtc = DateTime.UtcNow.AddSeconds(Math.Clamp(delaySeconds, 10.0, 3600.0));
        NextWaveCountdownSeconds = Math.Max(0.0, (_nextWaveAtUtc.Value - DateTime.UtcNow).TotalSeconds);
    }

    public event Action<string>? WaveCueRaised;

    public void Apply(WaveDirectorSettings settings, Random rng)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;

        if (!settings.Enabled)
        {
            _nextWaveAtUtc = null;
            NextWaveCountdownSeconds = null;
            return;
        }

        var intervalSec = Math.Clamp(settings.IntervalMinutes.Resolve(rng) * 60.0, 10.0, 3600.0);
        var kickoffSec = CurrentWaveNumber == 0 ? Math.Min(intervalSec, 30.0) : intervalSec;
        var now = DateTime.UtcNow;

        if (!_nextWaveAtUtc.HasValue)
        {
            _nextWaveAtUtc = now.AddSeconds(kickoffSec);
        }
        else if ((_nextWaveAtUtc.Value - now).TotalSeconds > intervalSec)
        {
            _nextWaveAtUtc = now.AddSeconds(kickoffSec);
        }

        NextWaveCountdownSeconds = Math.Max(0.0, (_nextWaveAtUtc.Value - now).TotalSeconds);
    }

    public void ProcessRuntimeTick(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        Random rng)
    {
        if (!_settings.Enabled)
        {
            _nextWaveAtUtc = null;
            NextWaveCountdownSeconds = null;
            return;
        }

        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            NextWaveCountdownSeconds = null;
            return;
        }

        var now = DateTime.UtcNow;
        if (!_nextWaveAtUtc.HasValue)
        {
            var intervalSec = Math.Clamp(_settings.IntervalMinutes.Resolve(rng) * 60.0, 10.0, 3600.0);
            _nextWaveAtUtc = now.AddSeconds(CurrentWaveNumber == 0 ? Math.Min(intervalSec, 30.0) : intervalSec);
        }

        var remaining = (_nextWaveAtUtc.Value - now).TotalSeconds;
        if (remaining > 0.0)
        {
            NextWaveCountdownSeconds = remaining;
            return;
        }

        TriggerWaveInternal(
            serverSession,
            clientSession,
            player,
            profile,
            overrideCount: null,
            overrideFormation: null,
            overrideTarget: null,
            overrideMinRadius: null,
            overrideMaxRadius: null,
            overrideAllowGhostSnipers: null,
            rng);

        var nextInterval = Math.Clamp(_settings.IntervalMinutes.Resolve(rng) * 60.0, 10.0, 3600.0);
        _nextWaveAtUtc = DateTime.UtcNow.AddSeconds(nextInterval);
        NextWaveCountdownSeconds = nextInterval;
    }

    public (bool Ok, string Message, int EnqueuedCount) TriggerWaveNow(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        JsonElement? parameters,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Cannot spawn wave: no active server session or player position.", 0);
        }

        var count = Se2DefinitionHelper.TryReadInt(parameters, "count");
        var formation = Se2DefinitionHelper.TryReadEnum<WaveFormationMode>(parameters, "formation");
        var target = Se2DefinitionHelper.TryReadEnum<WaveTargetMode>(parameters, "target");
        var minR = Se2DefinitionHelper.TryReadDouble(parameters, "minRadiusMeters");
        var maxR = Se2DefinitionHelper.TryReadDouble(parameters, "maxRadiusMeters");
        var allowSnipers = Se2DefinitionHelper.TryReadBool(parameters, "allowGhostSnipers");

        var (enqueued, anchorLabel, plannedCount) = TriggerWaveInternal(
            serverSession,
            clientSession,
            player,
            profile,
            count,
            formation,
            target,
            minR,
            maxR,
            allowSnipers,
            rng);

        if (_settings.Enabled)
        {
            var nextInterval = Math.Clamp(_settings.IntervalMinutes.Resolve(rng) * 60.0, 10.0, 3600.0);
            _nextWaveAtUtc = DateTime.UtcNow.AddSeconds(nextInterval);
            NextWaveCountdownSeconds = nextInterval;
        }

        return (
            enqueued > 0,
            enqueued > 0
                ? $"Wave {CurrentWaveNumber} queued {enqueued}/{plannedCount} NPC(s) targeting {anchorLabel}."
                : $"Wave {CurrentWaveNumber} could not enqueue any NPCs (active cap reached).",
            enqueued);
    }

    public void Reset()
    {
        _settings = new WaveDirectorSettings();
        _nextWaveAtUtc = null;
        CurrentWaveNumber = 0;
        NextWaveCountdownSeconds = null;
    }

    private (int Enqueued, string AnchorLabel, int PlannedCount) TriggerWaveInternal(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        int? overrideCount,
        WaveFormationMode? overrideFormation,
        WaveTargetMode? overrideTarget,
        double? overrideMinRadius,
        double? overrideMaxRadius,
        bool? overrideAllowGhostSnipers,
        Random rng)
    {
        CurrentWaveNumber++;

        var targetMode = overrideTarget ?? _settings.Target;
        var (anchorPos, anchorLabel) = ResolveWaveAnchor(serverSession, player, profile, targetMode);

        var cap = Math.Clamp(profile.Safety.MaxActivePluginNpcs, BridgeProtocolConstants.MinActiveNpcCap, BridgeProtocolConstants.MaxActiveNpcCap);
        var baseWaveCount = CombatDirectorMath.ComputeWaveSquadCount(
                baseSquadSize: profile.Npc.SquadSize.Resolve(rng),
                waveNumber: CurrentWaveNumber,
                escalateOverTime: _settings.EscalateOverTime,
                escalationPercentPerWave: _settings.EscalationPercentPerWave,
                nearestGridBlockCount: _npcPatcher.NearestGridBlockCount ?? 0,
                useGridSizeScaling: profile.Npc.UseGridSizeScaling,
                maxActivePluginNpcs: cap);
        var scaledWaveCount = Math.Clamp(
            (int)Math.Round(baseWaveCount * Math.Clamp(ExternalBaseEscalationMultiplier, 1.0, 3.0), MidpointRounding.AwayFromZero),
            1,
            cap);
        var plannedCount = overrideCount.HasValue
            ? Math.Clamp(overrideCount.Value, 1, cap)
            : scaledWaveCount;

        var formation = overrideFormation ?? _settings.Formation;
        var minR = Math.Clamp(overrideMinRadius ?? _settings.SpawnMinRadiusMeters, 15.0, 250.0);
        var maxR = Math.Clamp(overrideMaxRadius ?? _settings.SpawnMaxRadiusMeters, minR + 5.0, 350.0);

        // If the anchor is inside a cave or under a mountainside overhang, pull wide outdoor wave radii
        // in close so squads breach inside visible range instead of spawning over the ridge.
        var anchorUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, anchorPos, player);
        if (Se2DefinitionHelper.HasOverheadCover(serverSession, anchorPos, anchorUp))
        {
            minR = Math.Min(minR, 16.0);
            maxR = Math.Clamp(maxR, minR + 4.0, 30.0);
        }

        var approachBearing = rng.NextDouble() * (2.0 * Math.PI);

        var offsets = CombatDirectorMath.ComputeWaveSpawnOffsets(
            formation,
            plannedCount,
            minR,
            maxR,
            approachBearing,
            rng);

        var requests = new List<DirectedSpawnRequest>(offsets.Count);
        for (var i = 0; i < offsets.Count; i++)
        {
            var off = offsets[i];
            var transform = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
                serverSession,
                player,
                anchorPos,
                anchorPos,
                off.X,
                off.Z,
                heightAboveSurface: 0.4);

            requests.Add(new DirectedSpawnRequest(
                Transform: transform,
                Category: PluginSpawnCategory.Wave,
                DebugName: $"CD_Wave{CurrentWaveNumber}_{i + 1}",
                InitialThreatPosition: anchorPos,
                OverrideGhostSniperRole: overrideAllowGhostSnipers == false ? false : null));
        }

        var enqueued = _npcPatcher.EnqueueDirectedSpawns(requests, serverSession, evictAmbientIfFull: true);
        _npcPatcher.TriggerImmediateDrain(serverSession, player, rng);
        if (enqueued > 0)
        {
            WaveCueRaised?.Invoke(CurrentWaveNumber <= 1 ? "RedAlertBattleStations" : "BogiesApproaching");
        }

        if (enqueued > 0 && requests.Count > 0)
        {
            _smokeAndWeather.SpawnSmokeForWaveArrival(
                serverSession,
                clientSession,
                player,
                anchorPos,
                requests[0].Transform.Position,
                rng);
            _smokeAndWeather.TriggerStormForWave(serverSession, player, rng);
        }

        return (enqueued, anchorLabel, plannedCount);
    }

    private (Vector3D AnchorPosition, string Label) ResolveWaveAnchor(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        WaveTargetMode targetMode) =>
        Se2DefinitionHelper.ResolveTacticalTargetAnchor(
            serverSession,
            player,
            profile,
            waveTarget: targetMode,
            dropTarget: null,
            cachedBaseGrid: _npcPatcher.ResolvedBaseGrid);
}
