namespace SE2CombatDirectorBridge;

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.Game2.Client.GameSystems.Weather;
using Keen.Game2.Client.WorldObjects.Weather;
using Keen.Game2.Simulation.GameSystems.Definitions;
using Keen.Game2.Simulation.GameSystems.GameTimes;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Wind;
using Keen.Game2.Simulation.GameSystems.Weather;
using Keen.VRage.AI.Perception;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Client.Effects.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Implements Section 3.5 tactical smoke particle clouds (with 3D segment-vs-sphere NPC sight occlusion),
/// paratrooper arrival flares, flashbang spark visuals, and planet-biome-accurate <see cref="PlanetWeatherComponent"/>
/// storm spawning, fog thickness scaling, and weather NPC sight reduction.
/// </summary>
internal sealed class SmokeAndWeatherDirector
{
    private static readonly FieldInfo? WeatherLatticeField =
        typeof(PlanetWeatherServerComponent).GetField("_lattice", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? WeatherDefaultProbField =
        typeof(PlanetWeatherServerComponent).GetField("_defaultWeatherProbability", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? WeatherBiomeProbField =
        typeof(PlanetWeatherServerComponent).GetField("_weatherProbabilityPerBiome", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? WeatherPostProcessorField =
        typeof(PlanetWeatherServerComponent).GetField("_weatherEventsPostProcessor", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly MethodInfo? TrySpawnWeatherMethod =
        typeof(PlanetWeatherServerComponent).GetMethod("TrySpawnWeatherEvent", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? SpawnPointLocalPosField =
        typeof(PlanetWeatherServerComponent).GetNestedType("WeatherSpawnPoint", BindingFlags.NonPublic)
            ?.GetField("LocalPosition", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

    private readonly VanillaDefinitionSnapshotStore _snapshots;
    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly Func<Action, TimeSpan, bool>? _tryEnqueueDelayed;

    private readonly List<TrackedSmokeCloud> _activeSmokeClouds = new();
    private readonly List<TrackedEffect> _activeAuxiliaryEffects = new();
    private readonly List<ParticleEffectHandle> _activeMeltdownAftermathEffects = new();
    private readonly List<ParticleEffectHandle> _dyingHandles = new();
    private readonly HashSet<Entity> _smokeOccludedNpcs = new();

    private SmokeAndWeatherSettings _settings = new();
    private DateTime _lastNpcSmokeUtc = DateTime.MinValue;
    private DateTime? _weatherExpiresAtUtc;
    private WeatherDirectiveMode _activeWeatherMode = WeatherDirectiveMode.Off;
    private bool _pendingWeatherApplyInWorld;
    private bool _isMeltdownFalloutStormActive;
    private int _falloutStormGeneration;

    public SmokeAndWeatherDirector(
        VanillaDefinitionSnapshotStore snapshots,
        NpcDefinitionPatcher npcPatcher,
        Func<Action, TimeSpan, bool>? tryEnqueueDelayed = null)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
        _tryEnqueueDelayed = tryEnqueueDelayed;
    }

    public int ActiveSmokeCount => _activeSmokeClouds.Count;

    public WeatherDirectiveMode ActiveWeatherMode => _activeWeatherMode;

    public bool IsMeltdownFalloutStormActive => _isMeltdownFalloutStormActive;

    public void Apply(
        SmokeAndWeatherSettings settings,
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;

        ApplyFogMultiplierDefinitions(settings, rng);

        if (settings.WeatherMode == WeatherDirectiveMode.Off)
        {
            ClearWeather(serverSession);
            _pendingWeatherApplyInWorld = false;
            return;
        }

        if (settings.StormRollsInWithWave)
        {
            // WaveDirector drives storm initiation when waves arrive; clear any stale storm if mode switched.
            _pendingWeatherApplyInWorld = false;
            return;
        }

        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            _pendingWeatherApplyInWorld = true;
            return;
        }

        if (_activeWeatherMode != settings.WeatherMode || !_weatherExpiresAtUtc.HasValue)
        {
            TrySpawnWeatherInternal(settings.WeatherMode, serverSession, player, rng);
        }
        else
        {
            UpdateWeatherSightScale(serverSession, rng);
        }

        _pendingWeatherApplyInWorld = false;
    }

    public void ProcessRuntimeTick(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        PruneExpiredEffects();

        if (serverSession is null || serverSession.IsUnloading)
        {
            _pendingWeatherApplyInWorld = _settings.WeatherMode != WeatherDirectiveMode.Off && !_settings.StormRollsInWithWave;
            return;
        }

        if (_pendingWeatherApplyInWorld && _settings.WeatherMode != WeatherDirectiveMode.Off && !_settings.StormRollsInWithWave &&
            player.PlayerPosition.HasValue)
        {
            TrySpawnWeatherInternal(_settings.WeatherMode, serverSession, player, rng);
            _pendingWeatherApplyInWorld = false;
        }

        if (_weatherExpiresAtUtc.HasValue && DateTime.UtcNow >= _weatherExpiresAtUtc.Value)
        {
            ClearWeather(serverSession);
        }

        if (_settings.EnableNpcSmoke && player.PlayerPosition.HasValue)
        {
            TryDeployNpcTacticalSmoke(serverSession, clientSession, player, rng);
        }

        UpdateSmokeSightOcclusion(serverSession, player);
    }

    public void SpawnSmokeForWaveArrival(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Vector3D targetAnchor,
        Vector3D waveOriginSample,
        Random rng)
    {
        if (!_settings.SmokeOnWaveArrival || clientSession is null) return;

        var dir = waveOriginSample - targetAnchor;
        var dist = dir.Length();
        var smokePos = dist > 5.0
            ? targetAnchor + (dir * (Math.Min(35.0, dist * 0.35) / dist))
            : targetAnchor + new Vector3D(6.0, 0.0, 6.0);

        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, smokePos, player);
        if (Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, smokePos, targetAnchor, localUp, 120.0, out var snapped))
        {
            smokePos = snapped;
        }

        var wt = Se2DefinitionHelper.CreateOrientedTransform(smokePos + localUp * 0.4, targetAnchor, localUp);
        var duration = Math.Clamp(_settings.SmokeDurationSeconds.Resolve(rng), 3.0, 120.0);
        var radius = Math.Clamp(_settings.SmokeRadiusMeters.Resolve(rng), 1.5, 40.0);
        var scale = Math.Clamp((float)_settings.SmokeParticleScale.Resolve(rng), 0.5f, 10.0f);

        SpawnSmokeCloud(clientSession, wt.Position, wt.Orientation, duration, radius, scale, "CD_WaveSmoke");
    }

    public void TriggerStormForWave(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (!_settings.StormRollsInWithWave || serverSession is null || !player.PlayerPosition.HasValue)
        {
            return;
        }

        var mode = _settings.WeatherMode == WeatherDirectiveMode.Off
            ? WeatherDirectiveMode.Rain
            : _settings.WeatherMode;
        TrySpawnWeatherInternal(mode, serverSession, player, rng);
    }

    /// <summary>
    /// Spawns a bounded temporary weather + fog showcase window (e.g. for a single 2-minute War Demo wave)
    /// that automatically expires and restores clear-sky fog definitions when <see cref="ClearWeather"/> runs.
    /// </summary>
    public bool TriggerTemporaryWeatherShowcase(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        double durationSeconds,
        float fogMultiplier,
        Random rng)
    {
        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return false;
        }

        var clampedMinutes = Math.Clamp(durationSeconds / 60.0, 0.25, 10.0);
        var clampedFog = Math.Clamp(fogMultiplier, 0.5f, 3.0f);
        var savedSettings = _settings;
        try
        {
            _settings = _settings with
            {
                WeatherMode = WeatherDirectiveMode.Random,
                WeatherDurationMinutes = StatSetting.Fixed(clampedMinutes),
                FogDensityMultiplier = StatSetting.Fixed(clampedFog)
            };
            return TrySpawnWeatherInternal(WeatherDirectiveMode.Random, serverSession, player, rng);
        }
        finally
        {
            _settings = savedSettings;
        }
    }

    public bool SpawnSmokeCloud(
        Session? clientSession,
        Vector3D worldPos,
        Quaternion orientation,
        double durationSeconds,
        double radiusMeters,
        float particleScale,
        string debugTag)
    {
        var handle = SpawnParticleInternal(
            clientSession,
            Se2DefinitionHelper.VanillaGuids.SmokeMediumV3Particle,
            worldPos,
            orientation,
            particleScale,
            debugTag);
        if (handle is null) return false;

        var clampedScale = Math.Clamp(particleScale, 0.25f, 12.0f);
        _activeSmokeClouds.Add(new TrackedSmokeCloud(
            handle,
            worldPos,
            Math.Clamp(radiusMeters, 1.0, 40.0),
            clampedScale,
            DateTime.UtcNow.AddSeconds(Math.Clamp(durationSeconds, 1.0, 120.0))));
        return true;
    }

    public void SpawnArrivalSmokeAndFlare(
        Session? clientSession,
        Vector3D groundPosition,
        Quaternion orientation,
        double durationSeconds = 12.0,
        float smokeScale = 2.0f)
    {
        SpawnSmokeCloud(
            clientSession,
            groundPosition,
            orientation,
            durationSeconds: Math.Clamp(durationSeconds, 4.0, 30.0),
            radiusMeters: Math.Max(4.0, _settings.SmokeRadiusMeters.RepresentativeValue),
            particleScale: smokeScale,
            debugTag: "CD_ParatrooperSmoke");

        var flareHandle = SpawnParticleInternal(
            clientSession,
            Se2DefinitionHelper.VanillaGuids.FireMediumV3Particle,
            groundPosition,
            orientation,
            scale: 1.1f,
            debugTag: "CD_ParatrooperFlare");
        if (flareHandle is not null)
        {
            _activeAuxiliaryEffects.Add(new TrackedEffect(flareHandle, DateTime.UtcNow.AddSeconds(7.5)));
        }
    }

    public (ParticleEffectHandle? FireHandle, ParticleEffectHandle? SmokeHandle) SpawnSingleBurnSupplyBeacon(
        Session? clientSession,
        Vector3D signalPosition,
        Quaternion orientation,
        double burnDurationSeconds,
        float smokeScale = 1.75f)
    {
        var clampedSeconds = Math.Clamp(burnDurationSeconds, 10.0, 600.0);
        var expiresAt = DateTime.UtcNow.AddSeconds(clampedSeconds);

        var fireHandle = SpawnParticleInternal(
            clientSession,
            Se2DefinitionHelper.VanillaGuids.FireMediumV3Particle,
            signalPosition,
            orientation,
            scale: 1.1f,
            debugTag: "CD_SupplyDropFire");
        if (fireHandle is not null)
        {
            _activeAuxiliaryEffects.Add(new TrackedEffect(fireHandle, expiresAt));
        }

        var smokeHandle = SpawnParticleInternal(
            clientSession,
            Se2DefinitionHelper.VanillaGuids.SmokeMediumV3Particle,
            signalPosition,
            orientation,
            scale: smokeScale,
            debugTag: "CD_SupplyDropSmoke");
        if (smokeHandle is not null)
        {
            _activeAuxiliaryEffects.Add(new TrackedEffect(smokeHandle, expiresAt));
        }

        return (fireHandle, smokeHandle);
    }

    public void ExtinguishSupplyBeacon(ParticleEffectHandle? fireHandle, ParticleEffectHandle? smokeHandle, bool killParticlesImmediately = false)
    {
        for (var i = _activeAuxiliaryEffects.Count - 1; i >= 0; i--)
        {
            var h = _activeAuxiliaryEffects[i].Handle;
            if (ReferenceEquals(h, fireHandle) || ReferenceEquals(h, smokeHandle))
            {
                _activeAuxiliaryEffects.RemoveAt(i);
            }
        }

        if (fireHandle is not null)
        {
            if (killParticlesImmediately) DisposeEffectNow(fireHandle);
            else StopAndDisposeGracefully(fireHandle);
        }

        if (smokeHandle is not null)
        {
            if (killParticlesImmediately) DisposeEffectNow(smokeHandle);
            else StopAndDisposeGracefully(smokeHandle);
        }
    }

    public void SpawnFlashBurst(Session? clientSession, Vector3D position, Quaternion orientation)
    {
        var handle = SpawnParticleInternal(
            clientSession,
            Se2DefinitionHelper.VanillaGuids.ConstructionSparkParticle,
            position,
            orientation,
            scale: 3.0f,
            debugTag: "CD_FlashbangBurst");
        if (handle is not null)
        {
            _activeAuxiliaryEffects.Add(new TrackedEffect(handle, DateTime.UtcNow.AddSeconds(1.5)));
        }
    }

    /// <summary>
    /// Spawns a zero-damage tactical explosion visual burst (fireball + surface/space shrapnel flash + directional camera shake)
    /// directly via <see cref="ParticleEffectsSessionComponent"/> without invoking <c>ExplosionEffectsSessionComponent.PlayExplosionSound</c>
    /// (avoiding Keen's <c>MarkDisposeOnStop</c> pool-poisoning and <c>ExpMetalMetal</c> active-count leak).
    /// </summary>
    public bool SpawnTacticalExplosionBurst(
        Session? clientSession,
        Vector3D worldPos,
        Quaternion orientation,
        bool snappedToSurface,
        Vector3D? listenerPos = null)
    {
        if (clientSession is null || clientSession.IsUnloading)
        {
            return false;
        }

        var spawnedAny = false;
        var fireballHandle = SpawnParticleInternal(
            clientSession,
            Se2DefinitionHelper.VanillaGuids.ExplosionGenericParticle,
            worldPos,
            orientation,
            scale: 1.45f,
            debugTag: "CD_TacticalExplosionFireball",
            useExtendedLightRadius: true)
            ?? SpawnParticleInternal(
                clientSession,
                Se2DefinitionHelper.VanillaGuids.MassiveExplosionParticle,
                worldPos,
                orientation,
                scale: 0.95f,
                debugTag: "CD_TacticalExplosionFireballFallback",
                useExtendedLightRadius: true);
        if (fireballHandle is not null)
        {
            _activeAuxiliaryEffects.Add(new TrackedEffect(fireballHandle, DateTime.UtcNow.AddSeconds(3.5)));
            spawnedAny = true;
        }

        var secondaryGuid = snappedToSurface
            ? Se2DefinitionHelper.VanillaGuids.ExplosionVoxelV3Particle
            : Se2DefinitionHelper.VanillaGuids.FragExplosionParticle;
        var secondaryHandle = SpawnParticleInternal(
            clientSession,
            secondaryGuid,
            worldPos,
            orientation,
            scale: snappedToSurface ? 1.15f : 1.45f,
            debugTag: snappedToSurface ? "CD_TacticalExplosionDust" : "CD_TacticalExplosionSpaceFlak",
            useExtendedLightRadius: !snappedToSurface);
        if (secondaryHandle is not null)
        {
            _activeAuxiliaryEffects.Add(new TrackedEffect(secondaryHandle, DateTime.UtcNow.AddSeconds(3.0)));
            spawnedAny = true;
        }

        var sparkHandle = SpawnParticleInternal(
            clientSession,
            Se2DefinitionHelper.VanillaGuids.ConstructionSparkParticle,
            worldPos,
            orientation,
            scale: 2.8f,
            debugTag: "CD_TacticalExplosionSparks");
        if (sparkHandle is not null)
        {
            _activeAuxiliaryEffects.Add(new TrackedEffect(sparkHandle, DateTime.UtcNow.AddSeconds(1.5)));
            spawnedAny = true;
        }

        if (listenerPos.HasValue)
        {
            var dist = Se2DefinitionHelper.DistanceBetween(listenerPos.Value, worldPos);
            if (dist <= 34.0)
            {
                var shakePower = Math.Clamp((float)(0.85 * (1.0 - (dist / 36.0))), 0.14f, 0.85f);
                TriggerDirectionalExplosionCameraShake(clientSession, worldPos, shakePower);
            }
        }

        return spawnedAny;
    }

    /// <summary>
    /// Spawns a scaled, non-distance-culled SE2 explosion fireball / terrain blast-wave particle burst
    /// (<c>MassiveExplosion_ParticleEffect</c> or <c>ExplosionVoxel_V3_ParticleEffect</c>) with optional extended lighting.
    /// </summary>
    public void SpawnScaledExplosionBurst(
        Session? clientSession,
        Vector3D worldPos,
        Quaternion orientation,
        float scale,
        bool massiveFireball = true,
        double lifetimeSeconds = 6.5)
    {
        var effectGuid = massiveFireball
            ? Se2DefinitionHelper.VanillaGuids.MassiveExplosionParticle
            : Se2DefinitionHelper.VanillaGuids.ExplosionVoxelV3Particle;
        SpawnMeltdownParticle(
            clientSession,
            effectGuid,
            worldPos,
            orientation,
            scale: Math.Clamp(scale, 0.5f, 22.0f),
            lifetimeSeconds: lifetimeSeconds,
            debugTag: massiveFireball ? "CD_MeltdownMassiveFireball" : "CD_MeltdownShockwaveRing",
            useExtendedLightRadius: massiveFireball,
            trackUntilAllClear: false);
    }

    /// <summary>
    /// Spawns a high-scale, non-distance-culled particle for the Meltdown 360° Thermal Firewall or
    /// Towering Mushroom Cloud (supporting scale up to 24x, upward velocity boost, ash-grey tinting,
    /// and automatic graceful dissipation when Sector All Clear is announced).
    /// </summary>
    public ParticleEffectHandle? SpawnMeltdownParticle(
        Session? clientSession,
        Guid effectGuid,
        Vector3D worldPos,
        Quaternion orientation,
        float scale,
        double lifetimeSeconds,
        string debugTag,
        bool useExtendedLightRadius = false,
        float velocityMultiplier = 1.0f,
        ColorSRGB? colorTint = null,
        bool trackUntilAllClear = false)
    {
        ApplyMeltdownLongRangeParticleVisibility();
        var handle = SpawnParticleInternal(
            clientSession,
            effectGuid,
            worldPos,
            orientation,
            scale: Math.Clamp(scale, 0.5f, 24.0f),
            debugTag: debugTag,
            useExtendedLightRadius: useExtendedLightRadius,
            maxScaleClamp: 24.0f,
            velocityMultiplier: velocityMultiplier,
            colorOverride: colorTint);
        if (handle is not null)
        {
            var clampedLife = Math.Clamp(lifetimeSeconds, 1.5, 95.0);
            _activeAuxiliaryEffects.Add(new TrackedEffect(handle, DateTime.UtcNow.AddSeconds(clampedLife)));
            if (trackUntilAllClear)
            {
                _activeMeltdownAftermathEffects.Add(handle);
            }
        }

        return handle;
    }

    /// <summary>
    /// Ends an active Meltdown Fallout Windstorm and gracefully extinguishes any lingering Firewall
    /// and Mushroom Cloud looping emitters (invoked automatically on Sector All Clear, Abort Evacuation, or Reset).
    /// </summary>
    public void EndMeltdownFalloutAndAftermath(Session? serverSession, bool immediateKillParticles = false)
    {
        if (_isMeltdownFalloutStormActive)
        {
            ClearWeather(serverSession);
        }
        else
        {
            RestoreMeltdownFalloutStormOverrides();
        }

        if (_activeMeltdownAftermathEffects.Count > 0)
        {
            for (var i = 0; i < _activeMeltdownAftermathEffects.Count; i++)
            {
                var h = _activeMeltdownAftermathEffects[i];
                if (immediateKillParticles)
                {
                    DisposeEffectNow(h);
                }
                else
                {
                    StopAndDisposeGracefully(h);
                }
            }

            _activeMeltdownAftermathEffects.Clear();
        }

        RestoreMeltdownLongRangeParticleVisibility();
    }

    /// <summary>
    /// Spawns a Category-5 Ground-Zero Fallout Windstorm (<c>SandStormWeatherEvent</c>) right at <paramref name="groundZeroPos"/>
    /// with 3.4x hurricane wind speed, violent grass-whipping &amp; camera buffeting, rapid 1.2 s transition, and expands its
    /// <see cref="WeatherEventComponent.BoundingSphere"/> outward at speed-of-sound (~300 m/s) to <paramref name="targetRadiusMeters"/>.
    /// Delivers a shockfront camera shake punch as the wavefront crosses the player, and stops cleanly on Sector All Clear.
    /// </summary>
    public bool TriggerMeltdownFalloutStorm(
        Session? serverSession,
        Vector3D groundZeroPos,
        double targetRadiusMeters,
        double initialRadiusMeters = 45.0,
        double durationSeconds = 90.0,
        Random? rng = null)
    {
        if (serverSession is null || serverSession.IsUnloading)
        {
            return false;
        }

        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null)
        {
            return false;
        }

        var weathers = Se2WorldContextScanner.FindAllComponents<PlanetWeatherComponent>(serverSession);
        if (weathers.Count == 0)
        {
            return false;
        }

        var targetWeather = FindClosestPlanetWeather(weathers, groundZeroPos);
        var clampedRadius = (float)Math.Clamp(targetRadiusMeters, 300.0, 5000.0);
        var clampedInitial = Math.Clamp(initialRadiusMeters, 30.0, clampedRadius);
        var clampedDuration = Math.Clamp(durationSeconds, 20.0, 300.0);
        var random = rng ?? Random.Shared;

        var eventDef = Se2DefinitionHelper.TryGetDef<WeatherEventDefinition>(dm, Se2DefinitionHelper.VanillaGuids.SandStormWeatherEventDef);
        if (eventDef is not null)
        {
            var durSpan = TimeSpan.FromSeconds(clampedDuration);
            var transitionSpan = TimeSpan.FromSeconds(1.2);
            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.DurationMin), durSpan);
            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.DurationMax), durSpan);
            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.TransitionMin), transitionSpan);
            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.TransitionMax), transitionSpan);
            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.RadiusMin), clampedRadius);
            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.RadiusMax), clampedRadius);
        }

        ApplyMeltdownFalloutStormOverrides(dm);
        ApplyFogMultiplierDefinitions(
            _settings with
            {
                WeatherMode = WeatherDirectiveMode.Sandstorm,
                FogDensityMultiplier = StatSetting.Fixed(2.2)
            },
            random);

        _falloutStormGeneration++;
        var capturedGen = _falloutStormGeneration;
        _isMeltdownFalloutStormActive = true;
        _activeWeatherMode = WeatherDirectiveMode.Sandstorm;
        _weatherExpiresAtUtc = DateTime.UtcNow.AddSeconds(clampedDuration);
        UpdateWeatherSightScale(serverSession, random);

        var initialTransition = TimeSpan.FromSeconds(1.2);
        var initialDuration = TimeSpan.FromSeconds(clampedDuration);
        var prefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, Se2DefinitionHelper.VanillaGuids.SandStormWeatherEventServer);

        static void ApplyWeatherBounds(Session? session, Vector3D center, double radius, TimeSpan? transition = null, TimeSpan? duration = null)
        {
            if (session is null || session.IsUnloading)
            {
                return;
            }

            WeatherEventComponent? closest = null;
            var bestDist = double.PositiveInfinity;
            foreach (var ev in Se2WorldContextScanner.FindAllComponents<WeatherEventComponent>(session))
            {
                var d = Se2DefinitionHelper.DistanceBetween(ev.BoundingSphere.Center, center);
                if (d < bestDist && d <= 500.0)
                {
                    bestDist = d;
                    closest = ev;
                }
            }

            if (closest is null)
            {
                return;
            }

            try
            {
                BridgeReflectionHelpers.SetMemberValue(closest, nameof(WeatherEventComponent.BoundingSphere), new BoundingSphereD(center, radius));
                if (transition.HasValue)
                {
                    BridgeReflectionHelpers.SetMemberValue(closest, nameof(WeatherEventComponent.Transition), transition.Value);
                }

                if (duration.HasValue)
                {
                    BridgeReflectionHelpers.SetMemberValue(closest, nameof(WeatherEventComponent.Duration), duration.Value);
                }
            }
            catch
            {
            }
        }

        void SpawnStormOnServerThread()
        {
            if (capturedGen != _falloutStormGeneration || serverSession.IsUnloading)
            {
                return;
            }

            try
            {
                targetWeather.OnClearAllWeatherEvents();
            }
            catch
            {
            }

            targetWeather.Enabled = true;
            var spawned = TrySpawnExactWeatherPrefab(targetWeather, prefab, groundZeroPos);
            if (!spawned)
            {
                var stringId = ResolveWeatherStringId(targetWeather, prefab, "SandStormWeatherEvent");
                targetWeather.OnSpawnWeatherEvent(stringId, groundZeroPos);
            }

            ApplyWeatherBounds(serverSession, groundZeroPos, clampedInitial, initialTransition, initialDuration);
        }

        var serverTimer = Se2WorldContextScanner.TryFindComponent<TimerSessionComponent>(serverSession);
        if (serverTimer is not null)
        {
            serverTimer.InvokeOnce(
                TimeSpan.Zero,
                SpawnStormOnServerThread,
                Keen.VRage.Core.Game.GameSystems.GameTimes.TimeSource.GameTime);
        }
        else
        {
            SpawnStormOnServerThread();
        }

        // Expand the spawned WeatherEventComponent's BoundingSphere outward from Ground Zero at ~300 m/s
        // on both server and client sessions so players at the Extraction Safe Zone see the flash first
        // and feel the howling blast windfront + shockfront camera punch hit seconds later.
        if (_tryEnqueueDelayed is not null)
        {
            const double expansionSpeedMps = 300.0;
            const double stepSeconds = 0.1;
            var currentRadius = clampedInitial;
            var shockfrontHitPlayer = false;
            var initialAppliedOnClient = false;

            void ExpandWavefrontStep()
            {
                if (capturedGen != _falloutStormGeneration || !_isMeltdownFalloutStormActive || serverSession.IsUnloading)
                {
                    return;
                }

                currentRadius = Math.Min(clampedRadius, currentRadius + (expansionSpeedMps * stepSeconds));
                var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
                var liveClient = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
                if (!initialAppliedOnClient && liveClient is not null)
                {
                    ApplyWeatherBounds(liveClient, groundZeroPos, currentRadius, initialTransition, initialDuration);
                    initialAppliedOnClient = true;
                }
                else
                {
                    ApplyWeatherBounds(liveClient, groundZeroPos, currentRadius);
                }

                ApplyWeatherBounds(serverSession, groundZeroPos, currentRadius);

                if (!shockfrontHitPlayer && liveClient is not null)
                {
                    var livePlayer = Se2WorldContextScanner.ResolvePlayerContext(coreScene, liveClient, serverSession);
                    if (livePlayer.PlayerPosition.HasValue &&
                        currentRadius >= Se2DefinitionHelper.DistanceBetween(livePlayer.PlayerPosition.Value, groundZeroPos))
                    {
                        shockfrontHitPlayer = true;
                        TriggerShockfrontCameraShake(liveClient, power: 14.5f);
                    }
                }

                if (currentRadius < clampedRadius - 1.0)
                {
                    _ = _tryEnqueueDelayed(ExpandWavefrontStep, TimeSpan.FromSeconds(stepSeconds));
                }
            }

            _ = _tryEnqueueDelayed(ExpandWavefrontStep, TimeSpan.FromSeconds(stepSeconds));
        }

        BridgeDiagnosticsLogger.Info(
            "SmokeAndWeather",
            $"Triggered Category-5 Meltdown Fallout Windstorm at Ground Zero ({groundZeroPos.X:0.0},{groundZeroPos.Y:0.0},{groundZeroPos.Z:0.0}), expanding {clampedInitial:0}m -> {clampedRadius:0}m (max {clampedDuration:0}s, stops on All Clear).");
        return true;
    }

    public int ClearWeather(Session? serverSession)
    {
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var server = serverSession ?? Se2WorldContextScanner.TryGetActiveServerSession(coreScene);
        var client = Se2WorldContextScanner.TryGetActiveClientSession(coreScene);
        var cleared = 0;
        var wasMeltdownStorm = _isMeltdownFalloutStormActive;
        _isMeltdownFalloutStormActive = false;
        _falloutStormGeneration++;

        // 1. Immediately collapse BoundingSphere on both client and server WeatherEventComponents out of camera range
        //    so CameraWeatherEffectsComponent.UpdateActiveWeatherEvent triggers OnWeatherEventExit (ResetWindSettings + StopAmbientSound)
        //    on the very next client frame — guaranteeing wind never stays stuck blowing sideways.
        CollapseActiveWeatherBoundsImmediate(client);
        CollapseActiveWeatherBoundsImmediate(server);

        // 2. Delete active weather entities on the In-Process Server Thread so IEntitySpawner.DeleteEntity
        //    never trips Session.RemoveEntityFromScene thread assertions or silently fails on UpdateQueue.
        if (server is { IsUnloading: false })
        {
            var weathers = Se2WorldContextScanner.FindAllComponents<PlanetWeatherComponent>(server);
            cleared = weathers.Count;

            void ClearOnServerThread()
            {
                if (server.IsUnloading) return;

                foreach (var weather in Se2WorldContextScanner.FindAllComponents<PlanetWeatherComponent>(server))
                {
                    try
                    {
                        weather.OnClearAllWeatherEvents();
                    }
                    catch
                    {
                    }
                }

                foreach (var ev in Se2WorldContextScanner.FindAllComponents<WeatherEventComponent>(server))
                {
                    try
                    {
                        Se2DefinitionHelper.SafeCloseServerEntity(server, ev.Entity);
                    }
                    catch
                    {
                    }
                }
            }

            var serverTimer = Se2WorldContextScanner.TryFindComponent<TimerSessionComponent>(server);
            if (serverTimer is not null)
            {
                serverTimer.InvokeOnce(
                    TimeSpan.Zero,
                    ClearOnServerThread,
                    Keen.VRage.Core.Game.GameSystems.GameTimes.TimeSource.GameTime);
            }
            else
            {
                ClearOnServerThread();
            }
        }

        _weatherExpiresAtUtc = null;
        _activeWeatherMode = WeatherDirectiveMode.Off;
        _pendingWeatherApplyInWorld = false;
        _npcPatcher.SetWeatherSightScale(1.0, server);
        RestoreMeltdownFalloutStormOverrides();
        RestoreOriginalFogModifiersIfClearBaseline(forceRestoreSandstorm: wasMeltdownStorm);
        RestoreWeatherEventDefinitionsToVanilla();
        return cleared;
    }

    private static void CollapseActiveWeatherBoundsImmediate(Session? session)
    {
        if (session is null || session.IsUnloading) return;
        var collapsedSphere = new BoundingSphereD(new Vector3D(0.0, -1_000_000_000.0, 0.0), 0.1);
        foreach (var ev in Se2WorldContextScanner.FindAllComponents<WeatherEventComponent>(session))
        {
            try
            {
                BridgeReflectionHelpers.SetMemberValue(ev, nameof(WeatherEventComponent.BoundingSphere), collapsedSphere);
                BridgeReflectionHelpers.SetMemberValue(ev, nameof(WeatherEventComponent.Duration), TimeSpan.Zero);
            }
            catch
            {
            }
        }
    }

    private static void TriggerShockfrontCameraShake(Session? clientSession, float power)
    {
        TriggerDirectionalExplosionCameraShake(clientSession, origin: null, power);
    }

    private static void TriggerDirectionalExplosionCameraShake(Session? clientSession, Vector3D? origin, float power)
    {
        if (clientSession is null || clientSession.IsUnloading) return;
        var dm = Singleton<DefinitionManager>.Instance;
        var shakeDef = Se2DefinitionHelper.TryGetDef<CameraShakeSettingsDefinition>(dm, Se2DefinitionHelper.VanillaGuids.WeatherCameraShakeSettingsDef);
        if (shakeDef is null) return;

        foreach (var shakeComp in Se2WorldContextScanner.FindAllComponents<CameraShakeComponent>(clientSession))
        {
            try
            {
                shakeComp.Shake(new CameraShakeArgs
                {
                    Settings = shakeDef,
                    Power = power,
                    Origin = origin
                });
            }
            catch
            {
            }
        }
    }

    private void ApplyMeltdownFalloutStormOverrides(DefinitionManager dm)
    {
        var windGenDef = Se2DefinitionHelper.TryGetDef<WindGeneratorDefinition>(dm, Se2DefinitionHelper.VanillaGuids.SandStormWindGeneratorDef);
        if (windGenDef is not null)
        {
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.BaseSpeed), 85.0f);
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.MinGustStrength), 2.2f);
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.MaxGustStrength), 3.8f);
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.MinGustInterval), 1.0f);
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.MaxGustInterval), 2.5f);
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.MinGustDuration), 1.6f);
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.MaxGustDuration), 3.6f);
        }

        var camFxDef = Se2DefinitionHelper.TryGetDef<CameraWeatherEffectsDefinition>(dm, Se2DefinitionHelper.VanillaGuids.SandStormCameraWeatherEffectsDef);
        if (camFxDef is not null)
        {
            _snapshots.SnapshotAndSet(camFxDef, nameof(CameraWeatherEffectsDefinition.ParticleSpawnCount), 75);
            _snapshots.SnapshotAndSet(
                camFxDef,
                nameof(CameraWeatherEffectsDefinition.WindSettingsOverride),
                (WindSettingsOverride?)new WindSettingsOverride
                {
                    StrengthMultiplier = 11.0f,
                    GrassBendingAmplitudeMultiplier = 7.5f,
                    ParticleWindAmplitudeMultiplier = 3.6f
                });

            var origShake = _snapshots.GetOriginalOrCurrent<WindShakeSettings?>(camFxDef, nameof(CameraWeatherEffectsDefinition.WindShake));
            var shakeSettings = origShake?.ShakeSettings
                                ?? Se2DefinitionHelper.TryGetDef<CameraShakeSettingsDefinition>(dm, Se2DefinitionHelper.VanillaGuids.WeatherCameraShakeSettingsDef);
            if (shakeSettings is not null)
            {
                _snapshots.SnapshotAndSet(
                    camFxDef,
                    nameof(CameraWeatherEffectsDefinition.WindShake),
                    (WindShakeSettings?)new WindShakeSettings
                    {
                        AmbientPower = 7.5f,
                        ReferenceWindSpeed = 16.0f,
                        GustPowerPerUnit = 28.0f,
                        ShakeSettings = shakeSettings
                    });
            }
        }
    }

    private void RestoreMeltdownFalloutStormOverrides()
    {
        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return;

        var windGenDef = Se2DefinitionHelper.TryGetDef<WindGeneratorDefinition>(dm, Se2DefinitionHelper.VanillaGuids.SandStormWindGeneratorDef);
        if (windGenDef is not null)
        {
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.BaseSpeed), _snapshots.GetOriginalOrCurrent<float>(windGenDef, nameof(WindGeneratorDefinition.BaseSpeed)));
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.MinGustStrength), _snapshots.GetOriginalOrCurrent<float>(windGenDef, nameof(WindGeneratorDefinition.MinGustStrength)));
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.MaxGustStrength), _snapshots.GetOriginalOrCurrent<float>(windGenDef, nameof(WindGeneratorDefinition.MaxGustStrength)));
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.MinGustInterval), _snapshots.GetOriginalOrCurrent<float>(windGenDef, nameof(WindGeneratorDefinition.MinGustInterval)));
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.MaxGustInterval), _snapshots.GetOriginalOrCurrent<float>(windGenDef, nameof(WindGeneratorDefinition.MaxGustInterval)));
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.MinGustDuration), _snapshots.GetOriginalOrCurrent<float>(windGenDef, nameof(WindGeneratorDefinition.MinGustDuration)));
            _snapshots.SnapshotAndSet(windGenDef, nameof(WindGeneratorDefinition.MaxGustDuration), _snapshots.GetOriginalOrCurrent<float>(windGenDef, nameof(WindGeneratorDefinition.MaxGustDuration)));
        }

        var camFxDef = Se2DefinitionHelper.TryGetDef<CameraWeatherEffectsDefinition>(dm, Se2DefinitionHelper.VanillaGuids.SandStormCameraWeatherEffectsDef);
        if (camFxDef is not null)
        {
            _snapshots.SnapshotAndSet(camFxDef, nameof(CameraWeatherEffectsDefinition.ParticleSpawnCount), _snapshots.GetOriginalOrCurrent<int>(camFxDef, nameof(CameraWeatherEffectsDefinition.ParticleSpawnCount)));
            _snapshots.SnapshotAndSet(camFxDef, nameof(CameraWeatherEffectsDefinition.WindSettingsOverride), _snapshots.GetOriginalOrCurrent<WindSettingsOverride?>(camFxDef, nameof(CameraWeatherEffectsDefinition.WindSettingsOverride)));
            _snapshots.SnapshotAndSet(camFxDef, nameof(CameraWeatherEffectsDefinition.WindShake), _snapshots.GetOriginalOrCurrent<WindShakeSettings?>(camFxDef, nameof(CameraWeatherEffectsDefinition.WindShake)));
        }
    }

    private void ApplyMeltdownLongRangeParticleVisibility()
    {
        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return;

        Guid[] meltdownParticleGuids =
        [
            Se2DefinitionHelper.VanillaGuids.MassiveExplosionParticle,
            Se2DefinitionHelper.VanillaGuids.ExplosionVoxelV3Particle,
            Se2DefinitionHelper.VanillaGuids.VoxelExplosionParticle,
            Se2DefinitionHelper.VanillaGuids.MeteorExplosionParticle,
            Se2DefinitionHelper.VanillaGuids.FireLargeV3Particle,
            Se2DefinitionHelper.VanillaGuids.FireMediumV3Particle,
            Se2DefinitionHelper.VanillaGuids.MeteorSmokeV3Particle,
            Se2DefinitionHelper.VanillaGuids.MeteorFireV3Particle,
            Se2DefinitionHelper.VanillaGuids.SmokeLargeV3Particle
        ];

        foreach (var guid in meltdownParticleGuids)
        {
            var pDef = Se2DefinitionHelper.TryGetDef<ParticleEffectDefinition>(dm, guid);
            if (pDef is not null && pDef.EffectMaxDistance < 3500f)
            {
                _snapshots.SnapshotAndSet(pDef, nameof(ParticleEffectDefinition.EffectMaxDistance), 3500f);
            }
        }
    }

    private void RestoreMeltdownLongRangeParticleVisibility()
    {
        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return;

        Guid[] meltdownParticleGuids =
        [
            Se2DefinitionHelper.VanillaGuids.MassiveExplosionParticle,
            Se2DefinitionHelper.VanillaGuids.ExplosionVoxelV3Particle,
            Se2DefinitionHelper.VanillaGuids.VoxelExplosionParticle,
            Se2DefinitionHelper.VanillaGuids.MeteorExplosionParticle,
            Se2DefinitionHelper.VanillaGuids.FireLargeV3Particle,
            Se2DefinitionHelper.VanillaGuids.FireMediumV3Particle,
            Se2DefinitionHelper.VanillaGuids.MeteorSmokeV3Particle,
            Se2DefinitionHelper.VanillaGuids.MeteorFireV3Particle,
            Se2DefinitionHelper.VanillaGuids.SmokeLargeV3Particle
        ];

        foreach (var guid in meltdownParticleGuids)
        {
            var pDef = Se2DefinitionHelper.TryGetDef<ParticleEffectDefinition>(dm, guid);
            if (pDef is not null)
            {
                var origDist = _snapshots.GetOriginalOrCurrent<float>(pDef, nameof(ParticleEffectDefinition.EffectMaxDistance));
                _snapshots.SnapshotAndSet(pDef, nameof(ParticleEffectDefinition.EffectMaxDistance), origDist);
            }
        }
    }

    private void RestoreWeatherEventDefinitionsToVanilla()
    {
        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return;

        Guid[] eventDefGuids =
        [
            Se2DefinitionHelper.VanillaGuids.RainWeatherEventDef,
            Se2DefinitionHelper.VanillaGuids.SandStormWeatherEventDef,
            Se2DefinitionHelper.VanillaGuids.SnowStormWeatherEventDef,
            Se2DefinitionHelper.VanillaGuids.SnowWeatherEventDef,
            Se2DefinitionHelper.VanillaGuids.MeteorShowerWeatherEventDef
        ];

        foreach (var defGuid in eventDefGuids)
        {
            var eventDef = Se2DefinitionHelper.TryGetDef<WeatherEventDefinition>(dm, defGuid);
            if (eventDef is null) continue;

            var origMinDur = _snapshots.GetOriginalOrCurrent<TimeSpan>(eventDef, nameof(WeatherEventDefinition.DurationMin));
            var origMaxDur = _snapshots.GetOriginalOrCurrent<TimeSpan>(eventDef, nameof(WeatherEventDefinition.DurationMax));
            var origMinTrans = _snapshots.GetOriginalOrCurrent<TimeSpan>(eventDef, nameof(WeatherEventDefinition.TransitionMin));
            var origMaxTrans = _snapshots.GetOriginalOrCurrent<TimeSpan>(eventDef, nameof(WeatherEventDefinition.TransitionMax));
            var origMinRad = _snapshots.GetOriginalOrCurrent<float>(eventDef, nameof(WeatherEventDefinition.RadiusMin));
            var origMaxRad = _snapshots.GetOriginalOrCurrent<float>(eventDef, nameof(WeatherEventDefinition.RadiusMax));

            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.DurationMin), origMinDur);
            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.DurationMax), origMaxDur);
            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.TransitionMin), origMinTrans);
            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.TransitionMax), origMaxTrans);
            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.RadiusMin), origMinRad);
            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.RadiusMax), origMaxRad);
        }
    }

    private void RestoreOriginalFogModifiersIfClearBaseline(bool forceRestoreSandstorm = false)
    {
        var clearBaseline = Math.Abs(_settings.FogDensityMultiplier.RepresentativeValue - 1.0) <= 0.01;
        if (!clearBaseline && !forceRestoreSandstorm)
        {
            return;
        }

        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return;

        Guid[] modifierGuids = clearBaseline
            ? [
                Se2DefinitionHelper.VanillaGuids.RainWeatherModifier,
                Se2DefinitionHelper.VanillaGuids.RainAcidWeatherModifier,
                Se2DefinitionHelper.VanillaGuids.SnowWeatherModifier,
                Se2DefinitionHelper.VanillaGuids.SnowStormWeatherModifier,
                Se2DefinitionHelper.VanillaGuids.SandStormWeatherModifier
            ]
            : [Se2DefinitionHelper.VanillaGuids.SandStormWeatherModifier];

        foreach (var modGuid in modifierGuids)
        {
            var mod = Se2DefinitionHelper.TryGetDef<WeatherModifierRenderComponentDefinition>(dm, modGuid);
            if (mod is null) continue;

            var origFog = _snapshots.GetOriginalOrCurrent<FogModifier?>(mod, nameof(WeatherModifierRenderComponentDefinition.FogModifier));
            if (origFog.HasValue)
            {
                _snapshots.SnapshotAndSet(mod, nameof(WeatherModifierRenderComponentDefinition.FogModifier), origFog);
            }
        }
    }

    /// <summary>
    /// Immediately stops and disposes every active and deferred-dying client <see cref="ParticleEffectHandle"/>
    /// before <c>GameClient</c> begins <see cref="Session.Dispose"/> so <c>ParticleEffectsSessionComponent._activeLoopedEffects</c>
    /// is empty and zero explicit-lifetime Render12 particle children remain attached to unloading <c>RootEntity</c> parents.
    /// </summary>
    public int DisposeAllClientParticlesImmediate()
    {
        var removed = 0;
        for (var i = 0; i < _activeSmokeClouds.Count; i++)
        {
            if (DisposeEffectNow(_activeSmokeClouds[i].Handle))
            {
                removed++;
            }
        }

        _activeSmokeClouds.Clear();

        for (var i = 0; i < _activeAuxiliaryEffects.Count; i++)
        {
            if (DisposeEffectNow(_activeAuxiliaryEffects[i].Handle))
            {
                removed++;
            }
        }

        _activeAuxiliaryEffects.Clear();

        for (var i = 0; i < _activeMeltdownAftermathEffects.Count; i++)
        {
            if (DisposeEffectNow(_activeMeltdownAftermathEffects[i]))
            {
                removed++;
            }
        }

        _activeMeltdownAftermathEffects.Clear();

        for (var i = 0; i < _dyingHandles.Count; i++)
        {
            if (DisposeEffectNow(_dyingHandles[i]))
            {
                removed++;
            }
        }

        _dyingHandles.Clear();
        return removed;
    }

    public int RemoveAllSmokeAndEffects(Session? serverSession)
    {
        var removed = DisposeAllClientParticlesImmediate();
        RestoreMeltdownLongRangeParticleVisibility();
        _smokeOccludedNpcs.Clear();
        _npcPatcher.ClearAllTemporaryPerceptionOverrides("smoke", serverSession);
        _npcPatcher.ClearAllWeaponFireSuppressions("smoke", serverSession);
        return removed;
    }

    public int Reset(Session? serverSession)
    {
        var removed = RemoveAllSmokeAndEffects(serverSession);
        ClearWeather(serverSession);
        _lastNpcSmokeUtc = DateTime.MinValue;
        return removed;
    }

    private void TryDeployNpcTacticalSmoke(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (clientSession is null || !player.PlayerPosition.HasValue || _activeSmokeClouds.Count >= 3)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if ((now - _lastNpcSmokeUtc).TotalSeconds < 18.0) return;

        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        var perception = Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession);
        if (identities is null) return;

        var playerPos = player.PlayerPosition.Value;
        Entity? thrower = null;
        Vector3D throwerPos = default;

        foreach (var life in Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities))
        {
            var entity = life.Entity;
            if (entity is null || !Se2WorldContextScanner.TryReadWorldTransform(entity, out var wt)) continue;
            var dist = Se2DefinitionHelper.DistanceBetween(playerPos, wt.Position);
            if (dist < 14.0 || dist > 110.0) continue;

            var pState = perception?.GetPerceptionState(entity);
            if (pState is not null && pState.Alertness >= AlertnessState.Alert)
            {
                thrower = entity;
                throwerPos = wt.Position;
                break;
            }
        }

        if (thrower is null) return;

        _lastNpcSmokeUtc = now;
        var toPlayer = playerPos - throwerPos;
        var d = toPlayer.Length();
        var advance = d > 1.0 ? Math.Clamp(d * 0.35, 5.0, 14.0) / d : 0.0;
        var candidate = throwerPos + toPlayer * advance;
        var localUp = Se2DefinitionHelper.ResolveLocalUpAtPosition(serverSession, candidate, player);
        if (Se2DefinitionHelper.TrySnapToPlanetSurface(serverSession, candidate, throwerPos, localUp, 50.0, out var snapped))
        {
            candidate = snapped;
        }

        var wtCloud = Se2DefinitionHelper.CreateOrientedTransform(candidate + localUp * 0.4, playerPos, localUp);
        var duration = Math.Clamp(_settings.SmokeDurationSeconds.Resolve(rng), 3.0, 120.0);
        var radius = Math.Clamp(_settings.SmokeRadiusMeters.Resolve(rng), 1.5, 40.0);
        var scale = Math.Clamp((float)_settings.SmokeParticleScale.Resolve(rng), 0.5f, 10.0f);

        SpawnSmokeCloud(clientSession, wtCloud.Position, wtCloud.Orientation, duration, radius, scale, "CD_NpcTacticalSmoke");
    }

    private void UpdateSmokeSightOcclusion(Session serverSession, Se2WorldContextScanner.PlayerContextInfo player)
    {
        if (!_settings.SmokeBlocksNpcSight || _activeSmokeClouds.Count == 0 || !player.PlayerPosition.HasValue)
        {
            if (_smokeOccludedNpcs.Count > 0)
            {
                _smokeOccludedNpcs.Clear();
                _npcPatcher.ClearAllTemporaryPerceptionOverrides("smoke", serverSession);
                _npcPatcher.ClearAllWeaponFireSuppressions("smoke", serverSession);
            }

            return;
        }

        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        if (identities is null) return;

        var playerPos = player.PlayerPosition.Value;
        var playerUp = Se2DefinitionHelper.ResolveLocalUp(player);
        var playerEye = playerPos + playerUp * 1.4;
        var playerInsideSmoke = IsPointInsideAnySmokePlume(playerEye, playerUp);
        var currentlyOccluded = new HashSet<Entity>();

        foreach (var life in Se2DefinitionHelper.EnumerateHostileLivingNpcs(serverSession, identities))
        {
            var entity = life.Entity;
            if (entity is null || !Se2WorldContextScanner.TryReadWorldTransform(entity, out var wt)) continue;

            // Within point-blank CQB (<= 5.5 m), silhouettes remain visible at melee/close range; beyond 5.5 m, black smoke breaks lock & stops fire.
            if (Se2DefinitionHelper.DistanceBetween(wt.Position, playerPos) <= 5.5)
            {
                continue;
            }

            var npcUpVec = Vector3.Transform(Vector3.Up, wt.Orientation);
            var npcUp = new Vector3D(npcUpVec.X, npcUpVec.Y, npcUpVec.Z);
            var npcEye = wt.Position + npcUp * 1.5;
            if (playerInsideSmoke || IsSegmentBlockedByAnySmoke(npcEye, playerEye, playerUp))
            {
                currentlyOccluded.Add(entity);
                _smokeOccludedNpcs.Add(entity);
                _npcPatcher.SetTemporaryPerceptionOverride(entity, "smoke", maxVisionMeters: 3.5f, maxHearingMeters: 6.0f, serverSession);
                _npcPatcher.SetWeaponFireSuppressed(entity, "smoke", suppressed: true, serverSession);
            }
        }

        foreach (var prev in _smokeOccludedNpcs)
        {
            if (!currentlyOccluded.Contains(prev))
            {
                _npcPatcher.ClearTemporaryPerceptionOverride(prev, "smoke", serverSession);
                _npcPatcher.SetWeaponFireSuppressed(prev, "smoke", suppressed: false, serverSession);
            }
        }

        _smokeOccludedNpcs.Clear();
        foreach (var curr in currentlyOccluded)
        {
            _smokeOccludedNpcs.Add(curr);
        }
    }

    private bool IsPointInsideAnySmokePlume(Vector3D point, Vector3D localUp)
    {
        foreach (var cloud in _activeSmokeClouds)
        {
            var effRadius = Math.Max(cloud.RadiusMeters, cloud.VisualScale * 3.8);
            var rSq = (effRadius * 1.12) * (effRadius * 1.12);
            var lowCenter = cloud.Center + (localUp * 1.2);
            var highCenter = cloud.Center + (localUp * 3.4);
            if ((point - lowCenter).LengthSquared() <= rSq || (point - highCenter).LengthSquared() <= rSq)
            {
                return true;
            }
        }

        return false;
    }

    private bool IsSegmentBlockedByAnySmoke(Vector3D a, Vector3D b, Vector3D localUp)
    {
        var ab = b - a;
        var abLenSq = ab.LengthSquared();

        foreach (var cloud in _activeSmokeClouds)
        {
            // Match the billowing 3D black smoke plume volume (both lower base +1.2 m and upper billowing plume +3.4 m).
            var effRadius = Math.Max(cloud.RadiusMeters, cloud.VisualScale * 3.8);
            var rSq = effRadius * effRadius;
            if (IsSegmentIntersectingSphere(a, ab, abLenSq, cloud.Center + (localUp * 1.2), rSq) ||
                IsSegmentIntersectingSphere(a, ab, abLenSq, cloud.Center + (localUp * 3.4), rSq))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSegmentIntersectingSphere(Vector3D a, Vector3D ab, double abLenSq, Vector3D center, double rSq)
    {
        if (abLenSq <= 1e-6)
        {
            return (a - center).LengthSquared() <= rSq;
        }

        var t = Math.Clamp(Vector3D.Dot(center - a, ab) / abLenSq, 0.0, 1.0);
        var closest = a + (ab * t);
        return (center - closest).LengthSquared() <= rSq;
    }

    private void ApplyFogMultiplierDefinitions(SmokeAndWeatherSettings settings, Random rng)
    {
        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return;

        var fogMult = Math.Clamp((float)settings.FogDensityMultiplier.Resolve(rng), 0.0f, 20.0f);
        if (settings.WeatherMode == WeatherDirectiveMode.Off && Math.Abs(fogMult - 1.0f) < 0.01f)
        {
            return;
        }

        Guid[] modifierGuids =
        [
            Se2DefinitionHelper.VanillaGuids.RainWeatherModifier,
            Se2DefinitionHelper.VanillaGuids.RainAcidWeatherModifier,
            Se2DefinitionHelper.VanillaGuids.SnowWeatherModifier,
            Se2DefinitionHelper.VanillaGuids.SnowStormWeatherModifier,
            Se2DefinitionHelper.VanillaGuids.SandStormWeatherModifier
        ];

        var denseRainMod = Se2DefinitionHelper.TryGetDef<WeatherModifierRenderComponentDefinition>(
            dm,
            Se2DefinitionHelper.VanillaGuids.DenseRainWeatherModifier);

        foreach (var modGuid in modifierGuids)
        {
            var mod = Se2DefinitionHelper.TryGetDef<WeatherModifierRenderComponentDefinition>(dm, modGuid);
            if (mod is null) continue;

            var origFog = _snapshots.GetOriginalOrCurrent<FogModifier?>(mod, nameof(WeatherModifierRenderComponentDefinition.FogModifier));
            if (!origFog.HasValue) continue;

            var f = origFog.Value;
            if (modGuid == Se2DefinitionHelper.VanillaGuids.RainWeatherModifier &&
                settings.WeatherMode == WeatherDirectiveMode.DenseRain &&
                denseRainMod?.FogModifier is { } denseFog)
            {
                f.Density = Math.Max(f.Density, 0.03f);
                f.InternalDensity = Math.Max(f.InternalDensity, denseFog.InternalDensity);
            }

            if (Math.Abs(fogMult - 1.0f) > 0.01f || settings.WeatherMode == WeatherDirectiveMode.DenseRain)
            {
                f.Density *= fogMult;
                f.InternalDensity *= fogMult;
                f.ForegroundOcclusion *= Math.Clamp(fogMult, 0.25f, 4.0f);
                f.ForegroundOcclusionNight *= Math.Clamp(fogMult, 0.25f, 4.0f);
                _snapshots.SnapshotAndSet(mod, nameof(WeatherModifierRenderComponentDefinition.FogModifier), (FogModifier?)f);
            }
        }
    }

    private bool TrySpawnWeatherInternal(
        WeatherDirectiveMode requestedMode,
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        var weathers = Se2WorldContextScanner.FindAllComponents<PlanetWeatherComponent>(serverSession);
        if (weathers.Count == 0 || !player.PlayerPosition.HasValue)
        {
            return false;
        }

        var targetWeather = FindClosestPlanetWeather(weathers, player.PlayerPosition.Value);
        var dm = Singleton<DefinitionManager>.Instance;
        if (dm is null) return false;

        var resolvedMode = requestedMode == WeatherDirectiveMode.Random
            ? PickWeatherModeForPlanet(targetWeather, rng)
            : requestedMode;

        if (resolvedMode == WeatherDirectiveMode.Off)
        {
            return false;
        }

        var durationMinutes = Math.Clamp(_settings.WeatherDurationMinutes.Resolve(rng), 0.25, 180.0);
        var (prefabGuid, eventDefGuid, fallbackName) = ResolveWeatherGuids(resolvedMode);

        // Patch WeatherEventDefinition duration before spawning so Keen's TimeoutComponent honors user duration.
        if (eventDefGuid.HasValue &&
            Se2DefinitionHelper.TryGetDef<WeatherEventDefinition>(dm, eventDefGuid.Value) is { } eventDef)
        {
            var durSpan = TimeSpan.FromMinutes(durationMinutes);
            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.DurationMin), durSpan);
            _snapshots.SnapshotAndSet(eventDef, nameof(WeatherEventDefinition.DurationMax), durSpan);
        }

        ApplyFogMultiplierDefinitions(_settings with { WeatherMode = resolvedMode }, rng);

        // Clear previous storms before spawning the new directive so modifiers don't stack unintentionally.
        try
        {
            targetWeather.OnClearAllWeatherEvents();
        }
        catch
        {
        }

        targetWeather.Enabled = true;
        var prefab = Se2DefinitionHelper.TryGetDef<PrefabDefinition>(dm, prefabGuid);
        var spawned = TrySpawnExactWeatherPrefab(targetWeather, prefab, player.PlayerPosition.Value);

        if (!spawned)
        {
            var stringId = ResolveWeatherStringId(targetWeather, prefab, fallbackName);
            targetWeather.OnSpawnWeatherEvent(stringId, player.PlayerPosition);
        }

        _activeWeatherMode = resolvedMode;
        _weatherExpiresAtUtc = DateTime.UtcNow.AddMinutes(durationMinutes);
        UpdateWeatherSightScale(serverSession, rng);
        BridgeDiagnosticsLogger.Info("SmokeAndWeather", $"Spawned weather '{resolvedMode}' for {durationMinutes:0.0} min.");
        return true;
    }

    private void UpdateWeatherSightScale(Session serverSession, Random rng)
    {
        if (!_settings.WeatherReducesNpcSight || _activeWeatherMode == WeatherDirectiveMode.Off)
        {
            _npcPatcher.SetWeatherSightScale(1.0, serverSession);
            return;
        }

        var baseScale = _activeWeatherMode switch
        {
            WeatherDirectiveMode.Rain => 0.84,
            WeatherDirectiveMode.AcidRain => 0.78,
            WeatherDirectiveMode.Snow => 0.84,
            WeatherDirectiveMode.DenseRain => 0.62,
            WeatherDirectiveMode.Snowstorm => 0.58,
            WeatherDirectiveMode.Sandstorm => 0.55,
            WeatherDirectiveMode.MeteorShower => 0.90,
            _ => 1.0
        };

        var fogMult = Math.Clamp(_settings.FogDensityMultiplier.RepresentativeValue, 0.25, 4.0);
        var adjusted = Math.Clamp(baseScale / Math.Sqrt(Math.Max(0.5, fogMult)), 0.35, 1.0);
        _npcPatcher.SetWeatherSightScale(adjusted, serverSession);
    }

    private static bool TrySpawnExactWeatherPrefab(
        PlanetWeatherComponent weatherComp,
        PrefabDefinition? prefab,
        Vector3D playerWorldPos)
    {
        if (prefab is null || weatherComp is not PlanetWeatherServerComponent serverComp ||
            TrySpawnWeatherMethod is null || WeatherLatticeField is null || SpawnPointLocalPosField is null ||
            weatherComp.Entity is null || !Se2WorldContextScanner.TryReadWorldTransform(weatherComp.Entity, out var planetWt))
        {
            return false;
        }

        try
        {
            if (WeatherLatticeField.GetValue(serverComp) is not Array lattice || lattice.Length == 0)
            {
                return false;
            }

            var invQ = Quaternion.Conjugate(planetWt.Orientation);
            var localTarget = Se2WorldContextScanner.RotateVectorByQuaternion(playerWorldPos - planetWt.Position, invQ);

            var bestIdx = 0;
            var bestDistSq = double.PositiveInfinity;
            for (var i = 0; i < lattice.Length; i++)
            {
                var ptObj = lattice.GetValue(i);
                if (ptObj is null) continue;
                if (SpawnPointLocalPosField.GetValue(ptObj) is Vector3D ptLocal)
                {
                    var dSq = (ptLocal - localTarget).LengthSquared();
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestIdx = i;
                    }
                }
            }

            var chosenPoint = lattice.GetValue(bestIdx);
            if (chosenPoint is null) return false;

            var localPosFloat = new Vector3((float)localTarget.X, (float)localTarget.Y, (float)localTarget.Z);
            object?[] invokeArgs = [localPosFloat, prefab, chosenPoint];
            TrySpawnWeatherMethod.Invoke(serverComp, invokeArgs);
            if (invokeArgs[2] is not null)
            {
                lattice.SetValue(invokeArgs[2], bestIdx);
            }

            return true;
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("SmokeAndWeather", "Direct TrySpawnWeatherEvent failed; using StringId fallback.", ex);
            return false;
        }
    }

    private static StringId ResolveWeatherStringId(PlanetWeatherComponent weatherComp, PrefabDefinition? prefab, string fallbackName)
    {
        if (prefab is not null &&
            weatherComp is PlanetWeatherServerComponent serverComp &&
            WeatherPostProcessorField?.GetValue(serverComp) is WeatherEventDefinitionPostProcessor postProc &&
            postProc.PrefabToId.TryGetValue(prefab, out var mapped))
        {
            return mapped;
        }

        return StringId.Get(fallbackName);
    }

    private static WeatherDirectiveMode PickWeatherModeForPlanet(PlanetWeatherComponent weatherComp, Random rng)
    {
        if (weatherComp is PlanetWeatherServerComponent serverComp)
        {
            var candidates = new List<WeatherDirectiveMode>();
            if (WeatherDefaultProbField?.GetValue(serverComp) is IDictionary defaultDict)
            {
                foreach (DictionaryEntry entry in defaultDict)
                {
                    if (entry.Key is PrefabDefinition p && entry.Value is float w && w > 0f)
                    {
                        var mapped = MapPrefabGuidToMode(p.Guid);
                        // Exclude destructive MeteorShower from Random storm rolls so random storms in Complete Chaos
                        // and WAR DEMO never smash player grids or descending supply drops with physics meteors.
                        if (mapped is not WeatherDirectiveMode.Off and not WeatherDirectiveMode.MeteorShower &&
                            !candidates.Contains(mapped))
                        {
                            candidates.Add(mapped);
                        }
                    }
                }
            }

            if (WeatherBiomeProbField?.GetValue(serverComp) is IDictionary biomeDict)
            {
                foreach (DictionaryEntry outer in biomeDict)
                {
                    if (outer.Value is not IDictionary inner) continue;
                    foreach (DictionaryEntry entry in inner)
                    {
                        if (entry.Key is PrefabDefinition p && entry.Value is float w && w > 0f)
                        {
                            var mapped = MapPrefabGuidToMode(p.Guid);
                            if (mapped is not WeatherDirectiveMode.Off and not WeatherDirectiveMode.MeteorShower &&
                                !candidates.Contains(mapped))
                            {
                                candidates.Add(mapped);
                            }
                        }
                    }
                }
            }

            if (candidates.Count > 0)
            {
                return candidates[rng.Next(candidates.Count)];
            }
        }

        WeatherDirectiveMode[] fallbackPool =
        [
            WeatherDirectiveMode.Rain,
            WeatherDirectiveMode.DenseRain,
            WeatherDirectiveMode.Snow,
            WeatherDirectiveMode.Snowstorm,
            WeatherDirectiveMode.Sandstorm
        ];
        return fallbackPool[rng.Next(fallbackPool.Length)];
    }

    private static WeatherDirectiveMode MapPrefabGuidToMode(Guid guid)
    {
        if (guid == Se2DefinitionHelper.VanillaGuids.RainWeatherEventServer) return WeatherDirectiveMode.Rain;
        if (guid == Se2DefinitionHelper.VanillaGuids.RainAcidWeatherEventServer) return WeatherDirectiveMode.AcidRain;
        if (guid == Se2DefinitionHelper.VanillaGuids.SnowWeatherEventServer) return WeatherDirectiveMode.Snow;
        if (guid == Se2DefinitionHelper.VanillaGuids.SnowStormWeatherEventServer ||
            guid == Se2DefinitionHelper.VanillaGuids.SnowStormNoDebrisWeatherEventServer) return WeatherDirectiveMode.Snowstorm;
        if (guid == Se2DefinitionHelper.VanillaGuids.SandStormWeatherEventServer ||
            guid == Se2DefinitionHelper.VanillaGuids.SandStormNoPlantsWeatherEventServer) return WeatherDirectiveMode.Sandstorm;
        if (guid == Se2DefinitionHelper.VanillaGuids.MeteorShowerWeatherEventServer) return WeatherDirectiveMode.MeteorShower;
        return WeatherDirectiveMode.Off;
    }

    private static (Guid PrefabGuid, Guid? EventDefGuid, string FallbackName) ResolveWeatherGuids(WeatherDirectiveMode mode) => mode switch
    {
        WeatherDirectiveMode.Rain => (Se2DefinitionHelper.VanillaGuids.RainWeatherEventServer, Se2DefinitionHelper.VanillaGuids.RainWeatherEventDef, "RainWeatherEvent"),
        WeatherDirectiveMode.DenseRain => (Se2DefinitionHelper.VanillaGuids.RainWeatherEventServer, Se2DefinitionHelper.VanillaGuids.RainWeatherEventDef, "RainWeatherEvent"),
        WeatherDirectiveMode.AcidRain => (Se2DefinitionHelper.VanillaGuids.RainAcidWeatherEventServer, Se2DefinitionHelper.VanillaGuids.RainWeatherEventDef, "RainAcidWeatherEvent"),
        WeatherDirectiveMode.Snow => (Se2DefinitionHelper.VanillaGuids.SnowWeatherEventServer, Se2DefinitionHelper.VanillaGuids.SnowWeatherEventDef, "SnowWeatherEvent"),
        WeatherDirectiveMode.Snowstorm => (Se2DefinitionHelper.VanillaGuids.SnowStormWeatherEventServer, Se2DefinitionHelper.VanillaGuids.SnowStormWeatherEventDef, "SnowStormWeatherEvent"),
        WeatherDirectiveMode.Sandstorm => (Se2DefinitionHelper.VanillaGuids.SandStormWeatherEventServer, Se2DefinitionHelper.VanillaGuids.SandStormWeatherEventDef, "SandStormWeatherEvent"),
        WeatherDirectiveMode.MeteorShower => (Se2DefinitionHelper.VanillaGuids.MeteorShowerWeatherEventServer, Se2DefinitionHelper.VanillaGuids.MeteorShowerWeatherEventDef, "MeteorShowersWeatherEvent"),
        _ => (Se2DefinitionHelper.VanillaGuids.RainWeatherEventServer, Se2DefinitionHelper.VanillaGuids.RainWeatherEventDef, "RainWeatherEvent")
    };

    private static PlanetWeatherComponent FindClosestPlanetWeather(List<PlanetWeatherComponent> weathers, Vector3D playerPos)
    {
        var best = weathers[0];
        var bestDist = double.PositiveInfinity;
        foreach (var w in weathers)
        {
            if (w.Entity is not null && Se2WorldContextScanner.TryReadWorldTransform(w.Entity, out var pwt))
            {
                var d = Se2DefinitionHelper.DistanceBetween(pwt.Position, playerPos);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = w;
                }
            }
        }

        return best;
    }

    private static ParticleEffectHandle? SpawnParticleInternal(
        Session? clientSession,
        Guid effectGuid,
        Vector3D worldPos,
        Quaternion orientation,
        float scale,
        string debugTag,
        bool useExtendedLightRadius = false,
        float maxScaleClamp = 12.0f,
        float velocityMultiplier = 1.0f,
        ColorSRGB? colorOverride = null)
    {
        if (clientSession is null || clientSession.IsUnloading) return null;
        var particles = Se2WorldContextScanner.TryFindComponent<ParticleEffectsSessionComponent>(clientSession);
        var dm = Singleton<DefinitionManager>.Instance;
        var def = Se2DefinitionHelper.TryGetDef<ParticleEffectBaseDefinition>(dm, effectGuid);
        if (particles is null || def is null) return null;

        try
        {
            var clampedScale = Math.Clamp(scale, 0.25f, Math.Max(1.0f, maxScaleClamp));
            var userParams = new ParticleEffectUserParameters
            {
                ColorMultiplier = colorOverride ?? new ColorSRGB(1f, 1f, 1f, 1f),
                EmitterScaleMultiplier = clampedScale,
                EmitterSizeMultiplier = clampedScale,
                VelocityMultiplier = Math.Clamp(velocityMultiplier, 0.1f, 5.0f),
                ParticleAspectRatio = 1f,
                SpreadsheetAnimationSpeedMultiplier = 1f,
                UseExtendedLightRadius = useExtendedLightRadius
            };

            return particles.TrySpawnEffect(
                worldTransform: new WorldTransform(worldPos, orientation),
                effectBaseDefinition: def,
                userParams: userParams,
                rootRenderParent: null!,
                budgetIndex: -1,
                entityType: default,
                debugTag: debugTag,
                distanceCull: false,
                isPooled: false);
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("SmokeAndWeather", $"Failed spawning particle '{debugTag}'.", ex);
            return null;
        }
    }

    private void PruneExpiredEffects()
    {
        var now = DateTime.UtcNow;
        for (var i = _activeSmokeClouds.Count - 1; i >= 0; i--)
        {
            if (now >= _activeSmokeClouds[i].ExpiresAtUtc)
            {
                StopAndDisposeGracefully(_activeSmokeClouds[i].Handle);
                _activeSmokeClouds.RemoveAt(i);
            }
        }

        for (var i = _activeAuxiliaryEffects.Count - 1; i >= 0; i--)
        {
            if (now >= _activeAuxiliaryEffects[i].ExpiresAtUtc)
            {
                StopAndDisposeGracefully(_activeAuxiliaryEffects[i].Handle);
                _activeAuxiliaryEffects.RemoveAt(i);
            }
        }

        for (var i = _dyingHandles.Count - 1; i >= 0; i--)
        {
            if (_dyingHandles[i].IsDisposed)
            {
                _dyingHandles.RemoveAt(i);
            }
        }
    }

    private void StopAndDisposeGracefully(ParticleEffectHandle handle)
    {
        try
        {
            if (handle.IsDisposed)
            {
                return;
            }

            handle.StopEmitting(killParticles: false);
            handle.DisposeAfterParticlesDie();
            if (!handle.IsDisposed && !_dyingHandles.Contains(handle))
            {
                _dyingHandles.Add(handle);
            }
        }
        catch
        {
        }
    }

    private static bool DisposeEffectNow(ParticleEffectHandle handle)
    {
        try
        {
            if (handle.IsDisposed)
            {
                return false;
            }

            handle.StopEmitting(killParticles: true);
            handle.Dispose(removeFromPool: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed record TrackedSmokeCloud(
        ParticleEffectHandle Handle,
        Vector3D Center,
        double RadiusMeters,
        float VisualScale,
        DateTime ExpiresAtUtc);

    private sealed record TrackedEffect(
        ParticleEffectHandle Handle,
        DateTime ExpiresAtUtc);
}
