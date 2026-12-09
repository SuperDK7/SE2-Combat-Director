namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Implements Phase 7 Grid Capture ("Capture or Defend the Flag", Decision D7-2):
/// - Offensive Capture: Holding near an enemy encounter grid's Command Antenna with defenders cleared
///   transfers ownership to the local player via <see cref="OwnershipSessionComponent.TryTransferOwnership"/>.
/// - Defensive Flag Mode: If hostile NPCs hold uncontested near a player Base Antenna, triggers a Comms Hack
///   (reinforcement paratroopers + temporary 45 s base power brownout, never deleting or stealing the base).
/// </summary>
internal sealed class GridCaptureController
{
    private readonly ProceduralEncounterGridFactory _gridFactory;
    private readonly List<CapturableTarget> _capturables = new();
    private readonly Dictionary<PowerableBlockComponent, bool> _brownedOutBlocks = new(ReferenceEqualityComparer.Instance);

    private GridCaptureSettings _settings = new();
    private DateTime _lastTickUtc = DateTime.UtcNow;
    private double _defendFlagProgressSeconds;
    private DateTime? _brownoutRestoreAtUtc;
    private DateTime _nextDefenseHackCooldownUtc = DateTime.MinValue;

    public GridCaptureController(ProceduralEncounterGridFactory gridFactory)
    {
        _gridFactory = gridFactory ?? throw new ArgumentNullException(nameof(gridFactory));
    }

    public int PendingCapturableCount => _capturables.Count;

    public string? ActiveCaptureStatus { get; private set; }

    public event Action<string, Vector3D>? GridCapturedByPlayer;

    public event Action<Vector3D>? BaseAntennaHacked;

    public void Apply(GridCaptureSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    public void RegisterCapturableGrid(Entity gridEntity, string displayName)
    {
        if (!Se2DefinitionHelper.IsEntityActive(gridEntity)) return;
        for (var i = 0; i < _capturables.Count; i++)
        {
            if (ReferenceEquals(_capturables[i].GridEntity, gridEntity))
            {
                return;
            }
        }

        _capturables.Add(new CapturableTarget(gridEntity, displayName, 0.0, null));
    }

    public void ProcessRuntimeTick(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        SmokeAndWeatherDirector smokeAndWeather,
        ParatrooperController paratroopers,
        CombatDirectorProfile profile,
        Random rng)
    {
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - _lastTickUtc).TotalSeconds, 0.05, 2.0);
        _lastTickUtc = now;

        RestoreExpiredBrownoutIfDue(now);

        if (serverSession is null || serverSession.IsUnloading)
        {
            ActiveCaptureStatus = null;
            return;
        }

        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        if (ownership is null || identities is null)
        {
            return;
        }

        ActiveCaptureStatus = null;

        if (_settings.EnableOffensiveGridCapture && player.PlayerPosition.HasValue)
        {
            TickOffensiveCapture(serverSession, clientSession, ownership, identities, player, smokeAndWeather, dt);
        }

