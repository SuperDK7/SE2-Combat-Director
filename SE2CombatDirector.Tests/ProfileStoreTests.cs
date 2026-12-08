using System.IO;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Core.Storage;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class ProfileStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly FixedTimeProvider _timeProvider;
    private readonly ProfileStore _store;

    public ProfileStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SE2CombatDirectorTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _timeProvider = new FixedTimeProvider(new DateTimeOffset(2026, 12, 5, 14, 0, 0, TimeSpan.Zero));
        _store = new ProfileStore(_timeProvider, _tempDir);
    }

    [Fact]
    public void DefaultConstructor_PointsToLocalAppDataFolder_PerD8()
    {
        var defaultStore = new ProfileStore();
        Assert.EndsWith(Path.Combine(BridgeProtocolConstants.AppDataFolderName, BridgeProtocolConstants.ActiveProfileFileName),
            defaultStore.ActiveProfilePath,
            StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(Path.Combine(BridgeProtocolConstants.AppDataFolderName, BridgeProtocolConstants.PresetsFolderName),
            defaultStore.PresetsDirectoryPath,
            StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(Path.Combine(BridgeProtocolConstants.AppDataFolderName, BridgeProtocolConstants.LogsFolderName),
            defaultStore.LogsDirectoryPath,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MissingActiveProfile_ReturnsVanillaStandard()
    {
        var strict = await _store.LoadActiveProfileAsync();
        var outcome = await _store.TryLoadActiveProfileAsync();

        Assert.Equal(BuiltInCombatPresets.VanillaStandard, strict);
        Assert.False(outcome.FileExisted);
        Assert.False(outcome.UsedFallback);
        Assert.Equal(BuiltInCombatPresets.VanillaStandard, outcome.Profile);
    }

    [Fact]
    public async Task SaveAndLoadActiveProfile_SanitizesStampsTimestampAndWritesAtomically()
    {
        var input = BuiltInCombatPresets.GhostReconOverwatch with
        {
            Grenades = new GrenadeSettings { EnableNpcFragSubstitute = true },
            Safety = new SafetyGuardSettings { MaxActivePluginNpcs = 120 }
        };

        var saved = await _store.SaveActiveProfileAsync(input);
        var loaded = await _store.LoadActiveProfileAsync();

        Assert.Equal(_timeProvider.GetUtcNow(), saved.LastModifiedUtc);
        Assert.False(saved.Grenades.EnableNpcFragSubstitute);
        Assert.Equal(BridgeProtocolConstants.MaxActiveNpcCap, saved.Safety.MaxActivePluginNpcs);
        Assert.Equal(saved, loaded);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public async Task CorruptActiveProfile_ThrowsOnStrictLoad_AndFallsBackSafelyOnTryLoad()
    {
        await File.WriteAllTextAsync(_store.ActiveProfilePath, "{ not-valid-json ");

        await Assert.ThrowsAsync<InvalidDataException>(() => _store.LoadActiveProfileAsync());

        var outcome = await _store.TryLoadActiveProfileAsync();
        Assert.True(outcome.FileExisted);
        Assert.True(outcome.UsedFallback);
        Assert.NotNull(outcome.WarningMessage);
        Assert.Equal(BuiltInCombatPresets.VanillaStandard, outcome.Profile);
    }

    [Fact]
    public async Task CustomPresets_SupportSaveListLoadDeleteAndRejectPathTraversal()
    {
        var custom = BuiltInCombatPresets.BoatmanShockBattalion with
        {
            PresetId = "My Shock Preset",
            ProfileName = "My Shock Preset"
        };

        var saved = await _store.SaveCustomPresetAsync(custom);
        Assert.Equal("my-shock-preset", saved.PresetId);

        var listed = await _store.ListCustomPresetsAsync();
        Assert.Single(listed);
        Assert.Equal("my-shock-preset", listed[0].PresetId);

        var loaded = await _store.LoadCustomPresetAsync("my-shock-preset");
        Assert.NotNull(loaded);
        Assert.Equal(saved, loaded);

        var deleted = await _store.DeleteCustomPresetAsync("my-shock-preset");
        Assert.True(deleted);
        Assert.False(await _store.DeleteCustomPresetAsync("my-shock-preset"));
        Assert.Null(await _store.LoadCustomPresetAsync("my-shock-preset"));

        await Assert.ThrowsAsync<ArgumentException>(() => _store.SaveCustomPresetAsync(custom, "../escape"));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.LoadCustomPresetAsync(@"sub\dir"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
