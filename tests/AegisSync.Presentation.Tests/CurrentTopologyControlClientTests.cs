namespace AegisSync.Presentation.Tests;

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
    public void MasterControlClientRemainsCompatibilityAlias()
    {
        Assert.True(typeof(IOrchestratorControlClient).IsAssignableFrom(typeof(IMasterControlClient)));
    }
}
