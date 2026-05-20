namespace AegisSync.Presentation.Tests;

public sealed class NewJobWizardViewModelTests
{
    [Fact]
    public void Next_AdvancesStepsThroughSubmit()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient());
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        vm.Next(); Assert.Equal(WizardStep.Preflight, vm.CurrentStep);
        vm.Next(); Assert.Equal(WizardStep.Compare, vm.CurrentStep);
        vm.Next(); Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        vm.Next(); Assert.Equal(WizardStep.Submit, vm.CurrentStep);
        Assert.False(vm.CanGoNext);
    }

    [Fact]
    public void Back_WalksFromSubmitToPairs()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient())
        {
            CurrentStep = WizardStep.Submit
        };
        vm.Back(); Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        vm.Back(); Assert.Equal(WizardStep.Compare, vm.CurrentStep);
        vm.Back(); Assert.Equal(WizardStep.Preflight, vm.CurrentStep);
        vm.Back(); Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        Assert.False(vm.CanGoBack);
    }

    [Fact]
    public async Task Submit_RequiresPlanAndEndpointJobsFolder()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient())
        {
            CurrentStep = WizardStep.Submit
        };
        Assert.False(vm.CanSubmit);

        vm.PlanPath = @"C:\plan.json";
        Assert.False(vm.CanSubmit);

        vm.EndpointJobsFolder = @"H:\AegisSyncJobs";
        Assert.True(vm.CanSubmit);

        await vm.SubmitAsync();
        Assert.NotNull(vm.LastSubmittedRunId);
    }

    [Fact]
    public async Task Submit_PostsSubmitDtoToClient()
    {
        var client = new FakeMasterControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            CurrentStep = WizardStep.Submit,
            PlanPath = @"C:\plan.json",
            EndpointJobsFolder = @"H:\AegisSyncJobs"
        };
        await vm.SubmitAsync();
        var sent = Assert.Single(client.Submissions);
        Assert.Equal(@"C:\plan.json", sent.PlanPath);
        Assert.Equal(@"H:\AegisSyncJobs", sent.EndpointJobsFolder);
    }
}
