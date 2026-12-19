namespace AegisSync.Presentation.Tests;

// Verifies current topology control client behavior against its callers' expectations.
public sealed class CurrentTopologyControlClientTests
{
    [Theory]
    [InlineData(typeof(ServiceStatusViewModel), typeof(IHealthClient))]
    [InlineData(typeof(JobsListViewModel), typeof(IJobsClient))]
    [InlineData(typeof(JobDetailsViewModel), typeof(IJobDetailsClient))]
    [InlineData(typeof(NewJobWizardViewModel), typeof(IReviewClient))]
    [InlineData(typeof(WizardTasksViewModel), typeof(ITaskListClient))]
    [InlineData(typeof(ProfilesViewModel), typeof(IProfileClient))]
    [InlineData(typeof(ProfileEditorViewModel), typeof(IProfileClient))]
    [InlineData(typeof(ReportsListViewModel), typeof(IReportsClient))]
    [InlineData(typeof(SettingsViewModel), typeof(ISettingsClient))]
    public void ViewModelsUseOnlyTheirOrchestratorRole(Type viewModelType, Type role)
    {
        Assert.True(role.IsAssignableFrom(typeof(IOrchestratorControlClient)));
        var parameters = viewModelType.GetConstructors().SelectMany(ctor => ctor.GetParameters()).ToArray();
        Assert.Contains(parameters, parameter => parameter.ParameterType == role);
        Assert.DoesNotContain(parameters, parameter => parameter.ParameterType == typeof(IOrchestratorControlClient));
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
