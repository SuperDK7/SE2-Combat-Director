using System.Text.Json;
using System.Text.Json.Serialization;
using SE2CombatDirector.Contracts.Campaign;
using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.Contracts.Serialization;

/// <summary>
/// Canonical JSON serialization options and helpers shared across profile storage, loopback HTTP transport, and the companion plugin.
/// </summary>
public static class CombatJsonOptions
{
    public static JsonSerializerOptions Default { get; } = CreateOptions(writeIndented: true);

    public static JsonSerializerOptions Compact { get; } = CreateOptions(writeIndented: false);

    public static string SerializeProfile(CombatDirectorProfile profile, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return JsonSerializer.Serialize(profile, indented ? Default : Compact);
    }

    public static CombatDirectorProfile? DeserializeProfile(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        return JsonSerializer.Deserialize<CombatDirectorProfile>(json, Default);
    }

    public static string SerializeNemesisRoster(NemesisRosterDocument roster, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(roster);
        return JsonSerializer.Serialize(roster, indented ? Default : Compact);
    }

    public static NemesisRosterDocument? DeserializeNemesisRoster(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        return JsonSerializer.Deserialize<NemesisRosterDocument>(json, Default);
    }

    private static JsonSerializerOptions CreateOptions(bool writeIndented)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = writeIndented,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
