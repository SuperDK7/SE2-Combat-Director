using System.IO;
using Microsoft.Extensions.DependencyInjection;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Protocol;
using SE2CombatDirector.Core.DependencyInjection;
using SE2CombatDirector.Core.Launch;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class BridgeLaunchHandoffStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly MutableTimeProvider _clock;
    private readonly FileBridgeLaunchHandoffStore _store;

    public BridgeLaunchHandoffStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SE2CombatDirectorHandoffTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 5, 19, 0, 0, TimeSpan.Zero));
        _store = new FileBridgeLaunchHandoffStore(_clock, _tempDir);
    }

    [Fact]
    public void DefaultConstructor_PointsToLocalAppDataHandoffPath()
    {
        var defaultStore = new FileBridgeLaunchHandoffStore();
        Assert.EndsWith(
            Path.Combine(BridgeProtocolConstants.AppDataFolderName, BridgeProtocolConstants.LaunchHandoffFileName),
            defaultStore.HandoffFilePath,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WriteAndConsumeFreshHandoff_ReturnsPayloadAndDeletesFile()
    {
        _store.WriteHandoff(58422, "ABCDEF0123456789");
        Assert.True(File.Exists(_store.HandoffFilePath));

        _clock.Advance(TimeSpan.FromSeconds(10));
        var consumed = _store.TryConsumeFreshHandoff();

        Assert.NotNull(consumed);
        Assert.Equal(58422, consumed.Port);
        Assert.Equal("ABCDEF0123456789", consumed.BearerToken);
        Assert.False(File.Exists(_store.HandoffFilePath));
        Assert.Null(_store.TryConsumeFreshHandoff());
    }

    [Fact]
    public void TryConsumeFreshHandoff_RejectsExpiredPayloadAndDeletesFile()
    {
        _store.WriteHandoff(58422, "EXPIREDTOKEN1234");
        _clock.Advance(TimeSpan.FromSeconds(BridgeProtocolConstants.LaunchHandoffMaxAgeSeconds + 5));

        var consumed = _store.TryConsumeFreshHandoff();

        Assert.Null(consumed);
        Assert.False(File.Exists(_store.HandoffFilePath));
    }

    [Fact]
    public void TryConsumeFreshHandoff_RejectsMalformedJsonAndDeletesFile()
    {
        File.WriteAllText(_store.HandoffFilePath, "{ not valid json");

        var consumed = _store.TryConsumeFreshHandoff();

        Assert.Null(consumed);
        Assert.False(File.Exists(_store.HandoffFilePath));
    }

    [Fact]
    public void WriteHandoff_RejectsInvalidPortOrWhitespaceToken()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _store.WriteHandoff(0, "VALIDTOKEN"));
        Assert.Throws<ArgumentOutOfRangeException>(() => _store.WriteHandoff(70000, "VALIDTOKEN"));
        Assert.Throws<ArgumentException>(() => _store.WriteHandoff(58422, "bad token"));
        Assert.Throws<ArgumentException>(() => _store.WriteHandoff(58422, "   "));
        Assert.False(File.Exists(_store.HandoffFilePath));
    }

    [Fact]
    public void DiRegistration_ResolvesHandoffStoreAndLauncher()
    {
        var services = new ServiceCollection();
        services.AddCombatDirectorCore();
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IBridgeLaunchHandoffStore>());
        Assert.NotNull(provider.GetRequiredService<ILaunchSessionTokenStore>());
        Assert.NotNull(provider.GetRequiredService<ISe2LauncherService>());
    }

    [Fact]
    public void LaunchSessionStore_DefaultConstructor_PointsToLocalAppDataLaunchSessionPath()
    {
        var defaultStore = new FileLaunchSessionTokenStore();
        Assert.EndsWith(
            Path.Combine(BridgeProtocolConstants.AppDataFolderName, BridgeProtocolConstants.LaunchSessionFileName),
            defaultStore.SessionFilePath,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LaunchSessionStore_PersistsBeyond180Seconds_AndFiltersByPort()
    {
        var sessionStore = new FileLaunchSessionTokenStore(_clock, _tempDir);
        sessionStore.SaveSession(58422, "LONG_PLAY_SESSION_TOKEN");
        Assert.True(File.Exists(sessionStore.SessionFilePath));

        _clock.Advance(TimeSpan.FromHours(5));
        var read = sessionStore.TryReadSession(58422);

        Assert.NotNull(read);
        Assert.Equal(58422, read.Port);
        Assert.Equal("LONG_PLAY_SESSION_TOKEN", read.BearerToken);
        Assert.Null(sessionStore.TryReadSession(58499));

        sessionStore.ClearSession();
        Assert.False(File.Exists(sessionStore.SessionFilePath));
        Assert.Null(sessionStore.TryReadSession(58422));
    }

    [Fact]
    public void LaunchSessionStore_RejectsInvalidInputsAndMalformedJson()
    {
        var sessionStore = new FileLaunchSessionTokenStore(_clock, _tempDir);
        Assert.Throws<ArgumentOutOfRangeException>(() => sessionStore.SaveSession(0, "VALIDTOKEN"));
        Assert.Throws<ArgumentException>(() => sessionStore.SaveSession(58422, "bad token"));
        Assert.Throws<ArgumentException>(() => sessionStore.SaveSession(58422, "   "));

        File.WriteAllText(sessionStore.SessionFilePath, "{ bad json");
        Assert.Null(sessionStore.TryReadSession(58422));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }
}
