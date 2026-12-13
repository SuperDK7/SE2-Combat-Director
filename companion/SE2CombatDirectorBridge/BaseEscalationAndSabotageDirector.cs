namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.VRage.AI.BehaviorTree.Definitions;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2CombatDirector.Contracts.Calculations;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Implements Phase 7 Base Siege Escalation &amp; Sabotage (Decisions D7-4 &amp; D7-5):
/// - Live <see cref="BaseThreatTierMultiplier"/> computed from player Base blocks, active Power blocks, and powered Turrets
/// - Pre-siege Recon Scout counterplay (sniping the Scout within 45 s cancels the incoming wave &amp; reveals bunker intel)
/// - Flare-telegraphed Artillery salvos at high tier (diverted by active Decoy blocks)
/// - 33 ms parabolic Jump-Jet roof flankers
/// - Power Grid Blackout Saboteur squads targeting Solar/Wind/Battery banks
/// </summary>
internal sealed class BaseEscalationAndSabotageDirector
{
    private static readonly TimeSpan JumpTickInterval = TimeSpan.FromMilliseconds(33);

    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly SmokeAndWeatherDirector _smokeAndWeather;
    private readonly WorldOperationsDirector _operationsDirector;
    private readonly Func<Action, TimeSpan, bool> _tryEnqueueDelayed;
    private readonly List<JumpFlankerArc> _activeJumpers = new();

    private BaseSiegeEscalationSettings _settings = new();
    private Se2WorldContextScanner.BaseInfrastructureSnapshot _latestBaseInfra = new(0, 0, 0, 0, [], [], []);
    private DateTime _nextInfraScanUtc = DateTime.MinValue;
    private Entity? _activeReconScout;
    private Se2GpsHelper.MarkerHandle? _reconMarker;
    private DateTime _reconDeadlineUtc = DateTime.MinValue;
    private bool _reconWaveClearedThisCycle;
    private DateTime _nextArtilleryCheckUtc = DateTime.MinValue;
    private DateTime _nextSaboteurCheckUtc = DateTime.MinValue;
    private DateTime _nextJumpFlankerUtc = DateTime.MinValue;
    private bool _jumpLoopScheduled;

    public BaseEscalationAndSabotageDirector(
        NpcDefinitionPatcher npcPatcher,
        SmokeAndWeatherDirector smokeAndWeather,
        WorldOperationsDirector operationsDirector,
        Func<Action, TimeSpan, bool> tryEnqueueDelayed)
    {
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
        _smokeAndWeather = smokeAndWeather ?? throw new ArgumentNullException(nameof(smokeAndWeather));
        _operationsDirector = operationsDirector ?? throw new ArgumentNullException(nameof(operationsDirector));
        _tryEnqueueDelayed = tryEnqueueDelayed ?? throw new ArgumentNullException(nameof(tryEnqueueDelayed));
    }

    public double BaseThreatTierMultiplier { get; private set; } = 1.0;

    public int BasePowerBlocksCount => _latestBaseInfra.ActivePowerBlocks;

    public int BaseActiveTurretsCount => _latestBaseInfra.ActiveTurrets;

    public int ActiveBroadcastingAntennasCount => _latestBaseInfra.ActiveBroadcastingAntennas;

    public bool ReconScoutActive => _activeReconScout is not null && Se2DefinitionHelper.IsEntityActive(_activeReconScout);

    public event Action<string>? EscalationCueRaised;

    public void Apply(BaseSiegeEscalationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _nextInfraScanUtc = DateTime.MinValue;
    }

    public void ProcessRuntimeTick(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        WaveDirector waveDirector,
        CombatDirectorProfile profile,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue || !_settings.Enabled)
        {
            BaseThreatTierMultiplier = 1.0;
            return;
        }

        var now = DateTime.UtcNow;
        if (now >= _nextInfraScanUtc)
        {
            _nextInfraScanUtc = now.AddSeconds(2.5);
            var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
            _latestBaseInfra = Se2WorldContextScanner.ScanPlayerBaseInfrastructure(
                serverSession,
                _npcPatcher.ResolvedBaseGrid,
                ownership,
                player.LocalOwnerId);
        }

        BaseThreatTierMultiplier = CombatDirectorMath.ComputeBaseSiegeEscalationMultiplier(
            _latestBaseInfra.TotalBlocks,
            _latestBaseInfra.ActivePowerBlocks,
            _latestBaseInfra.ActiveTurrets,
            _settings.ScaleByBlockFootprint,
            _settings.ScaleByPowerOutput,
            _settings.ScaleByActiveTurrets);

