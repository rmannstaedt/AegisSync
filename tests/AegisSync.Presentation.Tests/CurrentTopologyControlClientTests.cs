namespace AegisSync.Presentation.Tests;

// Verifies current topology control client behavior against its callers' expectations.
public sealed class CurrentTopologyControlClientTests
{
    [Theory]
    [InlineData(typeof(ServiceStatusViewModel))]
    [InlineData(typeof(JobsListViewModel))]
    [InlineData(typeof(JobDetailsViewModel))]
    [InlineData(typeof(NewJobWizardViewModel))]
    [InlineData(typeof(WizardTasksViewModel))]
    [InlineData(typeof(ProfilesViewModel))]
    [InlineData(typeof(ProfileEditorViewModel))]
    [InlineData(typeof(ReportsListViewModel))]
    [InlineData(typeof(SettingsViewModel))]
    public void ViewModelsDependOnOrchestratorControlClient(Type viewModelType)
    {
        var dependsOnOrchestratorControlClient = viewModelType
            .GetConstructors()
            .Any(ctor => ctor.GetParameters()
                .Any(parameter => parameter.ParameterType == typeof(IOrchestratorControlClient)));

        Assert.True(
            dependsOnOrchestratorControlClient,
            $"{viewModelType.Name} should depend on IOrchestratorControlClient at the UI control boundary.");
    }

    [Fact]
    public void LegacyControlClientCompatibilityAliasIsRemoved()
    {
        var source = ReadRepoFile("src/AegisSync.Application/Ports/IOrchestratorControlClient.cs");

        Assert.DoesNotContain("I" + "Mas" + "terControlClient", source);
    }

    private static string ReadRepoFile(string relativePath)
    {
        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
        var configuredRoot = Environment.GetEnvironmentVariable("AEGISSYNC_REPO_ROOT");
        if (!string.IsNullOrWhiteSpace(configuredRoot))
        {
            var configuredPath = Path.Combine(configuredRoot, normalized);
            if (File.Exists(configuredPath))
                return File.ReadAllText(configuredPath);
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, normalized);
            if (File.Exists(path))
                return File.ReadAllText(path);
        }

        throw new FileNotFoundException($"Could not locate repository file '{relativePath}'.");
    }
}