        if (_settings.EnableDefendBaseAntennaFlag && player.PlayerPosition.HasValue)
        {
            TickDefensiveAntennaFlag(serverSession, clientSession, ownership, identities, player, paratroopers, profile, rng, now, dt);
        }
    }

    public void Reset(Session? serverSession)
    {
        foreach (var cap in _capturables)
        {
            Se2GpsHelper.TryRemoveMarker(cap.StatusMarker);
        }

        _capturables.Clear();
        RestoreBrownedOutBlocks();
        _defendFlagProgressSeconds = 0.0;
        _brownoutRestoreAtUtc = null;
        ActiveCaptureStatus = null;
    }

    private void TickOffensiveCapture(
        Session serverSession,
        Session? clientSession,
        OwnershipSessionComponent ownership,
        IdentitiesSessionComponent identities,
        Se2WorldContextScanner.PlayerContextInfo player,
        SmokeAndWeatherDirector smokeAndWeather,
        double dt)
    {
        var localOwner = ownership.GetDefaultOwner();
        var holdNeeded = Math.Clamp(_settings.CaptureHoldSeconds.Value, 3.0, 180.0);
        var captureRadius = Math.Clamp(_settings.CaptureRadiusMeters, 2.0, 30.0);
        var hostiles = Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities);
        var playerPos = player.PlayerPosition!.Value;

        for (var i = _capturables.Count - 1; i >= 0; i--)
        {
            var item = _capturables[i];
            if (!Se2DefinitionHelper.IsEntityActive(item.GridEntity))
            {
                Se2GpsHelper.TryRemoveMarker(item.StatusMarker);
                _capturables.RemoveAt(i);
                continue;
            }

            if (ownership.TryGetOwnerOf(item.GridEntity).Equals(localOwner))
            {
                _gridFactory.MarkGridCapturedByPlayer(item.GridEntity);
                Se2GpsHelper.TryRemoveMarker(item.StatusMarker);
                _capturables.RemoveAt(i);
                continue;
            }

            var anchorPos = ResolveCaptureAnchor(serverSession, item.GridEntity);
            var distToPlayer = Se2DefinitionHelper.DistanceBetween(playerPos, anchorPos);
            if (distToPlayer > captureRadius)
            {
                item.ProgressSeconds = Math.Max(0.0, item.ProgressSeconds - (dt * 0.5));
                continue;
            }

            var defendersNearby = 0;
            foreach (var h in hostiles)
            {
                if (h.Entity is not null &&
                    Se2WorldContextScanner.TryReadWorldTransform(h.Entity, out var hWt) &&
                    Se2DefinitionHelper.DistanceBetween(anchorPos, hWt.Position) <= 14.0)
                {
                    defendersNearby++;
                }
            }

            if (defendersNearby > 0)
            {
                ActiveCaptureStatus = $"Clear {defendersNearby} defender(s) to capture {item.DisplayName}";
                continue;
            }

            item.ProgressSeconds += dt;
            var pct = (int)Math.Clamp((item.ProgressSeconds / holdNeeded) * 100.0, 0, 100);
            ActiveCaptureStatus = $"Capturing {item.DisplayName}: {pct}%";

            if (item.ProgressSeconds < holdNeeded)
            {
                continue;
            }

            TransferGridToPlayer(serverSession, ownership, item.GridEntity, localOwner);
            _gridFactory.MarkGridCapturedByPlayer(item.GridEntity);
            Se2GpsHelper.TryRemoveMarker(item.StatusMarker);
            item.StatusMarker = Se2GpsHelper.TryCreateMarker(
                serverSession,
                $"CAPTURED: {item.DisplayName}",
                "Captured enemy structure/vehicle — now permanently yours.",
                anchorPos,
                new ColorSRGB(0.25f, 0.92f, 0.45f, 1f),
                item.GridEntity,
                new Vector3(0, 3f, 0),
                removeWithEntity: true);

            var up = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, anchorPos, player);
            smokeAndWeather.SpawnFlashBurst(clientSession, anchorPos + up * 2.0, Quaternion.Identity);
            ActiveCaptureStatus = $"Captured {item.DisplayName}!";
            GridCapturedByPlayer?.Invoke(item.DisplayName, anchorPos);
            _capturables.RemoveAt(i);
            BridgeDiagnosticsLogger.Info("GridCapture", $"Player captured '{item.DisplayName}' cleanly.");
        }
    }

    private void TickDefensiveAntennaFlag(
        Session serverSession,
        Session? clientSession,
        OwnershipSessionComponent ownership,
        IdentitiesSessionComponent identities,
        Se2WorldContextScanner.PlayerContextInfo player,
        ParatrooperController paratroopers,
        CombatDirectorProfile profile,
        Random rng,
        DateTime now,
        double dt)
    {
        if (now < _nextDefenseHackCooldownUtc) return;

        var antennas = Se2WorldContextScanner.CollectPlayerAntennas(serverSession, player.PlayerPosition, ownership, player.LocalOwnerId);
        if (antennas.Count == 0)
        {
            _defendFlagProgressSeconds = 0.0;
            return;
        }

        var hostiles = Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities);
        var hackNeeded = Math.Clamp(_settings.EnemyAntennaHackSeconds.Value, 5.0, 300.0);
        var contested = false;
        var contestedPos = Vector3D.Zero;
        Entity? hackedGridEntity = null;

        foreach (var ant in antennas)
        {
            var enemyTouching = false;
            foreach (var h in hostiles)
            {
                if (h.Entity is not null &&
                    Se2WorldContextScanner.TryReadWorldTransform(h.Entity, out var hWt) &&
                    Se2DefinitionHelper.DistanceBetween(ant.WorldPosition, hWt.Position) <= 5.0)
                {
                    enemyTouching = true;
                    break;
                }
            }

            if (!enemyTouching) continue;

            var playerGuarding = Se2DefinitionHelper.DistanceBetween(player.PlayerPosition!.Value, ant.WorldPosition) <= 10.0;
            if (!playerGuarding)
            {
                contested = true;
                contestedPos = ant.WorldPosition;
                hackedGridEntity = ant.OwningGrid?.Entity;
                break;
            }
        }

        if (!contested)
        {
            _defendFlagProgressSeconds = Math.Max(0.0, _defendFlagProgressSeconds - dt);
            return;
        }

        _defendFlagProgressSeconds += dt;
        var pct = (int)Math.Clamp((_defendFlagProgressSeconds / hackNeeded) * 100.0, 0, 100);
        ActiveCaptureStatus = $"ALERT: Enemy hacking base antenna ({pct}%)!";

        if (_defendFlagProgressSeconds < hackNeeded)
        {
            return;
        }

        _defendFlagProgressSeconds = 0.0;
        _nextDefenseHackCooldownUtc = now.AddSeconds(90);

        TriggerBaseBrownout(serverSession, hackedGridEntity, contestedPos, now, durationSeconds: 45.0);
        paratroopers.SpawnParatroopersNow(serverSession, clientSession, player, profile, null, rng);
        BaseAntennaHacked?.Invoke(contestedPos);
        BridgeDiagnosticsLogger.Warn("GridCapture", "Enemy completed Base Antenna hack: triggered 45 s base-scoped power brownout + paratrooper reinforcement.");
    }

    private void TriggerBaseBrownout(
        Session serverSession,
        Entity? hackedGridEntity,
        Vector3D hackedAntennaPos,
        DateTime now,
        double durationSeconds)
    {
        RestoreBrownedOutBlocks();

        // B-06: Scope brownout strictly to PowerableBlockComponents on the hacked base grid (never world-wide).
        if (hackedGridEntity is not null)
        {
            foreach (var powerable in ProceduralEncounterGridFactory.FindComponentsOnGrid<PowerableBlockComponent>(serverSession, hackedGridEntity))
            {
                if (powerable.Enabled)
                {
                    _brownedOutBlocks[powerable] = true;
                    powerable.Enabled = false;
                }
            }
        }
        else
        {
            foreach (var powerable in Se2WorldContextScanner.FindAllComponents<PowerableBlockComponent>(serverSession))
            {
                if (!powerable.Enabled || powerable.Entity is null) continue;
                if (!Se2WorldContextScanner.TryReadWorldTransform(powerable.Entity, out var pWt)) continue;
                if (Se2DefinitionHelper.DistanceBetween(pWt.Position, hackedAntennaPos) > 120.0) continue;

                _brownedOutBlocks[powerable] = true;
                powerable.Enabled = false;
            }
        }

        _brownoutRestoreAtUtc = now.AddSeconds(durationSeconds);
    }

    private void RestoreExpiredBrownoutIfDue(DateTime now)
    {
        if (_brownoutRestoreAtUtc.HasValue && now >= _brownoutRestoreAtUtc.Value)
        {
            RestoreBrownedOutBlocks();
            _brownoutRestoreAtUtc = null;
        }
    }

    private void RestoreBrownedOutBlocks()
    {
        foreach (var kvp in _brownedOutBlocks)
        {
            try
            {
                if (Se2DefinitionHelper.IsEntityActive(kvp.Key.Entity))
                {
                    kvp.Key.Enabled = kvp.Value;
                }
            }
            catch
            {
            }
        }

        _brownedOutBlocks.Clear();
    }

    private static Vector3D ResolveCaptureAnchor(Session serverSession, Entity gridEntity)
    {
        var antennas = ProceduralEncounterGridFactory.FindComponentsOnGrid<AntennaComponent>(serverSession, gridEntity);
        foreach (var ant in antennas)
        {
            if (ant.Entity is not null && Se2WorldContextScanner.TryReadWorldTransform(ant.Entity, out var wt))
            {
                return wt.Position;
            }
        }

        return Se2WorldContextScanner.TryReadWorldTransform(gridEntity, out var gridWt)
            ? gridWt.Position
            : Vector3D.Zero;
    }

    private static void TransferGridToPlayer(
        Session serverSession,
        OwnershipSessionComponent ownership,
        Entity gridEntity,
        IdentityId localOwner)
    {
        try
        {
            ownership.TryTransferOwnership(gridEntity, localOwner);
        }
        catch
        {
        }

        foreach (var entity in Se2WorldContextScanner.SafeEnumerateEntities(serverSession.Entities))
        {
            if (!Se2DefinitionHelper.IsEntityActive(entity)) continue;
            var owning = Se2WorldContextScanner.TryResolveOwningCubeGrid(entity);
            if (!ReferenceEquals(owning?.Entity, gridEntity)) continue;

            try
            {
                ownership.TryTransferOwnership(entity, localOwner);
            }
            catch
            {
            }
        }
    }

    private sealed class CapturableTarget(
        Entity gridEntity,
        string displayName,
        double progressSeconds,
        Se2GpsHelper.MarkerHandle? statusMarker)
    {
        public Entity GridEntity { get; } = gridEntity;
        public string DisplayName { get; } = displayName;
        public double ProgressSeconds { get; set; } = progressSeconds;
        public Se2GpsHelper.MarkerHandle? StatusMarker { get; set; } = statusMarker;
    }
}