        TickReconScoutCounterplay(serverSession, player, waveDirector, now, rng);
        TickHighTierArtillery(serverSession, clientSession, player, now, rng);
        TickPowerSaboteurs(serverSession, player, now, rng);
        TickJumpPackFlankers(serverSession, clientSession, player, now, rng);
    }

    public void Reset(Session? serverSession)
    {
        Se2GpsHelper.TryRemoveMarker(_reconMarker);
        _reconMarker = null;
        _activeReconScout = null;
        _reconWaveClearedThisCycle = false;
        _activeJumpers.Clear();
        BaseThreatTierMultiplier = 1.0;
    }

    private void TickReconScoutCounterplay(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        WaveDirector waveDirector,
        DateTime now,
        Random rng)
    {
        if (!_settings.EnablePreSiegeReconScout) return;

        if (_activeReconScout is not null)
        {
            var alive = Se2DefinitionHelper.IsEntityActive(_activeReconScout) &&
                        (Se2DefinitionHelper.FindComponentOnEntity<Keen.Game2.Simulation.WorldObjects.Characters.CharacterLifeComponent>(_activeReconScout)?.IsAlive ?? false);
            if (!alive)
            {
                Se2GpsHelper.TryRemoveMarker(_reconMarker);
                _reconMarker = null;
                _activeReconScout = null;
                waveDirector.DelayNextWaveBySeconds(180.0);
                _operationsDirector.RevealNearestBunkerMarker(serverSession);
                EscalationCueRaised?.Invoke("ReconScoutEliminated");
                BridgeDiagnosticsLogger.Info("BaseEscalation", "Pre-siege Recon Scout eliminated — incoming wave cancelled/delayed by 3 minutes!");
                return;
            }

            if (now >= _reconDeadlineUtc)
            {
                Se2GpsHelper.TryRemoveMarker(_reconMarker);
                _reconMarker = null;
                _activeReconScout = null;
            }

            return;
        }

        if (waveDirector.NextWaveCountdownSeconds is > 5.0 and <= 48.0 && !_reconWaveClearedThisCycle)
        {
            _reconWaveClearedThisCycle = true;
            var anchor = _npcPatcher.ResolvedBaseCenterPosition ?? player.PlayerPosition!.Value;
            var angle = rng.NextDouble() * Math.PI * 2.0;
            var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(
                serverSession,
                player,
                anchor,
                anchor,
                Math.Cos(angle) * 175.0,
                Math.Sin(angle) * 175.0,
                heightAboveSurface: 0.35);

            var req = new DirectedSpawnRequest(
                wt,
                PluginSpawnCategory.ExtraEncounter,
                "CD_ReconScout",
                InitialThreatPosition: anchor,
                OnSpawned: entity =>
                {
                    _activeReconScout = entity;
                    _reconDeadlineUtc = DateTime.UtcNow.AddSeconds(45.0);
                    _reconMarker = Se2GpsHelper.TryCreateMarker(
                        serverSession,
                        "RECON SCOUT SPOTTED",
                        "Eliminate the Recon Scout before it escapes to cancel the upcoming Siege Wave!",
                        wt.Position,
                        new ColorSRGB(1f, 0.88f, 0.25f, 1f),
                        entity,
                        new Vector3(0, 2.2f, 0));
                });

            _npcPatcher.EnqueueDirectedSpawns([req], serverSession, evictAmbientIfFull: false);
            _npcPatcher.TriggerImmediateDrain(serverSession, player, rng);
            EscalationCueRaised?.Invoke("ReconScoutSpotted");
        }
        else if (waveDirector.NextWaveCountdownSeconds is null or > 60.0)
        {
            _reconWaveClearedThisCycle = false;
        }
    }

    private void TickHighTierArtillery(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        DateTime now,
        Random rng)
    {
        if (!_settings.EnableArtilleryBombardmentAtHighTier || BaseThreatTierMultiplier < 1.75 || now < _nextArtilleryCheckUtc)
        {
            return;
        }

        if (_latestBaseInfra.TurretTargets.Count == 0 && _latestBaseInfra.DecoyTargets.Count == 0)
        {
            return;
        }

        _nextArtilleryCheckUtc = now.AddSeconds(35.0);
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        var hostiles = identities is not null ? Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities) : [];
        if (hostiles.Count == 0) return;

        // Decoys divert artillery strikes first!
        var targetList = _latestBaseInfra.DecoyTargets.Count > 0 ? _latestBaseInfra.DecoyTargets : _latestBaseInfra.TurretTargets;
        var targetPos = targetList[rng.Next(targetList.Count)];
        var up = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, targetPos, player);
        _smokeAndWeather.SpawnFlashBurst(clientSession, targetPos + up * 1.5, Quaternion.Identity);
        EscalationCueRaised?.Invoke("ArtilleryInbound");

        var shooter = hostiles[0].Entity!;
        _tryEnqueueDelayed(() =>
        {
            if (serverSession.IsUnloading || !Se2DefinitionHelper.IsEntityActive(shooter)) return;
            FireArtilleryShell(serverSession, shooter, targetPos + up * 1.0, up);
        }, TimeSpan.FromSeconds(3.5));
    }

    private void TickPowerSaboteurs(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        DateTime now,
        Random rng)
    {
        if (!_settings.EnablePowerBlackoutSaboteurs || now < _nextSaboteurCheckUtc) return;
        if (_latestBaseInfra.PowerTargets.Count == 0 && _latestBaseInfra.DecoyTargets.Count == 0) return;

        _nextSaboteurCheckUtc = now.AddSeconds(120.0);
        var targetPool = _latestBaseInfra.DecoyTargets.Count > 0 ? _latestBaseInfra.DecoyTargets : _latestBaseInfra.PowerTargets;
        var targetPos = targetPool[rng.Next(targetPool.Count)];

        var reqs = new List<DirectedSpawnRequest>(2);
        for (var i = 0; i < 2; i++)
        {
            var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, targetPos, targetPos, 95.0 + (i * 4.0), (i - 0.5) * 12.0, 0.35);
            reqs.Add(new DirectedSpawnRequest(wt, PluginSpawnCategory.Wave, $"CD_PowerSaboteur_{i + 1}", InitialThreatPosition: targetPos));
        }

        _npcPatcher.EnqueueDirectedSpawns(reqs, serverSession, evictAmbientIfFull: false);
        EscalationCueRaised?.Invoke("SabotageAndAntennaHack");
    }

    private void TickJumpPackFlankers(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        DateTime now,
        Random rng)
    {
        if (!_settings.EnableJumpPackRoofFlankers || BaseThreatTierMultiplier < 1.5 || now < _nextJumpFlankerUtc)
        {
            return;
        }

        var baseCenter = _npcPatcher.ResolvedBaseCenterPosition;
        if (!baseCenter.HasValue) return;

        var dm = Singleton<DefinitionManager>.Instance;
        if (_settings.UseNativeJetpackRoofFlankers && dm is not null)
        {
            var jetpackPrefab = _npcPatcher.PickNativeJetpackPrefab(dm, rng, preferBoatman: true);
            var jetpackBt = Se2DefinitionHelper.TryGetDef<BehaviorTreeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.JetpackPatrolAndRestBt);
            if (jetpackPrefab is not null && jetpackBt is not null)
            {
                _nextJumpFlankerUtc = now.AddSeconds(28.0);
                var spawnPos = baseCenter.Value + new Vector3D((rng.NextDouble() - 0.5) * 35.0, 0.0, (rng.NextDouble() - 0.5) * 35.0);
                var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, spawnPos, player);
                var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, spawnPos, baseCenter.Value, 32.0, 0.0, 14.0);
                var req = new DirectedSpawnRequest(
                    Transform: wt,
                    Category: PluginSpawnCategory.Wave,
                    DebugName: "CD_JetpackRoofFlanker",
                    NpcPrefab: jetpackPrefab,
                    BehaviorTree: jetpackBt,
                    InitialThreatPosition: baseCenter.Value,
                    OnSpawned: entity =>
                    {
                        var move = Se2DefinitionHelper.FindComponentOnEntity<AIMovementComponent>(entity);
                        Se2DefinitionHelper.TryMoveNpcTo(move, baseCenter.Value + (localUp * 6.0), true, true, MoveSpeed.Run, 0f, 3.0f);
                    });
                _npcPatcher.EnqueueDirectedSpawns([req], serverSession, evictAmbientIfFull: false);
                _smokeAndWeather.SpawnArrivalSmokeAndFlare(clientSession, wt.Position, wt.Orientation);
                return;
            }
        }

        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        if (identities is null) return;

        var hostiles = Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities);
        foreach (var h in hostiles)
        {
            if (h.Entity is null || Se2DefinitionHelper.IsNpcRagdolledOrMalfunctioning(h.Entity) || !Se2WorldContextScanner.TryReadWorldTransform(h.Entity, out var hWt)) continue;
            var dist = Se2DefinitionHelper.DistanceBetween(hWt.Position, baseCenter.Value);
            if (dist is >= 18.0 and <= 55.0)
            {
                _nextJumpFlankerUtc = now.AddSeconds(24.0);
                var up = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, hWt.Position, player);
                var landPos = baseCenter.Value + up * 6.0;
                _smokeAndWeather.SpawnArrivalSmokeAndFlare(clientSession, hWt.Position + up * 0.5, hWt.Orientation);
                _activeJumpers.Add(new JumpFlankerArc(h.Entity, hWt.Position, landPos, up, DateTime.UtcNow, 1.8));
                EnsureJumpLoopScheduled();
                break;
            }
        }
    }

    private void EnsureJumpLoopScheduled()
    {
        if (_jumpLoopScheduled || _activeJumpers.Count == 0) return;
        _jumpLoopScheduled = true;
        if (!_tryEnqueueDelayed(TickJumpFlankersOnGameThread, JumpTickInterval))
        {
            _jumpLoopScheduled = false;
        }
    }

    private void TickJumpFlankersOnGameThread()
    {
        _jumpLoopScheduled = false;
        if (_activeJumpers.Count == 0) return;

        var now = DateTime.UtcNow;
        for (var i = _activeJumpers.Count - 1; i >= 0; i--)
        {
            var j = _activeJumpers[i];
            if (!Se2DefinitionHelper.IsEntityActive(j.NpcEntity) ||
                Se2DefinitionHelper.IsNpcRagdolledOrMalfunctioning(j.NpcEntity))
            {
                _activeJumpers.RemoveAt(i);
                continue;
            }

            var t = Math.Clamp((now - j.StartUtc).TotalSeconds / j.DurationSeconds, 0.0, 1.0);
            var pos = Vector3D.Lerp(j.StartPos, j.EndPos, t) + j.LocalUp * (Math.Sin(t * Math.PI) * 14.0);
            var wtComp = Se2DefinitionHelper.FindComponentOnEntity<WorldTransformComponent>(j.NpcEntity);
            if (wtComp is not null)
            {
                wtComp.WorldTransform = Se2DefinitionHelper.CreateOrientedTransform(pos, j.EndPos, j.LocalUp);
            }

            if (t >= 1.0)
            {
                _activeJumpers.RemoveAt(i);
            }
        }

        if (_activeJumpers.Count > 0)
        {
            EnsureJumpLoopScheduled();
        }
    }

    private static void FireArtilleryShell(Session serverSession, Entity shooter, Vector3D targetPos, Vector3D localUp)
    {
        try
        {
            var dm = Singleton<DefinitionManager>.Instance;
            var projSys = Se2WorldContextScanner.TryFindComponent<ProjectileSystemSessionComponent>(serverSession);
            var rocketDef = Se2DefinitionHelper.TryGetDef<ProjectileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ProjectileRocketLauncher);
            if (projSys is null || rocketDef is null || !Se2WorldContextScanner.TryReadWorldTransform(shooter, out var srcWt)) return;

            var (fwd, _) = Se2DefinitionHelper.BuildTangentFrame(localUp);
            var shotWorld = Se2DefinitionHelper.CreateOrientedTransform(targetPos + localUp * 12.0, targetPos, fwd);
            var invSrc = Quaternion.Conjugate(srcWt.Orientation);
            var relPos = Se2WorldContextScanner.RotateVectorByQuaternion(shotWorld.Position - srcWt.Position, invSrc);
            var relRot = Quaternion.Normalize(invSrc * shotWorld.Orientation);
            var rel = new RelativeTransform(new Vector3((float)relPos.X, (float)relPos.Y, (float)relPos.Z), relRot);

            BridgeDiagnosticsLogger.Info(
                "Explosions",
                $"ArtilleryShell fired at ({targetPos.X:0.0},{targetPos.Y:0.0},{targetPos.Z:0.0}) by shooter={shooter.DebugName ?? Se2WorldContextScanner.TryReadEntityPackedId(shooter, shooter)}.");
            projSys.ShootProjectile(rocketDef, rel, shooter, shooter, shooter.DEntity, null, null);
        }
        catch
        {
        }
    }

    private sealed record JumpFlankerArc(
        Entity NpcEntity,
        Vector3D StartPos,
        Vector3D EndPos,
        Vector3D LocalUp,
        DateTime StartUtc,
        double DurationSeconds);
}
