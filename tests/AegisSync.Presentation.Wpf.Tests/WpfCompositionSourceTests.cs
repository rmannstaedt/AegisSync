using System.Runtime.CompilerServices;

namespace AegisSync.Presentation.Wpf.Tests;

// Verifies WPF composition source behavior against its callers' expectations.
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
    public void AppWiresDurableUiRuntimeLogIntoControlClientAndJobList()
    {
        var app = ReadRepoFile("src/AegisSync.Presentation.Wpf/App.xaml.cs");
        var log = ReadRepoFile("src/AegisSync.Presentation.Wpf/Services/UiRuntimeLog.cs");

        Assert.Contains("UiRuntimeLog", app);
        Assert.Contains("aegissync-ui", log);
        Assert.Contains("TimeSpan.FromHours(24)", log);
        Assert.Contains("new HttpOrchestratorControlClient(orchestratorUrl, runtimeLog.Write)", app);
        Assert.Contains("RuntimeLogFilePath: runtimeLog.FilePath", app);
        Assert.Contains("new JobsListViewModel", app);
        Assert.Contains("diagnosticsLog: runtimeLog.Write", app);
    }

    [Fact]
    public void LaunchProfileUsesPreferredOrchestratorUrl()
    {
        var launchSettings = ReadRepoFile("src/AegisSync.Presentation.Wpf/Properties/launchSettings.json");

        Assert.Contains("--orchestrator-url http://127.0.0.1:9444", launchSettings);
    }

    [Fact]
    public void NewJobViewBindsReviewProgressStripToViewModelSnapshot()
    {
        var view = ReadRepoFile("src/AegisSync.Presentation.Wpf/Views/NewJobView.xaml");

        Assert.Contains("HasRunExecutionProgress", view);
        Assert.Contains("RunExecutionProgressText", view);
        Assert.Contains("RunExecutionCopyProgressText", view);
        Assert.Contains("RunExecutionVerifyProgressText", view);
        Assert.Contains("RunExecutionProgressPercent", view);
        Assert.Contains("IsRunExecutionProgressDetailsExpanded", view);
        Assert.Contains("RunExecutionProgressDetailsGlyph", view);
        Assert.Contains("ToggleRunExecutionProgressDetailsCommand", view);
        Assert.Contains("PlanTreeExpanderButtonStyle", view);
        Assert.Contains("AnimatedProgressBar.TargetValue=\"{Binding RunExecutionProgressPercent", view);
        Assert.DoesNotContain("JobExecutionProgressCalculator", view);
        Assert.DoesNotContain("JobExecutionProgressAggregator", view);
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
