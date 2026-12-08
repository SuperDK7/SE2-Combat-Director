namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Characters.Stats;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;

/// <summary>
/// Game-thread controller implementing per-NPC virtual effective HP on top of Keen's shared,
/// registered <see cref="StatDefinition"/> so HUD health bars, replication, and ragdoll death
/// work cleanly for both scaled-up bosses/random rolls and scaled-down enemies without cloning
/// unregistered stat definitions or mutating <c>GameData</c>.
/// </summary>
internal sealed class VirtualEffectiveHpController
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(33);
    private static readonly FieldInfo? LifeDefinitionField =
        typeof(CharacterLifeComponent).GetField("_definition", BindingFlags.NonPublic | BindingFlags.Instance);

    private readonly Func<Action, TimeSpan, bool> _tryEnqueueDelayed;
    private readonly Dictionary<Entity, VirtualHealthState> _states = new();
    private readonly List<Entity> _iterationScratch = new();
    private bool _tickScheduled;
    private float _estimatedMaxSingleHitDamage = 55f;

    public VirtualEffectiveHpController(Func<Action, TimeSpan, bool> tryEnqueueDelayed)
    {
        _tryEnqueueDelayed = tryEnqueueDelayed ?? throw new ArgumentNullException(nameof(tryEnqueueDelayed));
    }

    public int TrackedCount => _states.Count;

    /// <summary>
    /// Updates the expected single-hit burst threshold (e.g. player sniper crit with multiplier)
    /// so virtual-HP buffering keeps enough native HP in reserve to avoid premature one-shots
    /// before the 33 ms tick can absorb excess damage.
    /// </summary>
    public void SetEstimatedMaxSingleHitDamage(float estimatedMaxSingleHitDamage)
    {
        _estimatedMaxSingleHitDamage = float.IsFinite(estimatedMaxSingleHitDamage)
            ? Math.Clamp(estimatedMaxSingleHitDamage, 25f, 1000f)
            : 55f;
    }

    /// <summary>
    /// Registers an NPC for virtual effective HP tracking or updates its target effective max HP
    /// live while preserving its current percentage of remaining health.
    /// </summary>
    public bool RegisterOrUpdateNpc(Entity npcEntity, float multiplier)
    {
        var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(npcEntity);
        var stats = Se2DefinitionHelper.FindComponentOnEntity<StatCollectionComponent>(npcEntity);
        if (life is null || stats is null || !life.IsAlive)
        {
            return false;
        }

        if (LifeDefinitionField?.GetValue(life) is not CharacterLifeComponentDefinition lifeDef ||
            lifeDef.HealthStat is not { } healthStat)
        {
            return false;
        }

        var clampedMult = float.IsFinite(multiplier) ? Math.Clamp(multiplier, 0.05f, 1000f) : 1f;
        var baseMax = Math.Max(1f, healthStat.MaxValue);
        var targetEffectiveMax = Math.Max(1f, baseMax * clampedMult);

        // If already near-vanilla 1x and not previously tracked, leave native tracking untouched.
        if (Math.Abs(clampedMult - 1f) < 0.005f && !_states.ContainsKey(npcEntity))
        {
            return true;
        }

        if (_states.TryGetValue(npcEntity, out var existing))
        {
            SyncDamageDelta(existing);
            if (!life.IsAlive || existing.VirtualHp <= 0.01f)
            {
                _states.Remove(npcEntity);
                return false;
            }

            var ratio = Math.Clamp(existing.VirtualHp / Math.Max(1f, existing.EffectiveMaxHp), 0f, 1f);
            existing.EffectiveMaxHp = targetEffectiveMax;
            existing.VirtualHp = Math.Max(0.05f, ratio * targetEffectiveMax);
            ApplyMappedNativeHealth(existing);

            if (Math.Abs(clampedMult - 1f) < 0.005f)
            {
                _states.Remove(npcEntity);
            }
            else
            {
                EnsureTickScheduled();
            }

            return true;
        }

        var currentRatio = Math.Clamp(life.Health / baseMax, 0f, 1f);
        if (currentRatio <= 0.0001f)
        {
            return false;
        }

        var initialVirtual = Math.Max(0.05f, currentRatio * targetEffectiveMax);
        var state = new VirtualHealthState(npcEntity, life, stats, healthStat, baseMax, targetEffectiveMax, initialVirtual, life.Health);
        _states[npcEntity] = state;
        ApplyMappedNativeHealth(state);
        EnsureTickScheduled();
        return true;
    }

    public bool TryGetState(Entity npcEntity, out float virtualHp, out float effectiveMaxHp)
    {
        if (_states.TryGetValue(npcEntity, out var state))
        {
            virtualHp = state.VirtualHp;
            effectiveMaxHp = state.EffectiveMaxHp;
            return true;
        }

        virtualHp = 0f;
        effectiveMaxHp = 0f;
        return false;
    }

    public void UnregisterNpc(Entity npcEntity) => _states.Remove(npcEntity);

    /// <summary>
    /// Restores every tracked living NPC's native health to its proportional vanilla value and
    /// clears all virtual health tracking entries. Must be called on the game thread.
    /// </summary>
    public void RestoreAllAndClear()
    {
        if (_states.Count == 0) return;

        _iterationScratch.Clear();
        _iterationScratch.AddRange(_states.Keys);
        foreach (var entity in _iterationScratch)
        {
            if (!_states.TryGetValue(entity, out var state)) continue;
            if (state.Life.IsAlive && Se2DefinitionHelper.IsEntityActive(entity))
            {
                SyncDamageDelta(state);
                var ratio = Math.Clamp(state.VirtualHp / Math.Max(1f, state.EffectiveMaxHp), 0f, 1f);
                var restoredNative = Math.Clamp(ratio * state.BaseMaxHp, ratio > 0f ? 0.5f : 0f, state.BaseMaxHp);
                state.Stats.TrySetValue(state.HealthStat, restoredNative, ignoreCreative: true);
            }
        }

        _states.Clear();
        _iterationScratch.Clear();
    }

    public void ClearWithoutRestore()
    {
        _states.Clear();
        _iterationScratch.Clear();
    }

    private void EnsureTickScheduled()
    {
        if (_tickScheduled || _states.Count == 0) return;
        _tickScheduled = true;

        if (!_tryEnqueueDelayed(TickOnGameThread, TickInterval))
        {
            _tickScheduled = false;
        }
    }

    private void TickOnGameThread()
    {
        _tickScheduled = false;
        if (_states.Count == 0) return;

        _iterationScratch.Clear();
        _iterationScratch.AddRange(_states.Keys);

        foreach (var entity in _iterationScratch)
        {
            if (!_states.TryGetValue(entity, out var state)) continue;

            if (!Se2DefinitionHelper.IsEntityActive(entity) || !state.Life.IsAlive)
            {
                _states.Remove(entity);
                continue;
            }

            if (SyncDamageDelta(state))
            {
                ApplyMappedNativeHealth(state);
                if (!state.Life.IsAlive || state.VirtualHp <= 0.01f)
                {
                    _states.Remove(entity);
                }
            }
        }

        _iterationScratch.Clear();
        if (_states.Count > 0)
        {
            EnsureTickScheduled();
        }
    }

    private static bool SyncDamageDelta(VirtualHealthState state)
    {
        var currentHp = state.Life.Health;
        var rawDelta = state.LastSyncedHp - currentHp;
        if (rawDelta > 0.01f)
        {
            state.VirtualHp = Math.Max(0f, state.VirtualHp - rawDelta);
            return true;
        }

        if (currentHp > state.LastSyncedHp + 0.01f)
        {
            // External heal (if any) occurred: scale virtual HP up proportionally.
            var healGain = currentHp - state.LastSyncedHp;
            var scale = Math.Max(0.1f, state.EffectiveMaxHp / state.BaseMaxHp);
            state.VirtualHp = Math.Min(state.EffectiveMaxHp, state.VirtualHp + healGain * scale);
            state.LastSyncedHp = currentHp;
        }

        return false;
    }

    private void ApplyMappedNativeHealth(VirtualHealthState state)
    {
        float desiredHp;
        if (state.VirtualHp <= 0.01f)
        {
            desiredHp = 0f;
        }
        else if (state.EffectiveMaxHp <= state.BaseMaxHp)
        {
            desiredHp = Math.Clamp((state.VirtualHp / state.EffectiveMaxHp) * state.BaseMaxHp, 0.05f, state.BaseMaxHp);
        }
        else
        {
            var floorMin = Math.Min(state.BaseMaxHp * 0.45f, 55f);
            var safeFloor = Math.Clamp(Math.Max(floorMin, _estimatedMaxSingleHitDamage + 5f), floorMin, state.BaseMaxHp * 0.85f);
            if (state.VirtualHp > safeFloor && state.EffectiveMaxHp > safeFloor + 0.1f)
            {
                var t = (state.VirtualHp - safeFloor) / (state.EffectiveMaxHp - safeFloor);
                desiredHp = Math.Clamp(safeFloor + t * (state.BaseMaxHp - safeFloor), safeFloor, state.BaseMaxHp);
            }
            else
            {
                desiredHp = Math.Clamp(state.VirtualHp, 0.05f, state.BaseMaxHp);
            }
        }

        state.Stats.TrySetValue(state.HealthStat, desiredHp, ignoreCreative: true);
        state.LastSyncedHp = state.Life.Health;
    }

    private sealed class VirtualHealthState(
        Entity npcEntity,
        CharacterLifeComponent life,
        StatCollectionComponent stats,
        StatDefinition healthStat,
        float baseMaxHp,
        float effectiveMaxHp,
        float virtualHp,
        float lastSyncedHp)
    {
        public Entity NpcEntity { get; } = npcEntity;
        public CharacterLifeComponent Life { get; } = life;
        public StatCollectionComponent Stats { get; } = stats;
        public StatDefinition HealthStat { get; } = healthStat;
        public float BaseMaxHp { get; } = baseMaxHp;
        public float EffectiveMaxHp { get; set; } = effectiveMaxHp;
        public float VirtualHp { get; set; } = virtualHp;
        public float LastSyncedHp { get; set; } = lastSyncedHp;
    }
}
