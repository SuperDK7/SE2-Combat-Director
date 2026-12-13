using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Validation;

namespace SE2CombatDirector.Contracts.Threat;

/// <summary>
/// Evaluated combat difficulty breakdown (0-100 score) and tactical codename for a profile.
/// </summary>
public sealed record ThreatAssessment(
    int Score,
    string Codename,
    string TierRangeLabel,
    string? ChaosArchetype,
    double NpcThreatPoints,
    double PlayerMitigationPoints);

/// <summary>
/// Pure threat score calculator (0-100) where stronger NPCs and active modes raise threat
/// and player buffs lower threat (§7.2).
/// </summary>
public static class ThreatRatingCalculator
{
    public static ThreatAssessment Evaluate(CombatDirectorProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var p = CombatProfileSanitizer.Sanitize(profile);

        var npcPoints = CalculateNpcThreatPoints(p);
        var playerMitigation = CalculatePlayerMitigationPoints(p);
        var rawScore = npcPoints - playerMitigation;
        var score = (int)Math.Clamp(Math.Round(rawScore, MidpointRounding.AwayFromZero), 0.0, 100.0);

        var (codename, tierRange) = ThreatCodenameGenerator.ResolveCodenameAndTier(score, p);
        var chaosArchetype = p.Modes.Chaos.Enabled
            ? ThreatCodenameGenerator.SelectChaosArchetype(p)
            : null;

        return new ThreatAssessment(
            Score: score,
            Codename: codename,
            TierRangeLabel: tierRange,
            ChaosArchetype: chaosArchetype,
            NpcThreatPoints: Math.Round(npcPoints, 2),
            PlayerMitigationPoints: Math.Round(playerMitigation, 2));
    }

    private static double CalculateNpcThreatPoints(CombatDirectorProfile p)
    {
        var npc = p.Npc;
        var points = 8.0;

        var sight = npc.SightRangeMeters.RepresentativeValue;
        points += Math.Clamp((sight - 60.0) / 15.0, -3.0, 16.0);

        var engage = npc.EngagementRangeMeters.RepresentativeValue;
        points += Math.Clamp((engage - 60.0) / 12.0, -2.0, 14.0);

        var hp = npc.HealthMultiplier.RepresentativeValue;
        points += hp >= 1.0
            ? Math.Min(22.0, (hp - 1.0) * 9.0)
            : Math.Max(-5.0, (hp - 1.0) * 10.0);

        var acc = npc.AccuracyMultiplier.RepresentativeValue;
        points += Math.Clamp((acc - 1.0) * 12.0, -4.0, 12.0);

        var speed = npc.MoveSpeedMultiplier.RepresentativeValue;
        points += Math.Clamp((speed - 1.0) * 10.0, -3.0, 8.0);

        var boatmanPct = npc.BoatmanRatioPercent.RepresentativeValue;
        points += Math.Min(18.0, boatmanPct * 0.28);

        if (npc.EnableExtraSpawns)
        {
            points += 3.0;
            var squad = npc.SquadSize.RepresentativeValue;
            points += Math.Min(16.0, Math.Max(0.0, (squad - 2.0) * 1.4));
            if (npc.UseGridSizeScaling)
            {
                points += 2.0;
            }
        }

        if (npc.SmarterTactics)
        {
            points += 4.0;
        }

        var alertRadius = npc.SquadAlertRadiusMeters.RepresentativeValue;
        points += Math.Min(4.0, Math.Max(0.0, (alertRadius - 15.0) / 15.0));

        if (npc.GhostSnipers.Enabled)
        {
            var share = npc.GhostSnipers.SniperSharePercent.RepresentativeValue;
            points += 8.0 + Math.Min(6.0, share * 0.15);
        }

        var modes = p.Modes;
        if (modes.Waves.Enabled)
        {
            points += 14.0;
            if (modes.Waves.EscalateOverTime)
            {
                points += 5.0;
            }

            if (modes.Waves.IntervalMinutes.RepresentativeValue < 4.5)
            {
                points += 3.0;
            }
        }

        if (modes.Ambush.Enabled)
        {
            points += 8.0;
        }

        if (modes.Paratroopers.Enabled)
        {
            points += 16.0;
        }

        if (modes.Boss.Enabled)
        {
            var bossHp = modes.Boss.BossHealth.RepresentativeValue;
            var escorts = modes.Boss.EscortGuardCount.RepresentativeValue;
            var weaponBonus = modes.Boss.WeaponMode switch
            {
                RamboWeaponMode.RocketBarrage => 10.0,
                RamboWeaponMode.RocketAndRifleHybrid => 7.0,
                _ => 3.0
            };

            points += 50.0 + Math.Min(25.0, bossHp / 200.0) + weaponBonus + Math.Min(12.0, escorts * 2.5);
        }

        if (modes.Chaos.Enabled)
        {
            points += 20.0;
        }

        if (p.SmokeAndWeather.EnableNpcSmoke)
        {
            points += 3.0;
        }

        if (p.SmokeAndWeather.WeatherMode != WeatherDirectiveMode.Off)
        {
            points += 4.0;
        }

        if (p.Grenades.EnableNpcGrenades || p.Grenades.EnableNpcFlashbangSubstitute || p.Grenades.EnableSimulatedGrenadeExplosions)
        {
            points += 4.0;
        }

        var ops = p.Operations;
        if (ops.ExpeditionDrops.Enabled) points += 3.0;
        if (ops.Convoys.Enabled) points += 4.0;
        if (ops.EnemyBunkers.Enabled) points += 6.0;
        if (ops.Evacuation.Enabled) points += 12.0;
        if (ops.LandingEncounters.Enabled) points += 5.0;
        if (ops.BaseEscalation.EnablePowerBlackoutSaboteurs) points += 4.0;
        if (ops.NightStealth.EnableNightDarknessAmbush) points += 4.0;
        if (ops.NightStealth.EnableFlashlightConeOutposts) points += 2.0;
        if (p.Campaign.Nemesis.Enabled) points += 8.0;

        return Math.Max(0.0, points);
    }

