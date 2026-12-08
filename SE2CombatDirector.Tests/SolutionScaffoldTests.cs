using Microsoft.Extensions.DependencyInjection;
using SE2CombatDirector.App.ViewModels;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Core.Bridge;
using SE2CombatDirector.Core.Launch;
using SE2CombatDirector.Core.Storage;
using Xunit;

namespace SE2CombatDirector.Tests;

[Collection(ProcessEnvironmentCollection.Name)]
public sealed class SolutionScaffoldTests
{
    [Fact]
    public void BridgeProtocolConstants_MatchConfiguredLoopbackContract()
    {
        Assert.Equal("127.0.0.1", BridgeProtocolConstants.LoopbackHost);
        Assert.Equal(58422, BridgeProtocolConstants.DefaultPort);
        Assert.Equal("SE2_COMBAT_DIRECTOR_PORT", BridgeProtocolConstants.PortEnvironmentVariable);
        Assert.Equal("SE2_COMBAT_DIRECTOR_TOKEN", BridgeProtocolConstants.TokenEnvironmentVariable);
        Assert.Equal("SE2 Combat Director", BridgeProtocolConstants.AppDataFolderName);
        Assert.Equal("active-profile.json", BridgeProtocolConstants.ActiveProfileFileName);
        Assert.False(BridgeProtocolConstants.IsNpcFragSubstituteSupported);
    }

    [Fact]
    public void AppCompositionRoot_ResolvesCoreServicesAndMainWindowViewModel()
    {
        var services = new ServiceCollection();
        SE2CombatDirector.App.App.ConfigureServices(services);

        using var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredService<IProfileStore>();
        var client = provider.GetRequiredService<ICombatBridgeClient>();
        var launcher = provider.GetRequiredService<ISe2LauncherService>();
        var viewModel = provider.GetRequiredService<MainWindowViewModel>();

        Assert.NotNull(store);
        Assert.NotNull(client);
        Assert.NotNull(launcher);
        Assert.Equal("SE2 Combat Director", viewModel.Title);
        Assert.Contains("127.0.0.1:58422", viewModel.StatusMessage, StringComparison.Ordinal);
    }
}
