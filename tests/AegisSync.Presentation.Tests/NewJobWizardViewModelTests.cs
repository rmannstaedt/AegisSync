namespace AegisSync.Presentation.Tests;

public sealed class NewJobWizardViewModelTests
{
    [Fact]
    public void CanGoNext_FromPairs_IsFalseUntilLeftAndRightProvided()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient());
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        Assert.False(vm.CanGoNext);

        vm.PairsStep.LeftPath = @"C:\Source";
        Assert.False(vm.CanGoNext);

        vm.PairsStep.RightPath = @"H:\Dest";
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public async Task NextAsync_FromPairs_RunsPreflightAndStaysOnPreflightUntilNoErrors()
    {
        var client = new FakeMasterControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto(
                [new PreflightIssueDto("Error", "TEST", "boom", null)])
        };
        var vm = new NewJobWizardViewModel(client);
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.PairsStep.RightPath = @"H:\Dest";

        await vm.NextAsync();

        Assert.Equal(WizardStep.Preflight, vm.CurrentStep);
        Assert.Single(client.PreflightCalls);
        Assert.False(vm.CanGoNext);   // gated by Error
        Assert.Equal(1, vm.PreflightStep.ErrorCount);
    }

    [Fact]
    public async Task NextAsync_FromPreflight_RunsCompare_AndAdvancesPlanPath()
    {
        var client = new FakeMasterControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto([]),
            PlanResultFactory = req => new PlanResultDto(
                PlanPath: @"C:\scratch\out.plan.json",
                LeftRoot: "L", RightRoot: "R",
                SyncMode: req.SyncMode, CompareMode: req.CompareMode,
                TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Verify: 0, Report: 0,
                TotalCopyBytes: 1024,
                Actions:
                [
                    new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 100),
                    new PlanActionDto("act-0002", "b.bin", "CopyNew", "OnlyInLeft", 200),
                    new PlanActionDto("act-0003", "c.bin", "CopyNew", "OnlyInLeft", 724)
                ])
        };
        var vm = new NewJobWizardViewModel(client);
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.PairsStep.RightPath = @"H:\Dest";

        await vm.NextAsync();   // Pairs → Preflight
        Assert.Equal(WizardStep.Preflight, vm.CurrentStep);
        Assert.True(vm.CanGoNext);

        await vm.NextAsync();   // Preflight → Compare (which runs scan+plan)
        Assert.Equal(WizardStep.Compare, vm.CurrentStep);
        Assert.Equal(2, client.ScanCalls.Count);
        Assert.Single(client.PlanCalls);
        Assert.Equal(@"C:\scratch\out.plan.json", vm.PlanPath);
        Assert.Equal(3, vm.PlanReviewStep.Actions.Count);
    }

    [Fact]
    public void Back_FromCompare_ClearsPlanPath_AndResetsCompareStep()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient())
        {
            CurrentStep = WizardStep.Compare,
            PlanPath = @"C:\scratch\out.plan.json"
        };
        vm.Back();
        Assert.Equal(WizardStep.Preflight, vm.CurrentStep);
        Assert.Null(vm.PlanPath);
        Assert.False(vm.CompareStep.HasResult);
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

    [Fact]
    public async Task RefreshProfiles_PopulatesAvailableProfiles()
    {
        var client = new FakeMasterControlClient();
        client.Profiles.Add(new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2));
        client.Profiles.Add(new ProfileSummaryDto("photos", @"C:\profiles\photos.profile.json", "p2", "Photos", 1));

        var vm = new NewJobWizardViewModel(client);
        await vm.RefreshProfilesAsync();

        Assert.Equal(2, vm.PairsStep.AvailableProfiles.Count);
    }

    [Fact]
    public async Task ApplyProfile_LoadsFirstPairIntoPairsStep()
    {
        var client = new FakeMasterControlClient();
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "ReportOnly", "LeaveUnresolved")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(new ProfileSummaryDto("backup", "p", "p1", "Backup", 1));

        Assert.Equal(@"D:\Photos", vm.PairsStep.LeftPath);
        Assert.Equal(@"H:\Backup\Photos", vm.PairsStep.RightPath);
        Assert.Equal(SyncMode.OneWayLeftToRight, vm.PairsStep.SyncMode);
        Assert.Equal(CompareMode.Checksum, vm.PairsStep.CompareMode);
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public async Task SelectingProfile_LoadsItsFirstPairIntoPairsStep()
    {
        var client = new FakeMasterControlClient();
        var summary = new ProfileSummaryDto("backup", "p", "p1", "Backup", 1);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "ReportOnly", "LeaveUnresolved")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        vm.PairsStep.SelectedProfile = summary;
        await Task.Delay(50);

        Assert.Equal(@"D:\Photos", vm.PairsStep.LeftPath);
        Assert.Equal(@"H:\Backup\Photos", vm.PairsStep.RightPath);
        Assert.True(vm.CanGoNext);
    }
}
