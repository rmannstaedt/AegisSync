using System.Xml.Linq;
using Xunit;

namespace AegisSync.Architecture.Tests;

// Verify project declarations too. An unused edge or an omitted project need not appear in emitted IL.
public sealed class RepositoryTests
{
    internal static string Root
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "AegisSync.slnx")))
                    return dir.FullName;
            throw new InvalidOperationException("The architecture suite requires the source checkout.");
        }
    }

    [Fact]
    public void AllProductionProjectsAreAccountedFor()
    {
        var solution = XDocument.Load(Path.Combine(Root, "AegisSync.slnx")).Descendants("Project")
            .Select(node => Path.GetFullPath(node.Attribute("Path")!.Value, Root)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var projects = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(file => !file.EndsWith("_wpftmp.csproj", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.NotEmpty(projects);
        foreach (var file in projects)
        {
            Assert.Contains(file, solution);
            string owner = Path.GetFileNameWithoutExtension(file);
            Assert.True(LayerPolicy.Known(owner), $"Assign a layer to {owner}.");
            foreach (var reference in XDocument.Load(file).Descendants("ProjectReference"))
            {
                string dependency = Path.GetFileNameWithoutExtension(reference.Attribute("Include")!.Value.Replace('\\', '/'));
                Assert.True(LayerPolicy.Allows(owner, dependency), $"Forbidden reference {owner} -> {dependency}");
            }
        }
        Assert.Contains(Path.Combine(Root, "tests", "AegisSync.Architecture.Tests",
            "AegisSync.Architecture.Tests.csproj"), solution);
    }

    [Fact]
    public void ProductionBuildsLoadTheRulesAsAnAnalyzerOnly()
    {
        var targets = XDocument.Load(Path.Combine(Root, "src", "Directory.Build.targets"));
        var rule = Assert.Single(targets.Descendants("ProjectReference"),
            x => x.Attribute("Include")?.Value.EndsWith("/AegisSync.Architecture.csproj") == true);
        Assert.Equal("Analyzer", rule.Attribute("OutputItemType")?.Value);
        Assert.Equal("false", rule.Attribute("ReferenceOutputAssembly")?.Value);
        Assert.Equal("all", rule.Attribute("PrivateAssets")?.Value);
    }
}
