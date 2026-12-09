namespace SE2CombatDirectorBridge;

using System;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2CombatDirector.Contracts.Audio;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Staged 1-button "WAR DEMO — Operation: Shock &amp; Awe" live showcase director (<c>F-01</c>).
/// Runs strictly on <c>VRageCore.UpdateQueue</c>: clears previous plugin NPCs, buffs/heals the player,
/// deploys the talkative SPERA Wingman immediately, counts down 15 seconds for Alt+Tab return, and orchestrates
/// 5 timed combat stages (storm/fog, pincer + snipers, airborne paratroopers + jetpacks, contested supply drop +
/// ordnance, smoke + armored Boatman assault, and a Heavy Vanguard Commander finale).
/// </summary>
internal sealed class WarDemoDirector
{
    public const int TotalStages = 5;

    private readonly NpcDefinitionPatcher _npcPatcher;
    private readonly SmokeAndWeatherDirector _smokeAndWeather;
    private readonly GrenadeSupport _grenadeSupport;
    private readonly WaveDirector _waveDirector;
    private readonly ParatrooperController _paratrooperController;
    private readonly SupplyDropController _supplyDropController;
    private readonly BossController _bossController;
    private readonly WingmanCompanionController _wingmanController;

    private bool _isActive;
    private DateTime _goTimeUtc;
    private bool _stormTriggered;
    private bool _fiveSecondWarningTriggered;
    private int _completedStages;
    private string? _statusText;

    public WarDemoDirector(
        NpcDefinitionPatcher npcPatcher,
        SmokeAndWeatherDirector smokeAndWeather,
        GrenadeSupport grenadeSupport,
        WaveDirector waveDirector,
        ParatrooperController paratrooperController,
        SupplyDropController supplyDropController,
        BossController bossController,
        WingmanCompanionController wingmanController)
    {
        _npcPatcher = npcPatcher ?? throw new ArgumentNullException(nameof(npcPatcher));
        _smokeAndWeather = smokeAndWeather ?? throw new ArgumentNullException(nameof(smokeAndWeather));
        _grenadeSupport = grenadeSupport ?? throw new ArgumentNullException(nameof(grenadeSupport));
        _waveDirector = waveDirector ?? throw new ArgumentNullException(nameof(waveDirector));
        _paratrooperController = paratrooperController ?? throw new ArgumentNullException(nameof(paratrooperController));
        _supplyDropController = supplyDropController ?? throw new ArgumentNullException(nameof(supplyDropController));
        _bossController = bossController ?? throw new ArgumentNullException(nameof(bossController));
        _wingmanController = wingmanController ?? throw new ArgumentNullException(nameof(wingmanController));
    }

    public bool IsActive => _isActive;

    public int CurrentStage => _completedStages;

    public int? CountdownSecondsRemaining
    {
        get
        {
            if (!_isActive) return null;
            var rem = (_goTimeUtc - DateTime.UtcNow).TotalSeconds;
            return rem > 0.0 ? Math.Max(1, (int)Math.Ceiling(rem)) : 0;
        }
    }

    public string? StatusText => _isActive ? _statusText : null;

    public event Action<string, TacticalVoicePersona?>? DemoCueRaised;

    public (bool Ok, string Message) Start(
        Session? serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile demoProfile,
        int countdownSeconds,
        Random rng)
    {
        ArgumentNullException.ThrowIfNull(demoProfile);

        if (serverSession is null || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return (false, "Load into a Space Engineers 2 world first before starting WAR DEMO.");
        }

        var clampedCountdown = Math.Clamp(countdownSeconds, 5, 30);

        // Top the live player character up to the newly buffed Hero MaxHealth (650 HP).
        HealPlayerToFull(player.CharacterEntity);

        // Immediately deploy the talkative Buddy Companion right beside the player.
        _wingmanController.DespawnWingmenNow(serverSession);
        var (wingOk, wingMsg) = _wingmanController.SpawnWingmanNow(
            serverSession,
            clientSession,
            player,
            demoProfile.Campaign.Wingman,
            rng);

        _isActive = true;
        _goTimeUtc = DateTime.UtcNow.AddSeconds(clampedCountdown);
        _stormTriggered = false;
        _fiveSecondWarningTriggered = false;
        _completedStages = 0;
        _statusText = $"WAR DEMO T-{clampedCountdown}s — Buddy deployed! Return to SE2!";

        DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.WingmanWarDemoReady, TacticalVoicePersona.ValkyrieFemaleSwat);

