using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.Contracts.Campaign;

/// <summary>
/// Persistent Nemesis rival profile stored externally under
/// <c>%LocalAppData%\SE2 Combat Director\nemesis-roster.json</c> (Decision D7-6; zero world-save poisoning).
/// </summary>
public sealed record NemesisRecord
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public string Name { get; init; } = "Vorgath";

    public string Title { get; init; } = "the Ironclad";

    public int Rank { get; init; } = 1;

    public NemesisArchetype Archetype { get; init; } = NemesisArchetype.IroncladJuggernaut;

    public IReadOnlyList<string> Traits { get; init; } = ["Armored Plating"];

    public double HealthPool { get; init; } = 2800.0;

    public RamboWeaponMode PreferredWeapon { get; init; } = RamboWeaponMode.HeavyRifle;

    public int PlayerKills { get; init; }

    public int TimesRetreated { get; init; }

    public bool IsDefeated { get; init; }

    public DateTimeOffset LastSeenUtc { get; init; } = DateTimeOffset.UtcNow;

    public string DisplayLabel => $"{Name} {Title} [Rank {ToRoman(Rank)}]";

    private static string ToRoman(int rank) => Math.Clamp(rank, 1, 5) switch
    {
        1 => "I",
        2 => "II",
        3 => "III",
        4 => "IV",
        _ => "V"
    };
}

/// <summary>
/// Root document for <c>nemesis-roster.json</c> tracking active/defeated rivals, Requisition Points, and campaign log.
/// </summary>
public sealed record NemesisRosterDocument
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public int RequisitionPoints { get; init; }

    public string? ActiveNemesisId { get; init; }

    public IReadOnlyList<NemesisRecord> Rivals { get; init; } = [];

    public IReadOnlyList<string> ChronicleEntries { get; init; } = [];
}

/// <summary>
/// Deterministic/seeded procedural generator for recurring Nemesis rival names, titles, archetypes, and traits.
/// </summary>
public static class NemesisNameGenerator
{
    private static readonly string[] FirstNames =
    [
        "Vorgath",
        "Kaelen",
        "Senna",
        "Drak",
        "Malakor",
        "Rhea",
        "Tarek",
        "Vespera",
        "Orin",
        "Zarek",
        "Kora",
        "Soren"
    ];

    private static readonly string[] Titles =
    [
        "the Ironclad",
        "Void-Stalker",
        "the Unbroken",
        "Ash-Bringer",
        "Grid-Breaker",
        "the Relentless",
        "Night-Reaper",
        "Siege-Master",
        "the Scarred",
        "Star-Corsair"
    ];

    private static readonly string[] TraitsPool =
    [
        "Armored Plating",
        "Smoke-Screen Tactician",
        "Overclocked Rifling",
        "Night-Optics Visor",
        "Adrenaline Surge",
        "Anti-Turret Saboteur",
        "Rapid Reloader",
        "Battlefield Commander"
    ];

    public static NemesisRecord CreateRival(Random? random = null, int initialRank = 1, int? playerKills = null, int? timesRetreated = null)
    {
        var rng = random ?? Random.Shared;
        var rank = Math.Clamp(initialRank, 1, 5);
        var archetype = (NemesisArchetype)rng.Next(Enum.GetValues<NemesisArchetype>().Length);
        var name = FirstNames[rng.Next(FirstNames.Length)];
        var title = Titles[rng.Next(Titles.Length)];

        var traits = new List<string>();
        var traitCount = Math.Clamp(1 + (rank / 2), 1, 3);
        while (traits.Count < traitCount)
        {
            var candidate = TraitsPool[rng.Next(TraitsPool.Length)];
            if (!traits.Contains(candidate, StringComparer.Ordinal))
            {
                traits.Add(candidate);
            }
        }

        var preferredWeapon = archetype switch
        {
            NemesisArchetype.PyroRocketeer => RamboWeaponMode.RocketAndRifleHybrid,
            NemesisArchetype.ShockCommander => RamboWeaponMode.RocketBarrage,
            _ => RamboWeaponMode.HeavyRifle
        };

        var baseHp = archetype == NemesisArchetype.IroncladJuggernaut ? 3400.0 : 2400.0;
        var healthPool = Math.Round(baseHp * (1.0 + ((rank - 1) * 0.25)), 0);

        return new NemesisRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Title = title,
            Rank = rank,
            Archetype = archetype,
            Traits = traits,
            HealthPool = healthPool,
            PreferredWeapon = preferredWeapon,
            PlayerKills = Math.Max(0, playerKills ?? 0),
            TimesRetreated = Math.Max(0, timesRetreated ?? 0),
            IsDefeated = false,
            LastSeenUtc = DateTimeOffset.UtcNow
        };
    }

    public static NemesisRecord PromoteRival(NemesisRecord existing, bool killedPlayer, bool retreated, Random? random = null)
    {
        ArgumentNullException.ThrowIfNull(existing);
        var rng = random ?? Random.Shared;
        var nextRank = Math.Clamp(existing.Rank + 1, 1, 5);
        var nextTraits = new List<string>(existing.Traits);
        if (nextTraits.Count < 4)
        {
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var candidate = TraitsPool[rng.Next(TraitsPool.Length)];
                if (!nextTraits.Contains(candidate, StringComparer.Ordinal))
                {
                    nextTraits.Add(candidate);
                    break;
                }
            }
        }

        return existing with
        {
            Rank = nextRank,
            Traits = nextTraits,
            HealthPool = Math.Round(existing.HealthPool * 1.25, 0),
            PlayerKills = existing.PlayerKills + (killedPlayer ? 1 : 0),
            TimesRetreated = existing.TimesRetreated + (retreated ? 1 : 0),
            IsDefeated = false,
            LastSeenUtc = DateTimeOffset.UtcNow
        };
    }
}
