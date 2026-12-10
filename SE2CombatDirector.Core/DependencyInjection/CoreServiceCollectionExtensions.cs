using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SE2CombatDirector.Core.Bridge;
using SE2CombatDirector.Core.Launch;
using SE2CombatDirector.Core.Storage;

namespace SE2CombatDirector.Core.DependencyInjection;

/// <summary>
/// Registers SE2 Combat Director core application services via dependency injection.
/// </summary>
public static class CoreServiceCollectionExtensions
{
    public static IServiceCollection AddCombatDirectorCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IProfileStore>(static sp =>
            new ProfileStore(sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<INemesisRosterStore>(static _ => new NemesisRosterStore());
        services.TryAddSingleton<IAppUserSettingsStore>(static _ => new FileAppUserSettingsStore());
        services.TryAddSingleton<IBridgeSessionTokenReader>(static _ => new FileBridgeSessionTokenReader());
        services.TryAddSingleton<ILaunchSessionTokenStore>(static sp =>
            new FileLaunchSessionTokenStore(sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<ICombatBridgeClient>(static sp =>
            new CombatBridgeClient(
                sessionTokenReader: sp.GetRequiredService<IBridgeSessionTokenReader>(),
                launchSessionTokenStore: sp.GetRequiredService<ILaunchSessionTokenStore>()));
        services.TryAddSingleton<IProcessLauncher, SystemProcessLauncher>();
        services.TryAddSingleton<ICompanionPluginRegistry>(static _ => new FileCompanionPluginRegistry());
        services.TryAddSingleton<ISe2ProcessDetector, SystemSe2ProcessDetector>();
        services.TryAddSingleton<IBridgeLaunchHandoffStore>(static sp =>
            new FileBridgeLaunchHandoffStore(sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<ISe2LauncherService>(static sp =>
            new Se2LauncherService(
                sp.GetRequiredService<IProcessLauncher>(),
                handoffStore: sp.GetRequiredService<IBridgeLaunchHandoffStore>(),
                launchSessionTokenStore: sp.GetRequiredService<ILaunchSessionTokenStore>(),
                companionPluginRegistry: sp.GetRequiredService<ICompanionPluginRegistry>(),
                processDetector: sp.GetRequiredService<ISe2ProcessDetector>()));

        return services;
    }
}
