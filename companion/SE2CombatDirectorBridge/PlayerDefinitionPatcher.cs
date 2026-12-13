namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using Keen.Game2.Client.WorldObjects.Character;
using Keen.Game2.Client.WorldObjects.Tools;
using Keen.Game2.Simulation.GameSystems.Explosions;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Characters.Consumables;
using Keen.Game2.Simulation.WorldObjects.Characters.Stats;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.GameSystems.Observers;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Collections;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Patches SE2 player survivability, consumable effectiveness, damage multipliers, movement speed,
/// sniper rifle ballistics/spread/optics (§3.2–§3.3), and runs game-time-aware out-of-combat health regeneration.
/// MUST execute before <see cref="NpcDefinitionPatcher"/> (<c>P0-12</c> ordering invariant).
/// </summary>
internal sealed class PlayerDefinitionPatcher
{
    private const double OutOfCombatRegenDelaySeconds = 8.0;
    private static readonly FieldInfo? LifeTimeField =
        typeof(CharacterLifeComponent).GetField("_time", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? GunDefinitionField =
        typeof(GunToolComponent).GetField("_definition", BindingFlags.NonPublic | BindingFlags.Instance);

    private readonly VanillaDefinitionSnapshotStore _snapshots;
    private readonly VirtualEffectiveHpController _virtualHp;
    private readonly Dictionary<Entity, (float MinSpread, float MaxSpread, TimeSpan Cooldown)> _playerSniperToolOriginalData = new(ReferenceEqualityComparer.Instance);
    private SniperRifleSettings _activeSniperSettings = new();
    private float _resolvedSniperMinDev = 0.005f;
    private float _resolvedSniperAdsDev = 0.003f;
    private float _resolvedSniperMaxDev = 0.014f;
    private float _resolvedSniperRpm = 600f;
    private DateTime? _lastRegenGameTime;

    public PlayerDefinitionPatcher(
        VanillaDefinitionSnapshotStore snapshots,
        VirtualEffectiveHpController virtualHp)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _virtualHp = virtualHp ?? throw new ArgumentNullException(nameof(virtualHp));
    }

    /// <summary>
    /// Shared <see cref="CharacterMovementComponentDefinition"/> scale applied on the most recent patch pass,
    /// exposed so <see cref="NpcDefinitionPatcher"/> can compensate NPC movement and avoid double-scaling enemies.
    /// </summary>
    public float AppliedSharedMoveSpeedScale { get; private set; } = 1f;

    public void Apply(
        CombatDirectorProfile profile,
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng,
        List<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null)
        {
            warnings.Add("DefinitionManager unavailable while applying player & rifle patches.");
            return;
        }

