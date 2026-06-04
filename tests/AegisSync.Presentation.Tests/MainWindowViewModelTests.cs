namespace AegisSync.Presentation.Tests;

public sealed class MainWindowViewModelTests
{
    [Theory]
    [InlineData(WizardStep.Preflight)]
    [InlineData(WizardStep.Compare)]
    [InlineData(WizardStep.PlanReview)]
    [InlineData(WizardStep.Submit)]
    public async Task TryNavigateToJobsForWindowClose_FocusedRunShell_ReturnsToJobs(WizardStep step)
    {
        var client = new FakeOrchestratorControlClient();
        var vm = CreateViewModel(client);
        vm.CurrentPage = AppPage.NewJob;
        vm.NewJob.CurrentStep = step;

        var handled = await vm.TryNavigateToJobsForWindowCloseAsync();

        Assert.True(handled);
        Assert.Equal(AppPage.Jobs, vm.CurrentPage);
    }

    [Fact]
    public async Task TryNavigateToJobsForWindowClose_JobsPage_DoesNotInterceptClose()
    {
        var vm = CreateViewModel(new FakeOrchestratorControlClient());
        vm.CurrentPage = AppPage.Jobs;

        var handled = await vm.TryNavigateToJobsForWindowCloseAsync();

        Assert.False(handled);
        Assert.Equal(AppPage.Jobs, vm.CurrentPage);
    }

    [Fact]
    public async Task TryNavigateToJobsForWindowClose_NewJobPairsStep_DoesNotInterceptClose()
    {
        var vm = CreateViewModel(new FakeOrchestratorControlClient());
        vm.CurrentPage = AppPage.NewJob;
        vm.NewJob.CurrentStep = WizardStep.Pairs;

        var handled = await vm.TryNavigateToJobsForWindowCloseAsync();

        Assert.False(handled);
        Assert.Equal(AppPage.NewJob, vm.CurrentPage);
    }

    private static MainWindowViewModel CreateViewModel(FakeOrchestratorControlClient client)
    {
        var wizardTasks = new WizardTasksViewModel(client);
        var jobDetails = new JobDetailsViewModel(client);
        return new MainWindowViewModel(
            new ServiceStatusViewModel(client),
            new JobsListViewModel(client, jobDetails, wizardTasks: wizardTasks),
            jobDetails,
            new NewJobWizardViewModel(client),
            wizardTasks,
            new ProfilesViewModel(client, new ProfileEditorViewModel(client), wizardTasks),
            new ReportsListViewModel(client),
            new SettingsViewModel(client));
    }
}