    private static double CalculatePlayerMitigationPoints(CombatDirectorProfile p)
    {
        var player = p.Player;
        var mitigation = 0.0;

        var hp = player.MaxHealth.RepresentativeValue;
        mitigation += hp >= 100.0
            ? Math.Min(16.0, (hp - 100.0) / 15.0)
            : -Math.Min(10.0, (100.0 - hp) / 5.0);

        var dmgTaken = player.DamageTakenMultiplier.RepresentativeValue;
        mitigation += dmgTaken <= 1.0
            ? Math.Min(18.0, (1.0 - dmgTaken) * 28.0)
            : -Math.Min(15.0, (dmgTaken - 1.0) * 15.0);

        var dmgVsNpc = player.BulletDamageVsNpcMultiplier.RepresentativeValue;
        if (dmgVsNpc > 1.0)
        {
            mitigation += Math.Min(14.0, (dmgVsNpc - 1.0) * 8.0);
        }

        var regen = player.HealthRegenPerSecond.RepresentativeValue;
        if (regen > 0.0)
        {
            mitigation += Math.Min(8.0, regen * 2.5);
        }

        var medkitCooldown = player.MedkitCooldownSeconds.RepresentativeValue;
        if (medkitCooldown < 10.0)
        {
            mitigation += Math.Min(5.0, (10.0 - medkitCooldown) * 0.6);
        }

        var medkitHeal = player.MedkitHealAmount.RepresentativeValue;
        if (medkitHeal > 100.0)
        {
            mitigation += Math.Min(5.0, (medkitHeal - 100.0) / 25.0);
        }

        if (p.SniperRifle.Enabled)
        {
            mitigation += 4.0;
        }

        if (p.Campaign.Wingman.Enabled)
        {
            mitigation += p.Campaign.Wingman.GenderMode == WingmanGenderMode.DuoMaleAndFemale ? 8.0 : 5.0;
        }

        return mitigation;
    }
}

/// <summary>
/// Maps evaluated threat scores and profile doctrines to Section 7.2 tactical codenames and Chaos archetypes.
/// </summary>
public static class ThreatCodenameGenerator
{
    public static IReadOnlyList<string> ChaosArchetypes { get; } =
    [
        "Lone Ghost Sniper",
        "Twin Boatman Juggernauts",
        "14-Man Light Swarm",
        "Drop Ambush",
        "Surprise Rambo"
    ];

    public static string GenerateCodename(CombatDirectorProfile profile) =>
        ThreatRatingCalculator.Evaluate(profile).Codename;

    public static ThreatAssessment GenerateAssessment(CombatDirectorProfile profile) =>
        ThreatRatingCalculator.Evaluate(profile);

    public static string SelectChaosArchetype(CombatDirectorProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (profile.Modes.Boss.Enabled)
        {
            return "Surprise Rambo";
        }

        if (profile.Npc.GhostSnipers.Enabled && profile.Npc.SquadSize.RepresentativeValue <= 2.0)
        {
            return "Lone Ghost Sniper";
        }

        if (profile.Npc.BoatmanRatioPercent.RepresentativeValue >= 80.0 && profile.Npc.HealthMultiplier.RepresentativeValue >= 2.5)
        {
            return "Twin Boatman Juggernauts";
        }

        if (profile.Npc.SquadSize.RepresentativeValue >= 12.0 && profile.Npc.HealthMultiplier.RepresentativeValue <= 1.1)
        {
            return "14-Man Light Swarm";
        }

        if (profile.Modes.Paratroopers.Enabled || profile.Modes.Ambush.Enabled)
        {
            return "Drop Ambush";
        }

        return ChaosArchetypes[0];
    }

    public static string RollChaosArchetype(Random? random = null)
    {
        var rng = random ?? Random.Shared;
        return ChaosArchetypes[rng.Next(ChaosArchetypes.Count)];
    }

    internal static (string Codename, string TierRangeLabel) ResolveCodenameAndTier(int score, CombatDirectorProfile p) =>
        score switch
        {
            <= 15 => ("Sector Cadets", "0-15"),
            <= 35 => ("Outpost Skirmishers", "16-35"),
            <= 55 => (
                p.Npc.GhostSnipers.Enabled || p.Npc.SightRangeMeters.RepresentativeValue >= 190.0
                    ? "Deadeye Overwatch"
                    : "Hardened Marauders",
                "36-55"),
            <= 75 => (
                p.Modes.Paratroopers.Enabled
                    ? "Skyfall Drop Battalion"
                    : "Ironclad Shock Legion",
                "56-75"),
            <= 92 => (
                p.Modes.Paratroopers.Enabled && !p.Modes.Waves.Enabled
                    ? "Skyfall Drop Battalion"
                    : "Apex Boatman Siege",
                "76-92"),
            _ when !p.Modes.Boss.Enabled && score < 98 => ("Apex Boatman Siege", "76-97"),
            _ => ("OMEGA THREAT: PROTOCOL RAMBO", "93-100")
        };
}