        var serverPlayerChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition);
        var playerStats = serverPlayerChar is not null
            ? Se2DefinitionHelper.FindComponentOnEntity<StatCollectionComponent>(serverPlayerChar)
            : null;

        ApplyPlayerCapacities(dm, profile.Player, playerStats, rng, warnings);
        ApplyProjectileDamageScaling(dm, profile.Player, rng, warnings);
        ApplyConsumableSettings(dm, profile.Player, rng);
        ApplySharedPlayerMovement(dm, profile.Player, rng);
        ApplySniperRifleOverrides(dm, profile.SniperRifle, serverSession, player, rng, warnings);
        ApplyCameraObserverRadius(dm, profile);

        _snapshots.RegisterPostRestoreAction(
            "PlayerDefinitionPatcher.LiveSync",
            () => RestorePlayerSniperToolsAndStats(null));
    }

    public void ResetRuntimeState()
    {
        _lastRegenGameTime = null;
        AppliedSharedMoveSpeedScale = 1f;
        _activeSniperSettings = new SniperRifleSettings();
    }

    /// <summary>
    /// Applies out-of-combat health regeneration (&gt; 8 seconds since last damage using <see cref="IGameTime.CurrentGameTime"/>)
    /// and keeps the local player's equipped rifle synced with isolated <see cref="SniperRifleSettings"/> spread/RPM.
    /// </summary>
    public void TickHealthRegen(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        PlayerCombatSettings settings)
    {
        if (serverSession is not null && _activeSniperSettings.Enabled)
        {
            MaintainPlayerEquippedSniperRifle(serverSession, player);
        }

        var rate = settings.HealthRegenPerSecond.RepresentativeValue;
        if (rate <= 0.001 || serverSession is null)
        {
            _lastRegenGameTime = null;
            return;
        }

        var playerEntity = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition);
        if (playerEntity is null) return;

        var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(playerEntity);
        if (life is null || !life.IsAlive) return;

        var gameTime = LifeTimeField?.GetValue(life) as IGameTime;
        var currentGameTime = gameTime?.CurrentGameTime ?? DateTime.UtcNow;

        if (!_lastRegenGameTime.HasValue)
        {
            _lastRegenGameTime = currentGameTime;
            return;
        }

        var dt = (currentGameTime - _lastRegenGameTime.Value).TotalSeconds;
        _lastRegenGameTime = currentGameTime;
        if (dt <= 0.0 || dt > 5.0)
        {
            return;
        }

        if (life.Health >= life.MaxHealth - 0.01f)
        {
            return;
        }

        var sinceDamage = (currentGameTime - life.LastDamage).TotalSeconds;
        if (sinceDamage >= OutOfCombatRegenDelaySeconds)
        {
            life.Heal((float)(rate * dt));
        }
    }

    private void ApplyPlayerCapacities(
        DefinitionManager dm,
        PlayerCombatSettings settings,
        StatCollectionComponent? playerStats,
        Random rng,
        List<string> warnings)
    {
        PatchStatCapacity(
            dm,
            Se2DefinitionHelper.VanillaGuids.PlayerHealthStat,
            (float)settings.MaxHealth.Resolve(rng),
            playerStats,
            isMultiplier: false,
            warnings);

        PatchStatCapacity(
            dm,
            Se2DefinitionHelper.VanillaGuids.HydrogenStat,
            (float)settings.JetpackFuelCapacity.Resolve(rng),
            playerStats,
            isMultiplier: false,
            warnings);

        PatchStatCapacity(
            dm,
            Se2DefinitionHelper.VanillaGuids.OxygenStat,
            (float)settings.OxygenCapacityMultiplier.Resolve(rng),
            playerStats,
            isMultiplier: true,
            warnings);

        PatchStatCapacity(
            dm,
            Se2DefinitionHelper.VanillaGuids.EnergyStat,
            (float)settings.SuitEnergyCapacityMultiplier.Resolve(rng),
            playerStats,
            isMultiplier: true,
            warnings);
    }

    private void PatchStatCapacity(
        DefinitionManager dm,
        Guid statGuid,
        float targetOrMultiplier,
        StatCollectionComponent? playerStats,
        bool isMultiplier,
        List<string> warnings)
    {
        var statDef = Se2DefinitionHelper.TryGetDef<StatDefinition>(dm, statGuid);
        if (statDef is null)
        {
            warnings.Add($"StatDefinition {statGuid} not found.");
            return;
        }

        var baseMax = Math.Max(1f, _snapshots.GetOriginalOrCurrent<float>(statDef, nameof(StatDefinition.MaxValue)));
        var previousMax = Math.Max(1f, statDef.MaxValue);
        var desiredMax = Math.Max(1f, isMultiplier ? baseMax * targetOrMultiplier : targetOrMultiplier);

        if (Math.Abs(desiredMax - baseMax) < 0.01f && Math.Abs(statDef.MaxValue - baseMax) < 0.01f)
        {
            // Even when desiredMax equals vanilla baseMax (e.g. after VanillaDefinitionSnapshotStore.RestoreAll()
            // already restored StatDefinition.MaxValue back to 100), clamp any previously elevated live character
            // stat value (such as 650 HP) down to desiredMax so extra HP never lingers on the player character.
            if (playerStats is not null && playerStats.TryGetStat(statDef) is { } vanillaStatData && vanillaStatData.Value > desiredMax + 0.01f)
            {
                playerStats.TrySetValue(statDef, desiredMax, ignoreCreative: true);
            }

            return;
        }

        _snapshots.SnapshotAndSet(statDef, nameof(StatDefinition.MaxValue), desiredMax);
        if (statDef.ValueOnSwitchingToCreative.HasValue)
        {
            _snapshots.SnapshotAndSet(statDef, nameof(StatDefinition.ValueOnSwitchingToCreative), (float?)desiredMax);
        }

        if (playerStats is not null && playerStats.TryGetStat(statDef) is { } statData)
        {
            var ratio = Math.Clamp(statData.Value / previousMax, 0f, 1f);
            var scaledValue = Math.Clamp(ratio * desiredMax, statDef.MinValue, desiredMax);
            playerStats.TrySetValue(statDef, scaledValue, ignoreCreative: true);
        }
    }

    private void ApplyProjectileDamageScaling(
        DefinitionManager dm,
        PlayerCombatSettings settings,
        Random rng,
        List<string> warnings)
    {
        var damageTakenMult = Math.Max(0.05f, (float)settings.DamageTakenMultiplier.Resolve(rng));
        var bulletVsNpcMult = Math.Max(0.1f, (float)settings.BulletDamageVsNpcMultiplier.Resolve(rng));

        var playerDmg = Se2DefinitionHelper.TryGetDef<DamageTypeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PlayerCharacterDamage);
        var playerCritDmg = Se2DefinitionHelper.TryGetDef<DamageTypeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.PlayerCharacterCritDamage);
        var npcDmg = Se2DefinitionHelper.TryGetDef<DamageTypeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.NpcCharacterDamage);
        var npcCritDmg = Se2DefinitionHelper.TryGetDef<DamageTypeDefinition>(dm, Se2DefinitionHelper.VanillaGuids.NpcCharacterCritDamage);

        var maxExpectedRifleHit = 50f * bulletVsNpcMult;
        Guid[] coreProjectileGuids =
        [
            Se2DefinitionHelper.VanillaGuids.ProjectileRifle,
            Se2DefinitionHelper.VanillaGuids.ProjectilePistol,
            Se2DefinitionHelper.VanillaGuids.ProjectileRocketLauncher
        ];
        Guid[] optional411ProjectileGuids =
        [
            Se2DefinitionHelper.VanillaGuids.FragGrenadeShrapnelProjectile
        ];

        var needsMutation = Math.Abs(damageTakenMult - 1f) > 0.005f || Math.Abs(bulletVsNpcMult - 1f) > 0.005f;
        foreach (var projGuid in coreProjectileGuids)
        {
            var proj = Se2DefinitionHelper.TryGetDef<ProjectileDefinition>(dm, projGuid);
            if (proj is null)
            {
                warnings.Add($"ProjectileDefinition {projGuid} not found for damage scaling.");
                continue;
            }

            if (!needsMutation) continue;

            ScaleDamageMap(
                proj,
                nameof(ProjectileDefinition.DamageTypeToDamage),
                playerDmg,
                playerCritDmg,
                npcDmg,
                npcCritDmg,
                damageTakenMult,
                bulletVsNpcMult,
                ref maxExpectedRifleHit,
                trackMaxRifleHit: projGuid == Se2DefinitionHelper.VanillaGuids.ProjectileRifle);
        }

        if (needsMutation)
        {
            foreach (var projGuid in optional411ProjectileGuids)
            {
                var proj = Se2DefinitionHelper.TryGetDef<ProjectileDefinition>(dm, projGuid);
                if (proj is null) continue;

                ScaleDamageMap(
                    proj,
                    nameof(ProjectileDefinition.DamageTypeToDamage),
                    playerDmg,
                    playerCritDmg,
                    npcDmg,
                    npcCritDmg,
                    damageTakenMult,
                    bulletVsNpcMult,
                    ref maxExpectedRifleHit,
                    trackMaxRifleHit: false);
            }

            Guid[] explosionGuids =
            [
                Se2DefinitionHelper.VanillaGuids.RocketExplosion,
                Se2DefinitionHelper.VanillaGuids.FragGrenadeExplosionDef,
                Se2DefinitionHelper.VanillaGuids.JetpackExplosion
            ];

            foreach (var expGuid in explosionGuids)
            {
                var exp = Se2DefinitionHelper.TryGetDef<ExplosionDefinition>(dm, expGuid);
                if (exp is null) continue;

                ScaleDamageMap(
                    exp,
                    nameof(ExplosionDefinition.DamageTypeToDamage),
                    playerDmg,
                    playerCritDmg,
                    npcDmg,
                    npcCritDmg,
                    damageTakenMult,
                    bulletVsNpcMult,
                    ref maxExpectedRifleHit,
                    trackMaxRifleHit: false);
            }
        }

        _virtualHp.SetEstimatedMaxSingleHitDamage(maxExpectedRifleHit);
    }

    private void ScaleDamageMap(
        Definition targetDef,
        string memberName,
        DamageTypeDefinition? playerDmg,
        DamageTypeDefinition? playerCritDmg,
        DamageTypeDefinition? npcDmg,
        DamageTypeDefinition? npcCritDmg,
        float damageTakenMult,
        float bulletVsNpcMult,
        ref float maxExpectedRifleHit,
        bool trackMaxRifleHit)
    {
        var baseline = _snapshots.GetOriginalOrCurrent<DictionaryReader<DamageTypeDefinition, float>>(targetDef, memberName);
        if (baseline.Count == 0)
        {
            return;
        }

        var copy = new Dictionary<DamageTypeDefinition, float>();
        foreach (var kvp in baseline)
        {
            var value = kvp.Value;
            if ((playerDmg is not null && ReferenceEquals(kvp.Key, playerDmg)) ||
                (playerCritDmg is not null && ReferenceEquals(kvp.Key, playerCritDmg)))
            {
                value *= damageTakenMult;
            }
            else if ((npcDmg is not null && ReferenceEquals(kvp.Key, npcDmg)) ||
                     (npcCritDmg is not null && ReferenceEquals(kvp.Key, npcCritDmg)))
            {
                value *= bulletVsNpcMult;
                if (trackMaxRifleHit)
                {
                    maxExpectedRifleHit = Math.Max(maxExpectedRifleHit, value);
                }
            }

            copy[kvp.Key] = value;
        }

        _snapshots.SnapshotAndSet(
            targetDef,
            memberName,
            new DictionaryReader<DamageTypeDefinition, float>(copy));
    }

    private void ApplyConsumableSettings(DefinitionManager dm, PlayerCombatSettings settings, Random rng)
    {
        var medkit = Se2DefinitionHelper.TryGetDef<ConsumableDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ConsumableMedikitSmall);
        if (medkit is not null)
        {
            var healAmount = (float)settings.MedkitHealAmount.Resolve(rng);
            var cooldownSec = (float)settings.MedkitCooldownSeconds.Resolve(rng);
            var durationSec = (float)settings.MedkitDurationSeconds.Resolve(rng);

            var origEffects = _snapshots.GetOriginalOrCurrent<ImmutableArray<StatEffect>>(medkit, nameof(ConsumableDefinition.Effects));
            var origCooldown = _snapshots.GetOriginalOrCurrent<TimeSpan>(medkit, nameof(ConsumableDefinition.Cooldown));
            var origAmount = origEffects.Length > 0 ? origEffects[0].Amount : 100f;
            var origDurSec = origEffects.Length > 0 ? (float)origEffects[0].Duration.TotalSeconds : 5f;

            if (Math.Abs(healAmount - origAmount) > 0.01f || Math.Abs(durationSec - origDurSec) > 0.05f)
            {
                var cloned = ImmutableArray.CreateBuilder<StatEffect>(origEffects.Length);
                foreach (var eff in origEffects)
                {
                    var effClone = BridgeReflectionHelpers.CloneViaMemberwise(eff);
                    effClone.Amount = healAmount;
                    effClone.Duration = TimeSpan.FromSeconds(Math.Max(0f, durationSec));
                    effClone.ApplicationInterval = durationSec > 0.05f
                        ? TimeSpan.FromSeconds(Math.Clamp(durationSec / 10.0, 0.05, 1.0))
                        : TimeSpan.Zero;
                    cloned.Add(effClone);
                }

                _snapshots.SnapshotAndSet(medkit, nameof(ConsumableDefinition.Effects), cloned.MoveToImmutable());
            }

            if (Math.Abs(cooldownSec - origCooldown.TotalSeconds) > 0.05f)
            {
                _snapshots.SnapshotAndSet(medkit, nameof(ConsumableDefinition.Cooldown), TimeSpan.FromSeconds(Math.Max(0.1f, cooldownSec)));
            }
        }

        var fuelTank = Se2DefinitionHelper.TryGetDef<ConsumableDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ConsumableJetpackFuelTank);
        if (fuelTank is not null)
        {
            var restoreAmount = (float)settings.JetpackFuelRestoreAmount.Resolve(rng);
            var origEffects = _snapshots.GetOriginalOrCurrent<ImmutableArray<StatEffect>>(fuelTank, nameof(ConsumableDefinition.Effects));
            var origAmount = origEffects.Length > 0 ? origEffects[0].Amount : 100f;

            if (Math.Abs(restoreAmount - origAmount) > 0.01f)
            {
                var cloned = ImmutableArray.CreateBuilder<StatEffect>(origEffects.Length);
                foreach (var eff in origEffects)
                {
                    var effClone = BridgeReflectionHelpers.CloneViaMemberwise(eff);
                    effClone.Amount = restoreAmount;
                    cloned.Add(effClone);
                }

                _snapshots.SnapshotAndSet(fuelTank, nameof(ConsumableDefinition.Effects), cloned.MoveToImmutable());
            }
        }
    }

    private void ApplySharedPlayerMovement(DefinitionManager dm, PlayerCombatSettings settings, Random rng)
    {
        var mult = Math.Clamp((float)settings.MoveSpeedMultiplier.Resolve(rng), 0.25f, 3.0f);
        AppliedSharedMoveSpeedScale = 1f;
        if (Math.Abs(mult - 1f) <= 0.005f) return;

        var moveDef = Se2DefinitionHelper.TryGetDef<CharacterMovementComponentDefinition>(dm, Se2DefinitionHelper.VanillaGuids.CharacterMovement);
        if (moveDef is null) return;

        var origWalk = _snapshots.GetOriginalOrCurrent<float>(moveDef, nameof(CharacterMovementComponentDefinition.WalkSpeedMultiplier));
        var origJog = _snapshots.GetOriginalOrCurrent<float>(moveDef, nameof(CharacterMovementComponentDefinition.JogSpeedMultiplier));
        var origCrouch = _snapshots.GetOriginalOrCurrent<float>(moveDef, nameof(CharacterMovementComponentDefinition.CrouchSpeedMultiplier));

        _snapshots.SnapshotAndSet(moveDef, nameof(CharacterMovementComponentDefinition.WalkSpeedMultiplier), origWalk * mult);
        _snapshots.SnapshotAndSet(moveDef, nameof(CharacterMovementComponentDefinition.JogSpeedMultiplier), origJog * mult);
        _snapshots.SnapshotAndSet(moveDef, nameof(CharacterMovementComponentDefinition.CrouchSpeedMultiplier), origCrouch * mult);
        AppliedSharedMoveSpeedScale = mult;
    }

    private void ApplySniperRifleOverrides(
        DefinitionManager dm,
        SniperRifleSettings sniper,
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng,
        List<string> warnings)
    {
        _activeSniperSettings = sniper;
        if (!sniper.Enabled)
        {
            RestorePlayerSniperTools();
            return;
        }

        var proj = Se2DefinitionHelper.TryGetDef<ProjectileDefinition>(dm, Se2DefinitionHelper.VanillaGuids.ProjectileRifle);
        var gun = Se2DefinitionHelper.TryGetDef<GunToolDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleGunTool);
        var adsCam = Se2DefinitionHelper.TryGetDef<GunToolCameraADSDefinition>(dm, Se2DefinitionHelper.VanillaGuids.GunCameraAds);
        var hud = Se2DefinitionHelper.TryGetDef<CharacterSocialIndicatorComponentDefinition>(dm, Se2DefinitionHelper.VanillaGuids.SocialIndicator);

        if (proj is null || gun is null)
        {
            warnings.Add("Missing ProjectileRifle or Rifle_GunToolDefinition while applying Sniper Rifle overrides.");
            return;
        }

        var rangeMeters = Math.Clamp((float)sniper.RangeMeters.Resolve(rng), 40f, 1500f);
        var adsDev = Math.Clamp((float)sniper.AdsDeviationRadians.Resolve(rng), 0.0001f, 0.25f);
        var minDev = Math.Clamp((float)sniper.MinDeviationRadians.Resolve(rng), 0.0001f, 0.25f);
        var rpm = Math.Clamp((float)sniper.RoundsPerMinute.Resolve(rng), 30f, 2000f);
        var zoom = Math.Clamp((float)sniper.ScopeZoomMultiplier.Resolve(rng), 1.0f, 12.0f);

        var origMinDev = Math.Max(0.0005f, _snapshots.GetOriginalOrCurrent<float>(gun, nameof(GunToolDefinition.MinAngleDeviation)));
        var origMaxDev = Math.Max(0.0005f, _snapshots.GetOriginalOrCurrent<float>(gun, nameof(ProjectileWeaponBaseDefinition.MaxAngleDeviation)));
        var scaledMaxDev = Math.Clamp(origMaxDev * (minDev / origMinDev), 0.0001f, 0.25f);

        _resolvedSniperAdsDev = adsDev;
        _resolvedSniperMinDev = minDev;
        _resolvedSniperMaxDev = scaledMaxDev;
        _resolvedSniperRpm = rpm;

        // Mutate shared ProjectileRifle.Range, ADS deviation, HUD distance, and player ADS camera zoom,
        // WITHOUT replacing GunToolComponent._definition (which must stay registered in ToolsConfiguration.GunItems)!
        _snapshots.SnapshotAndSet(proj, nameof(ProjectileDefinition.Range), rangeMeters);
        _snapshots.SnapshotAndSet(gun, nameof(GunToolDefinition.MaxADSAngleDeviation), adsDev);

        if (hud is not null && sniper.MatchHudHealthBarDistanceToRange)
        {
            var origHud = _snapshots.GetOriginalOrCurrent<float>(hud, nameof(CharacterSocialIndicatorComponentDefinition.MaxDisplayDistance));
            _snapshots.SnapshotAndSet(hud, nameof(CharacterSocialIndicatorComponentDefinition.MaxDisplayDistance), Math.Max(origHud, rangeMeters));
        }

        if (adsCam is not null)
        {
            var origZoom = _snapshots.GetOriginalOrCurrent<float>(adsCam, nameof(GunToolCameraADSDefinition.FieldOfViewMultiplier));
            var origSens = _snapshots.GetOriginalOrCurrent<float>(adsCam, nameof(GunToolCameraADSDefinition.ADSSensitivityMultiplier));
            var baseZoom = origZoom > 0.1f ? origZoom : 1.5f;
            var baseSens = origSens > 0.01f ? origSens : 0.5f;

            _snapshots.SnapshotAndSet(adsCam, nameof(GunToolCameraADSDefinition.FieldOfViewMultiplier), zoom);
            if (sniper.ScaleAdsSensitivityWithZoom)
            {
                var scaledSens = Math.Clamp(baseSens * (baseZoom / zoom), 0.05f, 2.0f);
                _snapshots.SnapshotAndSet(adsCam, nameof(GunToolCameraADSDefinition.ADSSensitivityMultiplier), scaledSens);
            }
        }

        if (serverSession is not null)
        {
            MaintainPlayerEquippedSniperRifle(serverSession, player);
        }
    }

    private void ApplyCameraObserverRadius(DefinitionManager dm, CombatDirectorProfile profile)
    {
        var sniperMax = profile.SniperRifle.Enabled
            ? (float)Math.Max(profile.SniperRifle.RangeMeters.Value, profile.SniperRifle.RangeMeters.Max)
            : 60f;
        var npcSightMax = (float)Math.Max(profile.Npc.SightRangeMeters.Value, profile.Npc.SightRangeMeters.Max);
        var desiredObserverRadius = Math.Max(sniperMax, npcSightMax) + 75f;
        if (desiredObserverRadius <= 205f)
        {
            return;
        }

        if (Se2DefinitionHelper.TryGetDef<ObserverComponentDefinition>(dm, Se2DefinitionHelper.VanillaGuids.CameraObserverDef) is { } camObs)
        {
            _snapshots.SnapshotAndSet(
                camObs,
                nameof(ObserverComponentDefinition.InfluenceRadius),
                Math.Clamp(desiredObserverRadius, 200f, 600f));
        }
    }

    private void MaintainPlayerEquippedSniperRifle(Session serverSession, Se2WorldContextScanner.PlayerContextInfo player)
    {
        var dm = Singleton<DefinitionManager>.Instance;
        var sharedRifleDef = Se2DefinitionHelper.TryGetDef<GunToolDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleGunTool);
        if (sharedRifleDef is null) return;

        var playerEntity = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, player.PlayerPosition)
                           ?? player.CharacterEntity;
        if (!Se2DefinitionHelper.IsEntityActive(playerEntity)) return;

        var tools = Se2DefinitionHelper.FindComponentOnEntity<ToolsComponent>(playerEntity!);
        var toolEntity = tools?.CurrentTool;
        if (!Se2DefinitionHelper.IsEntityActive(toolEntity)) return;

        var gunComp = Se2DefinitionHelper.FindComponentOnEntity<GunToolComponent>(toolEntity!);
        if (gunComp is null) return;

        // IMPORTANT: Never overwrite GunToolComponent._definition with a MemberwiseClone — GunToolComponent.OnBeforeRemovedFromScene
        // indexes ToolsConfiguration.GunItems[_definition] by reference equality on tool switch/holster.
        var curDef = GunDefinitionField?.GetValue(gunComp) as GunToolDefinition;
        if (curDef is null || !ReferenceEquals(curDef, sharedRifleDef))
        {
            return; // Not a standard Rifle (e.g. Pistol, RocketLauncher, Grinder, Welder).
        }

        if (!toolEntity!.Data.TryGet<ProjectileWeaponBaseComponent.ProjectileWeaponData>(out var weaponData))
        {
            return;
        }

        if (!_playerSniperToolOriginalData.ContainsKey(toolEntity))
        {
            _playerSniperToolOriginalData[toolEntity] = (
                weaponData.MinSpreadAngle,
                weaponData.MaxSpreadAngle,
                weaponData.CooldownTime);
        }

        var cooldown = TimeSpan.FromSeconds(60.0 / Math.Max(30f, _resolvedSniperRpm));
        var targetMin = gunComp.IsAimingDownSights
            ? Math.Min(_resolvedSniperMinDev, _resolvedSniperAdsDev)
            : _resolvedSniperMinDev;
        var targetMax = gunComp.IsAimingDownSights
            ? _resolvedSniperAdsDev
            : _resolvedSniperMaxDev;

        if (Math.Abs(weaponData.MinSpreadAngle - targetMin) > 0.0001f ||
            Math.Abs(weaponData.MaxSpreadAngle - targetMax) > 0.0001f ||
            weaponData.CooldownTime != cooldown)
        {
            weaponData.MinSpreadAngle = targetMin;
            weaponData.MaxSpreadAngle = targetMax;
            weaponData.CooldownTime = cooldown;
            toolEntity.Data.Set(weaponData);
        }
    }

    private void RestorePlayerSniperTools()
    {
        if (_playerSniperToolOriginalData.Count == 0) return;

        foreach (var (toolEntity, origData) in _playerSniperToolOriginalData)
        {
            try
            {
                if (!Se2DefinitionHelper.IsEntityActive(toolEntity)) continue;
                if (toolEntity.Data.TryGet<ProjectileWeaponBaseComponent.ProjectileWeaponData>(out var weaponData))
                {
                    weaponData.MinSpreadAngle = origData.MinSpread;
                    weaponData.MaxSpreadAngle = origData.MaxSpread;
                    weaponData.CooldownTime = origData.Cooldown;
                    toolEntity.Data.Set(weaponData);
                }
            }
            catch
            {
            }
        }

        _playerSniperToolOriginalData.Clear();
    }

    private void RestorePlayerSniperToolsAndStats(Session? explicitServerSession)
    {
        RestorePlayerSniperTools();
        var server = explicitServerSession ?? Se2WorldContextScanner.TryGetActiveServerSession(Se2WorldContextScanner.TryResolveGameCoreScene());
        var dm = Singleton<DefinitionManager>.Instance;
        var gun = Se2DefinitionHelper.TryGetDef<GunToolDefinition>(dm, Se2DefinitionHelper.VanillaGuids.RifleGunTool);
        if (gun is not null)
        {
            SyncLiveRiflesInSession(server, gun);
        }

        if (server is not null && !server.IsUnloading && dm is not null)
        {
            ClampLivePlayerStatsToDefinitions(server, dm);
        }
    }

    private static void ClampLivePlayerStatsToDefinitions(Session serverSession, DefinitionManager dm)
    {
        try
        {
            var playerChar = Se2DefinitionHelper.FindServerPlayerCharacter(serverSession, clientPlayerPosition: null);
            var playerStats = playerChar is not null
                ? Se2DefinitionHelper.FindComponentOnEntity<StatCollectionComponent>(playerChar)
                : null;
            if (playerStats is null)
            {
                return;
            }

            Guid[] statGuids =
            [
                Se2DefinitionHelper.VanillaGuids.PlayerHealthStat,
                Se2DefinitionHelper.VanillaGuids.HydrogenStat,
                Se2DefinitionHelper.VanillaGuids.OxygenStat,
                Se2DefinitionHelper.VanillaGuids.EnergyStat
            ];
            foreach (var guid in statGuids)
            {
                if (Se2DefinitionHelper.TryGetDef<StatDefinition>(dm, guid) is { } statDef &&
                    playerStats.TryGetStat(statDef) is { } statData &&
                    statData.Value > statDef.MaxValue + 0.01f)
                {
                    playerStats.TrySetValue(statDef, statDef.MaxValue, ignoreCreative: true);
                }
            }
        }
        catch
        {
        }
    }

    private static void SyncLiveRiflesInSession(Session? serverSession, GunToolDefinition rifleDef)
    {
        if (serverSession is null) return;
        foreach (var gunComp in Se2WorldContextScanner.FindAllComponents<GunToolComponent>(serverSession))
        {
            if (GunDefinitionField?.GetValue(gunComp) is not GunToolDefinition def || !ReferenceEquals(def, rifleDef))
            {
                continue;
            }

            var entity = gunComp.Entity;
            if (!Se2DefinitionHelper.IsEntityActive(entity)) continue;

            if (entity!.Data.TryGet<ProjectileWeaponBaseComponent.ProjectileWeaponData>(out var weaponData))
            {
                weaponData.MinSpreadAngle = rifleDef.MinAngleDeviation;
                weaponData.MaxSpreadAngle = rifleDef.MaxAngleDeviation;
                weaponData.CooldownTime = rifleDef.CooldownTime;
                entity.Data.Set(weaponData);
            }
        }
    }
}