        var summary = wingOk
            ? $"WAR DEMO armed ({clampedCountdown}s countdown). {wingMsg} Alt+Tab into Space Engineers 2!"
            : $"WAR DEMO armed ({clampedCountdown}s countdown). Alt+Tab into Space Engineers 2!";
        BridgeDiagnosticsLogger.Info("WarDemo", summary);
        return (true, summary);
    }

    public (bool Ok, string Message) Stop()
    {
        if (!_isActive)
        {
            return (true, "No active WAR DEMO sequence running.");
        }

        Reset();
        BridgeDiagnosticsLogger.Info("WarDemo", "WAR DEMO sequence stopped by user.");
        return (true, "Stopped active WAR DEMO sequence.");
    }

    public void Reset()
    {
        _isActive = false;
        _stormTriggered = false;
        _fiveSecondWarningTriggered = false;
        _completedStages = 0;
        _statusText = null;
    }

    public void ProcessRuntimeTick(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile activeProfile,
        Random rng)
    {
        if (!_isActive || serverSession.IsUnloading || !player.PlayerPosition.HasValue)
        {
            return;
        }

        var now = DateTime.UtcNow;
        var elapsedSinceGo = (now - _goTimeUtc).TotalSeconds;

        // Pre-combat countdown phase (T-15s -> T-0s)
        if (elapsedSinceGo < 0.0)
        {
            var rem = Math.Max(1, (int)Math.Ceiling(-elapsedSinceGo));
            _statusText = $"SHOCK & AWE IN T-{rem}s — Valkyrie-1 on your six";

            if (!_stormTriggered && elapsedSinceGo >= -6.0)
            {
                _stormTriggered = true;
                _smokeAndWeather.TriggerStormForWave(serverSession, player, rng);
                DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.WingmanStormCallout, TacticalVoicePersona.ValkyrieFemaleSwat);
                BridgeDiagnosticsLogger.Info("WarDemo", "T-6s: Rolling in battlefield storm and fog.");
            }

            if (!_fiveSecondWarningTriggered && elapsedSinceGo >= -5.0)
            {
                _fiveSecondWarningTriggered = true;
                DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.BogiesApproaching, TacticalVoicePersona.ArtemisOverwatch);
            }

            return;
        }

        // Stage 1 (T+0s): Opening Pincer Infantry + Ghost Snipers + Smoke + Perimeter Ordnance
        if (_completedStages < 1 && elapsedSinceGo >= 0.0)
        {
            _completedStages = 1;
            _statusText = $"Stage 1/{TotalStages} — Shock & Awe Opening Salvo & Snipers";
            HealPlayerToFull(player.CharacterEntity);
            DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.RedAlertBattleStations, TacticalVoicePersona.AthenaShipAi);
            _waveDirector.TriggerWaveNow(serverSession, clientSession, player, activeProfile, null, rng);
            _grenadeSupport.TriggerGrenadeExplosionAction(serverSession, clientSession, player, activeProfile, rng);
            DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.WingmanSniperCallout, TacticalVoicePersona.ValkyrieFemaleSwat);
            BridgeDiagnosticsLogger.Info("WarDemo", "Stage 1/5 launched: Pincer Wave + Snipers + Opening Salvo.");
            return;
        }

        // Stage 2 (T+14s): Orbital Paratroopers + Native 4.1.1 Jetpack Troopers
        if (_completedStages < 2 && elapsedSinceGo >= 14.0)
        {
            _completedStages = 2;
            _statusText = $"Stage 2/{TotalStages} — Airborne Paratroopers & Jetpack Drop";
            DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.DropPodsAndAirborne, TacticalVoicePersona.ArtemisOverwatch);
            _paratrooperController.SpawnParatroopersNow(serverSession, clientSession, player, activeProfile, null, rng);
            DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.WingmanParatrooperCallout, TacticalVoicePersona.ValkyrieFemaleSwat);
            BridgeDiagnosticsLogger.Info("WarDemo", "Stage 2/5 launched: Orbital Paratroopers + Jetpack Troopers.");
            return;
        }

        // Stage 3 (T+28s): Contested Supply Air-Drop + Flanking Grenades / Flashbang
        if (_completedStages < 3 && elapsedSinceGo >= 28.0)
        {
            _completedStages = 3;
            _statusText = $"Stage 3/{TotalStages} — Supply Air-Drop & Explosive Salvo";
            DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.RequisitionSupplyDrop, TacticalVoicePersona.ArtemisOverwatch);
            _supplyDropController.SpawnSupplyDropNow(serverSession, clientSession, player, activeProfile, null, rng);
            _grenadeSupport.TriggerGrenadeExplosionAction(serverSession, clientSession, player, activeProfile, rng);
            DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.WingmanSupplyCallout, TacticalVoicePersona.ValkyrieFemaleSwat);
            DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.WingmanGrenadeCallout, TacticalVoicePersona.ValkyrieFemaleSwat);
            BridgeDiagnosticsLogger.Info("WarDemo", "Stage 3/5 launched: Contested Supply Air-Drop + Ordnance.");
            return;
        }

        // Stage 4 (T+44s): Orbital Smoke Screen + Armored Boatman & Jetpack Assault
        if (_completedStages < 4 && elapsedSinceGo >= 44.0)
        {
            _completedStages = 4;
            _statusText = $"Stage 4/{TotalStages} — Smoke Screen & Boatman Jetpack Assault";
            DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.RequisitionOrbitalSmoke, TacticalVoicePersona.ArtemisOverwatch);
            SpawnPerimeterSmokeRing(serverSession, clientSession, player, rng);
            _waveDirector.TriggerWaveNow(serverSession, clientSession, player, activeProfile, null, rng);
            DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.JetpackHostileInbound, TacticalVoicePersona.ArtemisOverwatch);
            BridgeDiagnosticsLogger.Info("WarDemo", "Stage 4/5 launched: Orbital Smoke Screen + Boatman Jetpack Assault.");
            return;
        }

        // Stage 5 (T+62s): Climax — Heavy Armored Boatman Commander + Jetpack Escorts
        if (_completedStages < 5 && elapsedSinceGo >= 62.0)
        {
            _completedStages = 5;
            _statusText = $"Stage 5/{TotalStages} — Heavy Vanguard Commander Finale!";
            DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.RocketsInbound, TacticalVoicePersona.AthenaShipAi);
            _bossController.UnleashRamboNow(serverSession, player, activeProfile, null, rng);
            _grenadeSupport.TriggerGrenadeExplosionAction(serverSession, clientSession, player, activeProfile, rng);
            DemoCueRaised?.Invoke(TacticalVocalCatalog.CueKeys.WingmanBossCallout, TacticalVoicePersona.ValkyrieFemaleSwat);
            BridgeDiagnosticsLogger.Info("WarDemo", "Stage 5/5 launched: Heavy Vanguard Commander Finale.");
            return;
        }

        // Auto-clear demo active badge once all 5 stages have played and sector is clear for > 30 s past finale
        if (_completedStages >= TotalStages && elapsedSinceGo >= 110.0 && _npcPatcher.HostilesAliveCount == 0)
        {
            _statusText = "WAR DEMO Complete — Sector Secured!";
            _isActive = false;
        }
    }

    private void SpawnPerimeterSmokeRing(
        Session serverSession,
        Session? clientSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Random rng)
    {
        if (clientSession is null || !player.PlayerPosition.HasValue) return;
        var origin = player.PlayerPosition.Value;
        for (var i = 0; i < 3; i++)
        {
            var angle = (Math.PI * 2.0 * i / 3.0) + rng.NextDouble() * 0.5;
            var offsetX = Math.Cos(angle) * 22.0;
            var offsetZ = Math.Sin(angle) * 22.0;
            var wt = Se2DefinitionHelper.ComputeSurfaceAlignedTransform(serverSession, player, origin, origin, offsetX, offsetZ, 0.4);
            _smokeAndWeather.SpawnSmokeCloud(clientSession, wt.Position, wt.Orientation, 26.0, 9.0, 2.8f, "CD_WarDemoSmoke");
        }
    }

    private static void HealPlayerToFull(Entity? playerEntity)
    {
        if (playerEntity is null) return;
        try
        {
            var life = Se2DefinitionHelper.FindComponentOnEntity<CharacterLifeComponent>(playerEntity);
            if (life is { IsAlive: true } && life.MaxHealth > life.Health)
            {
                life.Heal(life.MaxHealth - life.Health);
            }
        }
        catch
        {
        }
    }
}
