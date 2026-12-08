using System.IO;
using SE2CombatDirector.App;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Core.Launch;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class ArchitectureComplianceTests
{
    [Fact]
    public void SolutionAssemblies_HaveZeroKeenVragerOrGame2References()
    {
        var assemblies = new[]
        {
            typeof(BridgeProtocolConstants).Assembly,
            typeof(Se2LauncherService).Assembly,
            typeof(MainWindow).Assembly,
            typeof(ArchitectureComplianceTests).Assembly
        };

        foreach (var assembly in assemblies)
        {
            var referencedNames = assembly.GetReferencedAssemblies()
                .Select(a => a.Name ?? string.Empty)
                .ToArray();

            Assert.DoesNotContain(
                referencedNames,
                name => name.Contains("VRage", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Game2", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Keen", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void RepositoryRoot_ContainsRequiredPackagingDocsAndScripts()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SE2CombatDirector.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        Assert.True(File.Exists(Path.Combine(dir.FullName, "README.md")));
        Assert.True(File.Exists(Path.Combine(dir.FullName, "LICENSE")));
        Assert.True(File.Exists(Path.Combine(dir.FullName, "Launch-SE2-WithCombatDirector.ps1")));
        Assert.True(File.Exists(Path.Combine(dir.FullName, "Package-CombatDirector.ps1")));
    }
}
