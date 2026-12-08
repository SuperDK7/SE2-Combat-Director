using System.IO;
using SE2CombatDirector.Contracts.Campaign;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Core.Storage;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class NemesisRosterStoreTests : IDisposable
{
    private readonly string _tempDir;

    public NemesisRosterStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SE2CombatDirectorNemesisTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task SaveLoadAndResetRoster_PersistsAtomicallyAndRecoversFromCorruption()
    {
        var store = new NemesisRosterStore(_tempDir);

        var initial = await store.LoadRosterAsync();
        Assert.Empty(initial.Rivals);
        Assert.Equal(0, initial.RequisitionPoints);

        var rival = NemesisNameGenerator.CreateRival(new Random(42), initialRank: 1, playerKills: 1);
        var promoted = NemesisNameGenerator.PromoteRival(rival, killedPlayer: false, retreated: true, new Random(7));
        Assert.Equal(2, promoted.Rank);
        Assert.True(promoted.HealthPool > rival.HealthPool);
        Assert.Equal(1, promoted.TimesRetreated);

        var saved = await store.SaveRosterAsync(new NemesisRosterDocument
        {
            RequisitionPoints = -15, // negative must normalize cleanly to 0
            ActiveNemesisId = promoted.Id,
            Rivals = [promoted],
            ChronicleEntries = ["Promoted Nemesis in smoke screen retreat."]
        });

        Assert.Equal(0, saved.RequisitionPoints);
        Assert.True(File.Exists(store.RosterFilePath));

        var loaded = await store.LoadRosterAsync();
        Assert.Single(loaded.Rivals);
        Assert.Equal(promoted.DisplayLabel, loaded.Rivals[0].DisplayLabel);
        Assert.Equal(promoted.Id, loaded.ActiveNemesisId);

        // Simulate file corruption -> must return clean fallback instead of throwing
        await File.WriteAllTextAsync(store.RosterFilePath, "{corrupt-json!!!");
        var fallback = await store.LoadRosterAsync();
        Assert.Empty(fallback.Rivals);

        await store.SaveRosterAsync(new NemesisRosterDocument { RequisitionPoints = 120, Rivals = [promoted] });
        var reset = await store.ResetRosterAsync();
        Assert.Empty(reset.Rivals);
        Assert.Equal(0, reset.RequisitionPoints);
    }

    [Fact]
    public void NemesisNameGenerator_ProducesVariedTitlesArchetypesAndCapsRankAtFive()
    {
        var rival = new NemesisRecord
        {
            Name = "Vorgath",
            Title = "the Ironclad",
            Rank = 5,
            HealthPool = 5000,
            PreferredWeapon = RamboWeaponMode.RocketBarrage
        };

        var promotedMax = NemesisNameGenerator.PromoteRival(rival, killedPlayer: true, retreated: false, new Random(1));
        Assert.Equal(5, promotedMax.Rank);
        Assert.Equal(1, promotedMax.PlayerKills);
        Assert.Contains("[Rank V]", promotedMax.DisplayLabel, StringComparison.Ordinal);

        var generated = Enumerable.Range(0, 12)
            .Select(seed => NemesisNameGenerator.CreateRival(new Random(seed)))
            .ToArray();
        Assert.True(generated.Select(r => r.Name).Distinct(StringComparer.Ordinal).Count() >= 4);
        Assert.True(generated.Select(r => r.Archetype).Distinct().Count() >= 3);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
