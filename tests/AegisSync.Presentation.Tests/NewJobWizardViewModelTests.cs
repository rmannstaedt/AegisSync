namespace AegisSync.Presentation.Tests;

public sealed class NewJobWizardViewModelTests
{
    [Fact]
    public void CanGoNext_FromPairs_IsFalseUntilNameLeftAndRightProvided()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient());
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        Assert.False(vm.CanGoNext);

        vm.JobName = "Photos";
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
        vm.JobName = "Photos";
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.PairsStep.RightPath = @"H:\Dest";

        await vm.NextAsync();

        Assert.Equal(WizardStep.Preflight, vm.CurrentStep);
        Assert.Equal("Prepare", vm.CurrentStepLabel);
        Assert.Single(client.PreflightCalls);
        Assert.Empty(client.ScanCalls);
        Assert.Empty(client.PlanCalls);
        Assert.False(vm.CanGoNext);   // gated by Error
        Assert.Equal(1, vm.PreflightStep.ErrorCount);
    }

    [Fact]
    public async Task NextAsync_FromPairs_NormalizesManualPathInputsBeforePreflight()
    {
        var client = new FakeMasterControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            JobName = "Source Folder",
            PairsStep =
            {
                LeftPath = "\tC:\\Source Folder  ",
                RightPath = "  H:\\Destination Folder\t"
            }
        };

        await vm.NextAsync();

        Assert.Equal(@"C:\Source Folder", vm.PairsStep.LeftPath);
        Assert.Equal(@"H:\Destination Folder", vm.PairsStep.RightPath);
        var request = Assert.Single(client.PreflightCalls);
        Assert.Equal(@"C:\Source Folder", request.LeftPath);
        Assert.Equal(@"H:\Destination Folder", request.RightPath);
        var saved = Assert.Single(client.SaveProfileCalls);
        Assert.Equal("source-folder", saved.Name);
        Assert.Equal("Source Folder", saved.Profile.Name);
        Assert.Equal(@"C:\Source Folder", Assert.Single(saved.Profile.FolderPairs).LeftPath);
    }

    [Fact]
    public async Task NextAsync_FromPairs_RaisesJobDefinitionSaved()
    {
        var client = new FakeMasterControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            JobName = "Photos Backup",
            PairsStep =
            {
                LeftPath = @"C:\Source",
                RightPath = @"H:\Dest"
            }
        };
        string? savedDefinitionName = null;
        vm.JobDefinitionSaved += (_, name) => savedDefinitionName = name;

        await vm.NextAsync();

        Assert.Equal("photos-backup", savedDefinitionName);
    }

    [Fact]
    public async Task NextAsync_FromPairs_RunsPreflightThenCompare_AndAdvancesPlanPath()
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
        vm.JobName = "Photos";
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.PairsStep.RightPath = @"H:\Dest";

        await vm.NextAsync();   // prepare run: preflight, compare, then combined review
        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.Equal("Plan review", vm.CurrentStepLabel);
        Assert.False(vm.CanGoNext);
        Assert.True(vm.HasWizardStatus);
        Assert.Contains("Preflight complete", vm.WizardStatusText);
        Assert.Equal(2, client.ScanCalls.Count);
        Assert.Single(client.PlanCalls);
        Assert.Equal(@"C:\scratch\out.plan.json", vm.PlanPath);
        Assert.Equal(3, vm.PlanReviewStep.Actions.Count);
        Assert.Equal(3, vm.PlanReviewStep.Review.Summary.TotalActions);
        Assert.Contains("Plan ready", vm.WizardStatusText);
    }

    [Fact]
    public void FinalPlanReview_ApprovalEnablesRun()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient())
        {
            CurrentStep = WizardStep.PlanReview,
            JobName = "Photos",
            EndpointJobsFolder = @"H:\AegisSyncJobs"
        };
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 10,
            Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 10)]));

        Assert.False(vm.CanGoNext);
        Assert.False(vm.CanSubmit);

        vm.PlanReviewStep.IsApproved = true;
        Assert.False(vm.CanGoNext);
        Assert.True(vm.CanSubmit);
        Assert.True(vm.ShowRunButton);
    }

    [Fact]
    public void FinalPlanReview_ZeroActionPlanDoesNotEnableRun()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient())
        {
            CurrentStep = WizardStep.PlanReview,
            JobName = "Photos",
            EndpointJobsFolder = @"H:\AegisSyncJobs"
        };
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 0, CopyNew: 0, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 0,
            Actions: []));

        Assert.False(vm.PlanReviewStep.IsApproved);
        Assert.False(vm.CanGoNext);
        Assert.False(vm.CanSubmit);
        Assert.False(vm.ShowRunButton);
    }

    [Fact]
    public async Task NextAsync_FromPairs_PreparesAllPairsBeforeCombinedReview()
    {
        var client = new FakeMasterControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto([])
        };
        client.PlanResultFactory = _ =>
        {
            var index = client.PlanCalls.Count;
            return index == 1
                ? new PlanResultDto(
                    PlanPath: @"C:\scratch\pair-1.plan.json",
                    LeftRoot: "L", RightRoot: "R",
                    SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
                    TotalActions: 0, CopyNew: 0, CopyOverwrite: 0, Verify: 0, Report: 0,
                    TotalCopyBytes: 0,
                    Actions: [])
                : new PlanResultDto(
                    PlanPath: @"C:\scratch\pair-2.plan.json",
                    LeftRoot: "L", RightRoot: "R",
                    SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
                    TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
                    TotalCopyBytes: 10,
                    Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 10)]);
        };
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                Pair("photos", "Photos", @"D:\Photos", @"H:\Photos"),
                Pair("docs", "Docs", @"D:\Docs", @"H:\Docs")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);

        await vm.NextAsync();

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.Equal(2, client.PreflightCalls.Count);
        Assert.Equal(4, client.ScanCalls.Count);
        Assert.Equal(2, client.PlanCalls.Count);
        Assert.Equal("2 folder pairs prepared", vm.CurrentPairLabel);
        Assert.DoesNotContain("plan review skipped", vm.WizardStatusText);
        Assert.Equal("2 plan artifacts prepared", vm.PlanPath);
        Assert.Single(vm.PlanReviewStep.Actions);
        Assert.Equal("docs", Assert.Single(vm.PlanReviewStep.Actions).FolderPairId);
        Assert.Equal(1, vm.PlanReviewStep.Review.Summary.TotalActions);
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
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        Assert.Null(vm.PlanPath);
        Assert.False(vm.CompareStep.HasResult);
    }

    [Fact]
    public void ShouldConfirmBackFromRunningPreparation_IsTrueOnlyWhileCompareIsRunning()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient())
        {
            CurrentStep = WizardStep.Compare
        };

        Assert.False(vm.ShouldConfirmBackFromRunningPreparation);

        vm.CompareStep.IsRunning = true;

        Assert.True(vm.ShouldConfirmBackFromRunningPreparation);

        vm.CurrentStep = WizardStep.PlanReview;

        Assert.False(vm.ShouldConfirmBackFromRunningPreparation);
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
        Assert.False(vm.CanSubmit);

        vm.JobName = "Photos";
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
            JobName = "Photos",
            PlanPath = @"C:\plan.json",
            EndpointJobsFolder = @"H:\AegisSyncJobs"
        };
        await vm.SubmitAsync();
        var sent = Assert.Single(client.Submissions);
        Assert.Equal(@"C:\plan.json", sent.PlanPath);
        Assert.Equal(@"H:\AegisSyncJobs", sent.EndpointJobsFolder);
        Assert.False(sent.SafetyOverrideApproved);
        Assert.Equal("Photos", sent.JobName);
        Assert.Null(sent.JobDefinitionName);
    }

    [Fact]
    public async Task Submit_ReviewedPlan_SendsSafetyOverrideApproval()
    {
        var client = new FakeMasterControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            CurrentStep = WizardStep.PlanReview,
            JobName = "Photos",
            EndpointJobsFolder = @"H:\AegisSyncJobs"
        };
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: @"C:\scratch\reviewed.plan.json",
            LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 10,
            Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 10)]));
        vm.PlanReviewStep.IsApproved = true;

        await vm.SubmitAsync();

        var sent = Assert.Single(client.Submissions);
        Assert.Equal(@"C:\scratch\reviewed.plan.json", sent.PlanPath);
        Assert.True(sent.SafetyOverrideApproved);
    }

    [Fact]
    public async Task Submit_NormalizesManualSubmitPaths()
    {
        var client = new FakeMasterControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            CurrentStep = WizardStep.Submit,
            JobName = "\tPhotos  ",
            PlanPath = "\tC:\\plan.json  ",
            EndpointJobsFolder = "  H:\\AegisSyncJobs\t"
        };

        await vm.SubmitAsync();

        Assert.Equal("Photos", vm.JobName);
        Assert.Equal(@"C:\plan.json", vm.PlanPath);
        Assert.Equal(@"H:\AegisSyncJobs", vm.EndpointJobsFolder);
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
        Assert.Equal(0, client.ClearCompletedWizardTaskCalls);
    }

    [Fact]
    public async Task RefreshProfiles_LoadsEndpointJobsFolderFromMasterHealth()
    {
        var client = new FakeMasterControlClient
        {
            Health = new MasterHealth(
                "ok",
                "master",
                "8.0.0",
                EndpointJobsFolder: @"D:\AegisSync\EndpointJobs")
        };

        var vm = new NewJobWizardViewModel(client);
        await vm.RefreshProfilesAsync();

        Assert.Equal(@"D:\AegisSync\EndpointJobs", vm.EndpointJobsFolder);
        Assert.True(vm.CanSubmit is false);
    }

    [Fact]
    public async Task InitializeFreshDefinition_ClearsAllWizardTasksAndLocalDefinition()
    {
        var client = new FakeMasterControlClient();
        client.WizardTasks.Add(new WizardTaskDto(
            "old-completed", "Scan", "Succeeded",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            new WizardTaskProgressDto("Scan complete.", 1, 0, 1, null),
            new ScanResultDto("manifest.jsonl", 1, 0, 1),
            null, null, null));
        client.WizardTasks.Add(new WizardTaskDto(
            "still-running", "Scan", "Running",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null,
            new WizardTaskProgressDto("Scanning...", 0, 0, 0, null),
            null, null, null, null));

        var vm = new NewJobWizardViewModel(client);
        vm.JobName = "Photos";
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.PairsStep.RightPath = @"H:\Dest";
        Assert.True(vm.IsDefinitionInProgress);

        await vm.InitializeFreshDefinitionAsync();

        Assert.Equal(1, client.ClearWizardTaskCalls);
        Assert.Empty(client.WizardTasks);
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        Assert.Null(vm.JobName);
        Assert.Null(vm.PairsStep.LeftPath);
        Assert.Null(vm.PairsStep.RightPath);
        Assert.False(vm.IsDefinitionInProgress);
        Assert.Equal("Run job", vm.NavigationLabel);
    }

    [Fact]
    public void DefinitionNavigationLabel_SwitchesBetweenNewAndCurrentDefinition()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient());

        Assert.Equal("Run job", vm.NavigationLabel);
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.JobName = "Photos";

        Assert.True(vm.IsDefinitionInProgress);
        Assert.Equal("Run", vm.NavigationLabel);

        vm.BeginFreshDefinition();

        Assert.False(vm.IsDefinitionInProgress);
        Assert.Equal("Run job", vm.NavigationLabel);
    }

    [Fact]
    public async Task SaveDraft_PersistsCurrentPlanReviewChoices()
    {
        var drafts = new MemoryJobDraftStore();
        var vm = new NewJobWizardViewModel(
            new FakeMasterControlClient(),
            draftStore: drafts,
            clock: new FixedClock(new DateTimeOffset(2026, 5, 26, 8, 0, 0, TimeSpan.Zero)));
        vm.JobName = "Photos backup";
        vm.PairsStep.LeftPath = @"D:\Photos";
        vm.PairsStep.RightPath = @"H:\Photos";
        vm.EndpointJobsFolder = @"H:\AegisSyncJobs";
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: @"C:\scratch\plan.json",
            LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 100,
            Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 100)]));
        vm.PlanReviewStep.Actions.Single().IsSkipped = true;

        await vm.SaveDraftAsync();

        var draft = Assert.Single(drafts.Saved.Values);
        Assert.Equal(@"H:\AegisSyncJobs", draft.EndpointJobsFolder);
        Assert.Equal("Photos backup", draft.JobName);
        Assert.Equal("Ignore", Assert.Single(Assert.Single(draft.Plans).Actions).Approval);
        Assert.Contains("Saved draft", vm.DraftMessage);
    }

    [Fact]
    public async Task LoadDraft_RestoresPlanReviewDefinition()
    {
        var drafts = new MemoryJobDraftStore();
        var draft = new JobDraftDto(
            "draft-1",
            "Photos draft",
            DateTimeOffset.UtcNow,
            @"H:\AegisSyncJobs",
            CurrentPairIndex: 0,
            Pairs:
            [
                new WizardPairDraftDto(
                    "photos", "Photos",
                    @"D:\Photos", @"H:\Photos",
                    "OneWayLeftToRight", "Checksum", null)
            ],
            Plans:
            [
                new PlanResultDto(
                    PlanPath: @"C:\scratch\plan.json",
                    LeftRoot: "L", RightRoot: "R",
                    SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
                    TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
                    TotalCopyBytes: 100,
                    Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 100, "Ignore")])
            ]);
        await drafts.SaveAsync(draft);
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient(), draftStore: drafts);
        var returnedFromRun = false;
        vm.ReturnToJobsRequested += (_, _) => returnedFromRun = true;

        await vm.LoadDraftAsync("draft-1");

        Assert.Equal("Photos", vm.JobName);
        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.Equal(@"H:\AegisSyncJobs", vm.EndpointJobsFolder);
        Assert.Equal("Photos", vm.CurrentPairLabel);
        Assert.Equal("Ignore", Assert.Single(vm.PlanReviewStep.Actions).Approval);
        Assert.False(vm.PlanReviewStep.IsApproved);

        vm.Back();
        Assert.True(returnedFromRun);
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
        Assert.Equal("Backup", vm.JobName);
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public async Task StartRunFromProfile_PreparesRunWithoutSavingDuplicateDefinition()
    {
        var client = new FakeMasterControlClient();
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1);
        client.Profiles.Add(summary);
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
        await vm.StartRunFromProfileAsync(summary);

        Assert.Equal(WizardStep.Compare, vm.CurrentStep);
        Assert.Single(client.PreflightCalls);
        Assert.Equal(2, client.ScanCalls.Count);
        Assert.Single(client.PlanCalls);
        Assert.Empty(client.SaveProfileCalls);
        Assert.Equal("Backup", vm.JobName);
        Assert.Equal("Run: Backup", vm.PageTitle);
        Assert.Contains("Preflight complete", vm.WizardStatusText);
        Assert.Contains("Plan ready", vm.WizardStatusText);
    }

    [Fact]
    public async Task NextAfterApplyProfile_PreparesRunWithoutSavingDuplicateDefinition()
    {
        var client = new FakeMasterControlClient();
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1);
        client.Profiles.Add(summary);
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
        await vm.ApplyProfileAsync(summary);
        await vm.NextAsync();

        Assert.Equal(WizardStep.Compare, vm.CurrentStep);
        Assert.Single(client.PreflightCalls);
        Assert.Equal(2, client.ScanCalls.Count);
        Assert.Single(client.PlanCalls);
        Assert.Empty(client.SaveProfileCalls);
        Assert.Contains("Preflight complete", vm.WizardStatusText);
        Assert.Contains("Plan ready", vm.WizardStatusText);
    }

    [Fact]
    public async Task BackFromProfileRunPrepare_ReturnsToJobsInsteadOfPairsForm()
    {
        var client = new FakeMasterControlClient();
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1);
        client.Profiles.Add(summary);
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
        var returnedToJobs = false;
        var vm = new NewJobWizardViewModel(client);
        vm.ReturnToJobsRequested += (_, _) => returnedToJobs = true;
        await vm.StartRunFromProfileAsync(summary);

        vm.Back();

        Assert.True(returnedToJobs);
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        Assert.Null(vm.JobName);
        Assert.Null(vm.WizardStatusText);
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

    [Fact]
    public async Task MultiPairProfile_ReviewsCombinedPlan_AndSubmitsAllPlans()
    {
        var client = new FakeMasterControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto([])
        };
        client.PlanResultFactory = req =>
        {
            var index = client.PlanCalls.Count;
            return new PlanResultDto(
                PlanPath: $@"C:\scratch\pair-{index}.plan.json",
                LeftRoot: "L", RightRoot: "R",
                SyncMode: req.SyncMode, CompareMode: req.CompareMode,
                TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
                TotalCopyBytes: 100,
                Actions:
                [
                    new PlanActionDto($"act-{index:0000}", "a.bin", "CopyNew", "OnlyInLeft", 100)
                ]);
        };
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                Pair("photos", "Photos", @"D:\Photos", @"H:\Photos"),
                Pair("docs", "Docs", @"D:\Docs", @"H:\Docs")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);

        Assert.Equal(2, vm.PairsStep.JobPairs.Count);

        await vm.NextAsync(); // prepare both pairs, then show one combined review

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.False(vm.ShowNextButton);
        Assert.True(vm.ShowRunButton);
        Assert.Equal(2, vm.PlanReviewStep.Actions.Count);
        Assert.Equal(2, client.PreflightCalls.Count);
        Assert.Equal(4, client.ScanCalls.Count);
        Assert.Equal(2, client.PlanCalls.Count);
        Assert.Equal("2 folder pairs prepared", vm.CurrentPairLabel);
        Assert.Contains("2 action", vm.PlanReviewStep.Summary);

        var firstAction = vm.PlanReviewStep.Actions.First(a => a.FolderPairId == "photos");
        firstAction.Approval = "Ignore";
        vm.PlanReviewStep.IsApproved = true;

        vm.EndpointJobsFolder = @"H:\AegisSyncJobs";
        await vm.SubmitAsync();

        Assert.Equal(2, client.PlanApprovalCalls.Count);
        Assert.Equal("Ignore", client.PlanApprovalCalls[0].Actions.Single().Approval);
        Assert.Empty(client.Submissions);
        var group = Assert.Single(client.GroupSubmissions);
        Assert.Equal(2, group.Plans.Count);
        Assert.Equal("photos", group.Plans[0].FolderPairId);
        Assert.Equal("Docs", group.Plans[1].DisplayName);
        Assert.All(group.Plans, plan => Assert.True(plan.SafetyOverrideApproved));
        Assert.All(group.Plans, plan => Assert.Equal("backup", plan.JobDefinitionName));
        Assert.All(group.Plans, plan => Assert.Equal("Backup", plan.JobName));
        Assert.StartsWith("group-", vm.LastSubmittedRunId);
        Assert.Contains("Run group started", vm.SubmitMessage);
    }

    [Fact]
    public async Task LoadJobDefinition_PreparesPreviousRunWithoutShowingPairsForm()
    {
        var client = new FakeMasterControlClient();
        client.JobDefinitions["run-1"] = new JobRunDefinitionDto(
            "run-1",
            "Photos",
            "photos",
            [
                Pair("photos", "Photos", @"D:\Photos", @"H:\Photos")
            ]);

        var vm = new NewJobWizardViewModel(client);

        await vm.LoadJobDefinitionAsync("run-1");

        Assert.Equal(WizardStep.Compare, vm.CurrentStep);
        Assert.Equal("Photos", vm.JobName);
        Assert.Single(vm.PairsStep.JobPairs);
        Assert.Single(client.PreflightCalls);
        Assert.Equal(2, client.ScanCalls.Count);
        Assert.Single(client.PlanCalls);
        Assert.Contains("Preflight complete", vm.WizardStatusText);
        Assert.Contains("Plan ready", vm.WizardStatusText);
    }

    private static FolderPairDto Pair(string id, string display, string left, string right) =>
        new(
            id, display, true,
            left, right,
            null, null,
            "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
            "ReportOnly", "LeaveUnresolved");

    private sealed class MemoryJobDraftStore : IJobDraftStore
    {
        public Dictionary<string, JobDraftDto> Saved { get; } = new(StringComparer.Ordinal);

        public Task SaveAsync(JobDraftDto draft, CancellationToken cancellationToken = default)
        {
            Saved[draft.DraftId] = draft;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<JobDraftSummaryDto>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobDraftSummaryDto>>(Saved.Values
                .Select(d => new JobDraftSummaryDto(
                    d.DraftId,
                    d.DisplayName,
                    d.SavedAt,
                    d.Plans.Count,
                    d.Plans.Sum(p => p.TotalActions),
                    d.EndpointJobsFolder))
                .ToArray());

        public Task<JobDraftDto?> LoadAsync(string draftId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Saved.GetValueOrDefault(draftId));

        public Task DeleteAsync(string draftId, CancellationToken cancellationToken = default)
        {
            Saved.Remove(draftId);
            return Task.CompletedTask;
        }

        public Task<int> ClearAllAsync(CancellationToken cancellationToken = default)
        {
            var count = Saved.Count;
            Saved.Clear();
            return Task.FromResult(count);
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }
}
