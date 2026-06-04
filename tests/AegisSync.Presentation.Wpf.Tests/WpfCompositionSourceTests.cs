using System.Runtime.CompilerServices;

namespace AegisSync.Presentation.Wpf.Tests;

public sealed class WpfCompositionSourceTests
{
    [Fact]
    public void AppRegistersOrchestratorControlClientWithoutLegacyUrlAlias()
    {
        var app = ReadRepoFile("src/AegisSync.Presentation.Wpf/App.xaml.cs");

        Assert.Contains("--orchestrator-url", app);
        Assert.DoesNotContain("--" + "mas" + "ter-url", app);
        Assert.Contains("IOrchestratorControlClient", app);
        Assert.Contains("IOrchestratorControlClient", app);
        Assert.Contains("HttpOrchestratorControlClient", app);
    }

    [Fact]
    public void LaunchProfileUsesPreferredOrchestratorUrl()
    {
        var launchSettings = ReadRepoFile("src/AegisSync.Presentation.Wpf/Properties/launchSettings.json");

        Assert.Contains("--orchestrator-url http://127.0.0.1:9444", launchSettings);
    }

    private static string ReadRepoFile(string relativePath, [CallerFilePath] string callerFilePath = "")
    {
        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
        var starts = new[]
        {
            Directory.GetCurrentDirectory(),
            AppContext.BaseDirectory,
            Path.GetDirectoryName(callerFilePath) ?? ""
        };
        foreach (var start in starts.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            for (var directory = new DirectoryInfo(start);
                 directory is not null;
                 directory = directory.Parent)
            {
                var path = Path.Combine(directory.FullName, normalized);
                if (File.Exists(path))
                    return File.ReadAllText(path);
            }
        }

        throw new FileNotFoundException($"Could not locate repository file '{relativePath}'.");
    }
}
