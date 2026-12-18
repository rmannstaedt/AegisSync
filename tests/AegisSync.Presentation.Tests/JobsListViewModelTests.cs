namespace AegisSync.Presentation.Tests;

// Checks definition and run selection and how refreshed data reaches the displayed rows.
public sealed class JobsListViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task NewViewModel_StartsLoadingUntilFirstRefreshCompletes()
    {
        var vm = new JobsListViewModel(new FakeOrchestratorControlClient());

        Assert.True(vm.IsLoading);

        await vm.RefreshAsync();

        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task Refresh_EmptyAfterInitialLoad_DoesNotBlinkLoadingOverlay()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new JobsListViewModel(client);
        await vm.RefreshAsync();
        Assert.Empty(vm.JobDefinitions);
        Assert.False(vm.IsLoading);

        client.ListProfilesDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ListProfilesRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var refresh = vm.RefreshAsync();
        await client.ListProfilesRequestedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(vm.IsLoading);

        client.ListProfilesDelayGate.SetResult();
        await refresh;
    }

    [Fact]
    public async Task Refresh_PaintsDefinitionsBeforeRunHistoryCompletes()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1", "Photos backup", "photos", JobDefinitionId: "photos"));
        client.ListJobsDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ListJobsRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new JobsListViewModel(client);

        var refresh = vm.RefreshAsync();
        await client.ListJobsRequestedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var definition = Assert.Single(vm.JobDefinitions);
        Assert.Equal("photos", definition.Key);
        Assert.Equal("Photos backup", definition.Name);
        Assert.False(vm.IsLoading);
        Assert.True(vm.IsRunsLoading);
        Assert.Empty(definition.Runs);
        Assert.Null(vm.SelectedRun);

        client.ListJobsDelayGate.SetResult();
        await refresh;

        Assert.False(vm.IsRunsLoading);
        Assert.Equal("run-1", Assert.Single(definition.Runs).RunId);
        Assert.Equal("run-1", vm.SelectedRun?.RunId);
    }

    [Fact]
    public async Task Refresh_StartsRunHistoryBeforeProfileDetailsComplete()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1", "Photos backup", "photos", JobDefinitionId: "photos"));
        client.GetProfileDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.GetProfileRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ListJobsRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new JobsListViewModel(client);

        var refresh = vm.RefreshAsync();
        await client.GetProfileRequestedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await client.ListJobsRequestedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));

        client.GetProfileDelayGate.SetResult();
        await refresh;
        Assert.Equal("run-1", vm.SelectedRun?.RunId);
    }

    [Fact]
    public async Task Refresh_WritesPhaseTimingsToDiagnosticSink()
    {
        var messages = new List<string>();
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client, diagnosticsLog: messages.Add);

        await vm.RefreshAsync();

        Assert.Contains(messages, message => message.Contains("Jobs refresh profiles=1", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.Contains("Jobs refresh complete", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Refresh_DoesNotEagerLoadTerminalRunStatusHints()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "run-1", Now.AddHours(-2), Now.AddHours(-1), JobStatus.Completed,
            @"C:\Jobs\run-1", "Photos backup", "photos", JobDefinitionId: "photos"));
        client.Jobs.Add(new JobSummaryDto(
            "run-2", Now.AddHours(-3), Now.AddHours(-2), JobStatus.Completed,
            @"C:\Jobs\run-2", "Photos backup", "photos", JobDefinitionId: "photos"));
        client.JobStatusRequestedSignals["run-1"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.JobStatusRequestedSignals["run-2"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();

        Assert.False(vm.IsRunsLoading);
        Assert.Equal(2, vm.SelectedDefinition?.Runs.Count);
        Assert.False(client.JobStatusRequestedSignals["run-1"].Task.IsCompleted);
        Assert.False(client.JobStatusRequestedSignals["run-2"].Task.IsCompleted);
    }

    [Fact]
    public async Task Refresh_ShowsNamedJobDefinitionsWithAggregatedRunState()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "run-1", Now.AddHours(-2), Now.AddHours(-1), JobStatus.Completed,
            @"C:\Jobs\run-1", "Photos backup", "photos", JobDefinitionId: "photos"));
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            Now,
            Now,
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto(
                    "child-1",
                    "plan.json",
                    "photos",
                    "Photos",
                    JobStatus.Running,
                    @"C:\Jobs\child-1",
                    Now)
            ],
            DisplayName: "Photos backup",
            JobDefinitionName: "photos", JobDefinitionId: "photos"));

        var vm = new JobsListViewModel(client);
        await vm.RefreshAsync();

        var definition = Assert.Single(vm.JobDefinitions);
        Assert.Equal("photos", definition.Key);
        Assert.Equal("Photos backup", definition.Name);
        Assert.Equal("One-way", definition.Kind);
        Assert.Equal(1, definition.Pairs);
        Assert.Equal(2, definition.TotalRuns);
        Assert.Equal(NamedJobStatus.Running, definition.Status);
        Assert.Equal("Running", definition.StatusText);
        Assert.Equal("group-1", definition.Runs.First().RunId);
        Assert.Equal(definition, vm.SelectedDefinition);
        Assert.Equal("group-1", vm.SelectedRun?.RunId);
    }

    [Fact]
    public void VerificationAndEndpointDelaySurviveRefreshWithoutEnablingAnotherRun()
    {
        var summary = new ProfileSummaryDto("photos", @"C:\profiles\photos.profile.json", "photos", "Photos backup", 1);
        var job = new JobSummaryDto("run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1",
            EndpointObservation: new(true));
        var row = new JobDefinitionRowViewModel(summary, null, [new(job)]);
        Assert.False(row.IsReadyToRun);
        Assert.Equal("Verifying...", row.StatusText);
        Assert.Equal(row.StatusText, Assert.Single(row.Runs).StatusText);
        row.Update(summary, null, [new(job with { EndpointObservation = new(true, "firebird", TimeSpan.FromMinutes(125)) })]);
        Assert.Contains("FIREBIRD", row.StatusText);
        Assert.Contains("125 min", row.StatusText);
        Assert.False(row.IsReadyToRun);
        row.Update(summary, null, [new(job with { Status = JobStatus.Unverified })]);
        Assert.Equal("Finished (unverified)", row.StatusText);
        Assert.Equal(row.StatusText, Assert.Single(row.Runs).StatusText);
        Assert.True(row.IsReadyToRun);
        row.Update(summary, null, [new(job with { Status = JobStatus.Completed })]);
        Assert.Equal("Succeeded", row.StatusText);
    }

    [Fact]
    public void JobDefinitionRow_ActiveRunStatusIsRunning()
    {
        var summary = new ProfileSummaryDto("photos", @"C:\profiles\photos.profile.json", "photos", "Photos backup", 1);
        var run = new JobRunRowViewModel(new JobSummaryDto(
            "run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1", "Photos backup", "photos", JobDefinitionId: "photos"));

        var row = new JobDefinitionRowViewModel(summary, detail: null, [run]);

        Assert.Equal(1, row.TotalRuns);
        Assert.Equal(NamedJobStatus.Running, row.Status);
    }

    [Fact]
    public void JobDefinitionRow_UpdateFromNewToActiveRunChangesStatus()
    {
        var summary = new ProfileSummaryDto("photos", @"C:\profiles\photos.profile.json", "photos", "Photos backup", 1);
        var row = new JobDefinitionRowViewModel(summary, detail: null, []);
        var run = new JobRunRowViewModel(new JobSummaryDto(
            "run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1", "Photos backup", "photos", JobDefinitionId: "photos"));

        row.Update(summary, detail: null, [run]);

        Assert.Equal(1, row.TotalRuns);
        Assert.Equal(NamedJobStatus.Running, row.Status);
    }

    [Fact]
    public async Task Refresh_RecreatedDefinitionShowsOnlyRunsWithItsOwnIdentity()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Profiles[0] = client.Profiles[0] with { DefinitionId = "current-definition" };
        client.ProfilesByName["photos"] = client.ProfilesByName["photos"] with { Id = "current-definition" };
        client.WizardTasks.Add(RunPreparationTask("old-prep", "photos", "Cancelling") with { JobDefinitionId = "deleted-definition" });
        client.Jobs.Add(new JobSummaryDto(
            "old", Now.AddMinutes(-2), Now.AddMinutes(-1), JobStatus.Completed, @"C:\Jobs\old",
            "Old photos", "photos", JobDefinitionId: "deleted-definition"));
        client.Jobs.Add(new JobSummaryDto(
            "current", Now, Now, JobStatus.Completed, @"C:\Jobs\current",
            "Photos backup", "photos", JobDefinitionId: "current-definition"));

        var vm = new JobsListViewModel(client);
        await vm.RefreshAsync();

        var definition = Assert.Single(vm.JobDefinitions);
        Assert.Equal("current", Assert.Single(definition.Runs).RunId);
        Assert.Equal(Now, definition.LastRun);
        Assert.True(definition.IsReadyToRun);
    }

    [Fact]
    public async Task Refresh_ShowsNeverRunDefinitionAsNew()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");

        var vm = new JobsListViewModel(client);
        await vm.RefreshAsync();

        var definition = Assert.Single(vm.JobDefinitions);
        Assert.Equal(NamedJobStatus.New, definition.Status);
        Assert.Equal("New", definition.StatusText);
        Assert.True(definition.IsReadyToRun);
        Assert.True(vm.CanRun);
        Assert.Equal(0, definition.TotalRuns);
        Assert.Null(definition.LastRun);
        Assert.Null(vm.SelectedRun);
    }

    [Fact]
    public async Task Refresh_ShowsCancellingRunPreparationAsPreparingAndDisablesRun()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.WizardTasks.Add(RunPreparationTask("prep-1", "photos", "Cancelling"));
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();

        var definition = Assert.Single(vm.JobDefinitions);
        Assert.Equal(NamedJobStatus.Preparing, definition.Status);
        Assert.Equal("Preparing", definition.StatusText);
        Assert.False(definition.IsReadyToRun);
        Assert.False(vm.CanRun);
    }

    [Fact]
    public async Task RunAsync_DoesNotRaiseRunRequestWhenSelectedJobIsNotReady()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.WizardTasks.Add(RunPreparationTask("prep-1", "photos", "Cancelling"));
        var vm = new JobsListViewModel(client);
        var runRequested = false;
        vm.RunRequested += (_, _) => runRequested = true;
        await vm.RefreshAsync();

        await vm.RunAsync();

        Assert.False(runRequested);
        Assert.Contains("cannot start yet", vm.CurrentJobActionErrorMessage);
    }

    [Fact]
    public async Task Refresh_NeverRunDefinitionAfterInitialLoad_DoesNotBlinkRunsLoadingOverlay()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        Assert.Empty(vm.SelectedDefinition!.Runs);
        Assert.False(vm.IsRunsLoading);

        client.ListJobsDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ListJobsRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var refresh = vm.RefreshAsync();
        await client.ListJobsRequestedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(vm.IsRunsLoading);
        Assert.Empty(vm.SelectedDefinition.Runs);

        client.ListJobsDelayGate.SetResult();
        await refresh;

        Assert.False(vm.IsRunsLoading);
        Assert.Empty(vm.SelectedDefinition.Runs);
    }

    [Fact]
    public async Task Refresh_ShowsDeepVerificationTasksAsRunsForDefinition()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.WizardTasks.Add(DeepVerificationTask(
            "verify-1",
            "photos",
            "Succeeded",
            problems: 0,
            outputFolder: @"C:\Verify\verify-1"));

        var vm = new JobsListViewModel(client);
        await vm.RefreshAsync();

        var definition = Assert.Single(vm.JobDefinitions);
        Assert.Equal(NamedJobStatus.Succeeded, definition.Status);
        Assert.Equal("Succeeded", definition.StatusText);
        var row = Assert.Single(definition.Runs);
        Assert.Equal("verify-1", row.RunId);
        Assert.True(row.IsDeepVerification);
        Assert.Equal("Verified", row.StatusText);
        Assert.Equal(@"C:\Verify\verify-1", row.JobFolder);
        Assert.Equal("photos", row.JobDefinitionName);
        Assert.Equal(row, vm.SelectedRun);
    }

    [Fact]
    public async Task FreshJobsViewShowsSuccessfulUnattendedRunAfterDesktopAbsence()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "unattended", Now.AddHours(-160), Now.AddHours(-38), JobStatus.Completed,
            @"C:\Jobs\unattended", "Photos backup", "photos", JobDefinitionId: "photos"));
        var vm = new JobsListViewModel(client);
        await vm.RefreshAsync();
        var definition = Assert.Single(vm.JobDefinitions);
        Assert.Equal(NamedJobStatus.Succeeded, definition.Status);
        Assert.Equal("Succeeded", definition.StatusText);
        Assert.Equal("unattended", Assert.Single(definition.Runs).RunId);
    }

    [Fact]
    public async Task Refresh_MarksLatestCompletedRunWithFailedActionsAsFailed()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "run-1", Now, Now, JobStatus.Completed, @"C:\Jobs\run-1", "Photos backup", "photos",
            FailedActions: 1, JobDefinitionId: "photos"));

        var vm = new JobsListViewModel(client);
        await vm.RefreshAsync();

        Assert.Null(vm.ErrorMessage);
        var definition = Assert.Single(vm.JobDefinitions);
        Assert.Equal(NamedJobStatus.Failed, definition.Status);
        Assert.Equal("Failed", definition.StatusText);
        Assert.Equal("Failed", Assert.Single(definition.Runs).StatusText);
    }

    [Fact]
    public async Task Refresh_ShowsPausedActiveRunAsPaused()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1", "Photos backup", "photos",
            IsPaused: true, JobDefinitionId: "photos"));

        var vm = new JobsListViewModel(client);
        await vm.RefreshAsync();

        var definition = Assert.Single(vm.JobDefinitions);
        Assert.Equal(NamedJobStatus.Paused, definition.Status);
        Assert.Equal("Paused", definition.StatusText);
        Assert.False(definition.IsReadyToRun);
        Assert.False(vm.CanRun);
    }

    [Fact]
    public async Task SelectingRun_LoadsDetailsViewModel()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1", "Photos backup", "photos", JobDefinitionId: "photos"));
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1", JobStatus.Running, Now, Now, 1, 1, 0, 0, 0, 0, 0, 0, false, false);
        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();

        await WaitUntilAsync(() => details.Status is not null);
        Assert.Equal("run-1", details.RunId);
        Assert.Equal(JobStatus.Running, details.Status?.Status);
    }

    [Fact]
    public async Task SelectedRun_TerminalDetailsRefresh_RefreshesRunRowStatus()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            Now,
            Now,
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto(
                    "child-1",
                    "plan.json",
                    "photos",
                    "Photos",
                    JobStatus.Running,
                    @"C:\Jobs\child-1",
                    Now)
            ],
            DisplayName: "Photos backup",
            JobDefinitionName: "photos", JobDefinitionId: "photos"));
        client.JobStatuses["child-1"] = new JobStatusDto(
            "child-1", JobStatus.Running, Now, Now,
            TotalActions: 1, Approved: 1, CopyingToStaging: 1, DestinationVerifying: 0,
            Finalized: 0, Skipped: 0, Failed: 0, VerificationFailed: 0,
            IsPaused: false, IsCancelRequested: false);
        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();
        await WaitUntilAsync(() => details.Status?.Status == JobStatus.Running);

        client.JobGroups.Clear();
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            Now,
            Now.AddMinutes(1),
            JobStatus.Failed,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto(
                    "child-1",
                    "plan.json",
                    "photos",
                    "Photos",
                    JobStatus.Failed,
                    @"C:\Jobs\child-1",
                    Now.AddMinutes(1))
            ],
            DisplayName: "Photos backup",
            JobDefinitionName: "photos", JobDefinitionId: "photos"));
        client.JobStatuses["child-1"] = new JobStatusDto(
            "child-1", JobStatus.Failed, Now, Now.AddMinutes(1),
            TotalActions: 1, Approved: 1, CopyingToStaging: 0, DestinationVerifying: 0,
            Finalized: 0, Skipped: 0, Failed: 1, VerificationFailed: 0,
            IsPaused: false, IsCancelRequested: false);

        await details.RefreshAsync();

        await WaitUntilAsync(() => vm.SelectedRun?.Status == JobStatus.Failed);
        Assert.Equal(NamedJobStatus.Failed, vm.SelectedDefinition?.Status);
    }

    [Fact]
    public async Task FastSelectionChange_CancelsStaleDetailsLoad()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1", "Photos backup", "photos", JobDefinitionId: "photos"));
        client.Jobs.Add(new JobSummaryDto(
            "run-2", Now.AddMinutes(-1), Now, JobStatus.Running, @"C:\Jobs\run-2", "Photos backup", "photos", JobDefinitionId: "photos"));
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1", JobStatus.Running, Now, Now, 1, 1, 0, 0, 0, 0, 0, 0, false, false);
        client.JobStatuses["run-2"] = new JobStatusDto(
            "run-2", JobStatus.Running, Now, Now, 1, 1, 0, 0, 0, 0, 0, 0, false, false);
        client.JobStatusDelayGates["run-1"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.JobStatusRequestedSignals["run-1"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();
        vm.SelectedRun = vm.SelectedDefinition!.Runs.Single(j => j.RunId == "run-1");
        await client.JobStatusRequestedSignals["run-1"].Task.WaitAsync(TimeSpan.FromSeconds(2));

        vm.SelectedRun = vm.SelectedDefinition.Runs.Single(j => j.RunId == "run-2");

        await WaitUntilAsync(() => details.RunId == "run-2" && details.Status?.RunId == "run-2");
        Assert.Contains("run-1", client.CancelledJobStatusRequests);
        Assert.Equal(@"C:\Jobs\run-2", details.JobFolder);
    }

    [Fact]
    public async Task Refresh_PreservesSelectedDefinitionAndRun()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1", "Photos backup", "photos", JobDefinitionId: "photos"));
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1", JobStatus.Running, Now, Now, 1, 1, 0, 0, 0, 0, 0, 0, false, false);
        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();
        await WaitUntilAsync(() => details.RunId == "run-1");
        var selectedRun = vm.SelectedRun;

        client.Jobs.Clear();
        client.Jobs.Add(new JobSummaryDto(
            "run-1", Now, Now.AddMinutes(1), JobStatus.Completed,
            @"C:\Jobs\run-1", "Photos backup", "photos", JobDefinitionId: "photos"));

        await vm.RefreshAsync();

        Assert.Equal("photos", vm.SelectedDefinition?.Key);
        Assert.Same(selectedRun, vm.SelectedRun);
        Assert.Equal("run-1", vm.SelectedRun?.RunId);
        Assert.Equal(JobStatus.Completed, vm.SelectedRun?.Status);
        Assert.Equal("run-1", details.RunId);
    }

    [Fact]
    public async Task Refresh_PreservesSelectedDefinitionObject()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        SeedDefinition(client, "docs", "Docs backup");
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        vm.SelectedDefinition = vm.JobDefinitions.Single(d => d.Key == "photos");
        var selected = vm.SelectedDefinition;

        await vm.RefreshAsync();

        Assert.Same(selected, vm.SelectedDefinition);
        Assert.Contains(selected!, vm.JobDefinitions);
    }

    [Fact]
    public async Task Refresh_PreservesFolderPairRows()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup",
        [
            Pair("photos", "Photos", @"D:\Photos", @"H:\Photos"),
            Pair("docs", "Docs", @"D:\Docs", @"H:\Docs")
        ]);
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        var definition = Assert.Single(vm.JobDefinitions);
        var selectedFolderPair = definition.FolderPairs.Single(p => p.Id == "docs");

        await vm.RefreshAsync();

        Assert.Same(selectedFolderPair, definition.FolderPairs.Single(p => p.Id == "docs"));
    }

    [Fact]
    public async Task Refresh_PreservesRunRows()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1", "Photos backup", "photos", JobDefinitionId: "photos"));
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        var definition = Assert.Single(vm.JobDefinitions);
        var selectedRun = Assert.Single(definition.Runs);

        client.Jobs.Clear();
        client.Jobs.Add(new JobSummaryDto(
            "run-1", Now, Now.AddMinutes(1), JobStatus.Completed,
            @"C:\Jobs\run-1", "Photos backup", "photos", JobDefinitionId: "photos"));

        await vm.RefreshAsync();

        Assert.Same(selectedRun, Assert.Single(definition.Runs));
        Assert.Same(selectedRun, vm.SelectedRun);
        Assert.Equal(JobStatus.Completed, selectedRun.Status);
        Assert.Equal(Now.AddMinutes(1), selectedRun.LastUpdatedAt);
    }

    [Fact]
    public async Task Refresh_KeepsDefinitionSelectedDuringInFlightRefresh()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        SeedDefinition(client, "zyxel", "Zyxel");
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        vm.SelectedDefinition = vm.JobDefinitions.Single(d => d.Key == "photos");
        var zyxel = vm.JobDefinitions.Single(d => d.Key == "zyxel");
        client.ListProfilesDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ListProfilesRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var refresh = vm.RefreshAsync();
        await client.ListProfilesRequestedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));
        vm.SelectedDefinition = zyxel;
        client.ListProfilesDelayGate.SetResult();
        await refresh;

        Assert.Same(zyxel, vm.SelectedDefinition);
        Assert.Equal("zyxel", vm.SelectedDefinition?.Key);
    }

    [Fact]
    public async Task Refresh_KeepsDefinitionSelectedWhenSelectionChangesAfterProfilesLoad()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        SeedDefinition(client, "zyxel", "Zyxel");
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        vm.SelectedDefinition = vm.JobDefinitions.Single(d => d.Key == "photos");
        var zyxel = vm.JobDefinitions.Single(d => d.Key == "zyxel");
        client.ListJobsDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ListJobsRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var refresh = vm.RefreshAsync();
        await client.ListJobsRequestedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));
        vm.SelectedDefinition = zyxel;
        client.ListJobsDelayGate.SetResult();
        await refresh;

        Assert.Same(zyxel, vm.SelectedDefinition);
        Assert.Equal("zyxel", vm.SelectedDefinition?.Key);
    }

    [Fact]
    public async Task Refresh_ShowsGroupAndHidesGroupedChildRuns()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "child-1", Now, Now, JobStatus.Running,
            @"C:\Jobs\child-1", "Photos backup", "photos", JobDefinitionId: "photos"));
        client.Jobs.Add(new JobSummaryDto(
            "other", Now.AddMinutes(-1), Now, JobStatus.Completed,
            @"C:\Jobs\other", "Other", "other"));
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            Now.AddMinutes(1),
            Now.AddMinutes(1),
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto(
                    "child-1",
                    "plan.json",
                    "photos",
                    "Photos",
                    JobStatus.Running,
                    @"C:\Jobs\child-1",
                    Now)
            ],
            DisplayName: "Photos backup",
            JobDefinitionName: "photos", JobDefinitionId: "photos"));

        var vm = new JobsListViewModel(client);
        await vm.RefreshAsync();

        var definition = Assert.Single(vm.JobDefinitions);
        var row = Assert.Single(definition.Runs);
        Assert.Equal("group-1", row.RunId);
        Assert.True(row.IsGroup);
        Assert.Equal("Photos backup", row.DisplayName);
    }

    [Fact]
    public async Task SinglePairActivityUsesTheSubmittedPairIdEvenWhenOnlyTheSecondPairRan()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "backup", "Backup",
            [Pair("a", "Pair 1", "a", "A"), Pair("b", "Pair 2", "b", "B")]);
        var folder = @"C:\Jobs\one";
        client.Jobs.Add(new("one", Now, Now, JobStatus.Completed, folder, "Backup", "backup", JobDefinitionId: "backup"));
        client.JobStatuses["one"] = new("one", JobStatus.Completed, Now, Now, 1, 0, 0, 0, 1, 0, 0, 0,
            false, false, FolderPairId: "b");
        client.EventsByRun["one"] = [new(0, "action", Now, ActionState.Approved, ActionState.Finalized,
            "Endpoint finalized.", "shared.jpg")];
        var opener = new RecordingReportOpener();
        var details = new JobDetailsViewModel(client, opener);
        var jobs = new JobsListViewModel(client, details);

        await jobs.RefreshAsync();
        await WaitUntilAsync(() => details.HasJobFolder);
        var row = Assert.Single(details.LiveFileEvents);
        Assert.Equal("Pair 2", row.Scope);
        Assert.Equal("shared.jpg", row.FilePath);
        Assert.Equal("Copied and verified.", row.DisplayMessage);
        await details.OpenReportFolderAsync();
        Assert.Equal(Path.Combine(folder, "reports"), Assert.Single(opener.Folders));
    }

    [Fact]
    public async Task SelectingGroup_LoadsChildProgressStreams()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var group = new JobGroupSummaryDto(
            "group-1",
            Now,
            Now,
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto(
                    "child-1",
                    "plan.json",
                    "photos",
                    "Photos",
                    JobStatus.Running,
                    @"C:\Jobs\child-1",
                    Now)
            ],
            DisplayName: "Photos backup",
            JobDefinitionName: "photos", JobDefinitionId: "photos");
        client.JobGroups.Add(group);
        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();

        await WaitUntilAsync(() => details.GroupChildren.Count == 1);
        Assert.True(details.IsGroup);
        Assert.Equal("group-1", details.RunId);
        Assert.Equal("Photos backup", details.DisplayNameText);
        Assert.Equal("Photos", details.GroupChildren.Single().DisplayName);
    }

    [Fact]
    public async Task TrackSubmittedRun_WaitsForRunThenSelectsIt()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "old-run", Now.AddHours(-1), Now.AddMinutes(-45), JobStatus.Completed,
            @"C:\Jobs\old-run", "Photos backup", "photos", JobDefinitionId: "photos"));
        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();
        await WaitUntilAsync(() => details.RunId == "old-run");

        vm.TrackSubmittedRun(new SubmittedRunEventArgs(
            "group-1",
            isGroup: true,
            jobDefinitionName: "photos",
            displayName: "Photos backup"));

        Assert.Null(vm.SelectedRun);
        Assert.Contains("Waiting for live status", vm.StatusMessage);

        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            Now,
            Now,
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto(
                    "child-1",
                    "plan.json",
                    "photos",
                    "Photos",
                    JobStatus.Running,
                    @"C:\Jobs\child-1",
                    Now)
            ],
            DisplayName: "Photos backup",
            JobDefinitionName: "photos", JobDefinitionId: "photos"));

        await vm.RefreshAsync();

        Assert.Equal("group-1", vm.SelectedRun?.RunId);
        Assert.True(vm.SelectedRun?.IsGroup);
        await WaitUntilAsync(() => details.RunId == "group-1");
    }

    [Fact]
    public async Task OpenSelectedRun_ForNormalRun_RaisesSelectedReviewPlanRequest()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.Jobs.Add(new JobSummaryDto(
            "run-1", Now, Now, JobStatus.Completed,
            @"C:\Jobs\run-1", "Photos backup", "photos", JobDefinitionId: "photos"));
        var vm = new JobsListViewModel(client);
        string? requestedRunId = null;
        vm.ReviewPlanRequested += (_, runId) => requestedRunId = runId;

        await vm.RefreshAsync();

        vm.OpenSelectedRun();

        Assert.Equal("run-1", requestedRunId);
    }

    [Fact]
    public async Task Run_RaisesSelectedDefinition()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client);
        ProfileSummaryDto? requested = null;
        vm.RunRequested += (_, definition) => requested = definition;

        await vm.RefreshAsync();
        await vm.RunAsync();

        Assert.Equal("photos", requested?.Name);
    }

    [Fact]
    public async Task Run_SavesInlineFolderPairEditsBeforeRequestingRun()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client);
        ProfileSummaryDto? requested = null;
        vm.RunRequested += (_, definition) => requested = definition;

        await vm.RefreshAsync();
        vm.InlineDefinitionEditor.FolderPairs[0].LeftPath = @"D:\Changed";
        await vm.RunAsync();

        Assert.Equal("photos", requested?.Name);
        var saved = Assert.Single(client.SaveProfileCalls);
        Assert.Equal(@"D:\Changed", Assert.Single(saved.Profile.FolderPairs).LeftPath);
        Assert.False(vm.InlineDefinitionEditor.IsDirty);
    }

    [Fact]
    public async Task Run_WithUnsavableInlineFolderPair_ShowsPersistentCurrentJobActionError()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client);
        ProfileSummaryDto? requested = null;
        vm.RunRequested += (_, definition) => requested = definition;

        await vm.RefreshAsync();
        vm.AddInlineFolderPair();

        await vm.RunAsync();

        Assert.Null(requested);
        Assert.Empty(client.SaveProfileCalls);
        Assert.Equal(
            "Complete the folder-pair edits before continuing, or use Reload to discard them.",
            vm.CurrentJobActionErrorMessage);

        await vm.RefreshAsync();

        Assert.Equal(
            "Complete the folder-pair edits before continuing, or use Reload to discard them.",
            vm.CurrentJobActionErrorMessage);
    }

    [Fact]
    public async Task SaveInlineDefinitionEdits_WithUnsavableInlineFolderPair_ClearsStaleSuccessStatus()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        await vm.ReloadInlineDefinitionAsync();
        Assert.Contains("Reloaded folder pairs", vm.StatusMessage);

        vm.AddInlineFolderPair();
        var saved = await vm.SaveInlineDefinitionEditsAsync();

        Assert.False(saved);
        Assert.Null(vm.StatusMessage);
        Assert.Equal(
            "Complete the folder-pair edits before continuing, or use Reload to discard them.",
            vm.CurrentJobActionErrorMessage);
    }

    [Fact]
    public async Task EditCopyAndAddKeepSeparateDefinitionsAndRevisionsDuringDelayedLoadsAndSaves()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "a", "Alpha");
        SeedDefinition(client, "b", "Beta");
        var endpoints = new[] { new EndpointDefinitionDto("firebird", "LEFT-PC"), new EndpointDefinitionDto("aegis", "RIGHT-PC") };
        client.ProfilesByName["a"] = client.ProfilesByName["a"] with
        {
            Revision = "first", Endpoints = endpoints,
            FolderPairs = [client.ProfilesByName["a"].FolderPairs[0] with
                { IsEnabled = false, LeftEndpointId = "firebird", RightEndpointId = "aegis" }]
        };
        var jobs = new JobsListViewModel(client);
        await jobs.RefreshAsync();
        void Select(string key) => jobs.SelectedDefinition = jobs.JobDefinitions.Single(j => j.Key == key);
        Select("a");
        client.GetProfileDelayGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var loading = jobs.OpenDefinitionDraftAsync(copy: false);
        Assert.False(loading.IsCompleted);
        Select("b");
        client.GetProfileDelayGate.SetResult();
        var alpha = Assert.IsType<ProfileEditorViewModel>(await loading);
        Assert.Equal("Alpha", alpha.ProfileDisplayName);
        var beta = Assert.IsType<ProfileEditorViewModel>(await jobs.OpenDefinitionDraftAsync(copy: false));
        var fresh = jobs.CreateDefinitionDraft();
        Assert.Null(fresh.ProfileName);
        Assert.Null(fresh.ProfileDisplayName);
        beta.ProfileDisplayName = "Discard this";
        fresh.ProfileDisplayName = "Gamma";
        alpha.ProfileDisplayName = "Renamed";
        client.SaveDelay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var saving = alpha.SaveAsync();
        Assert.False(saving.IsCompleted);
        alpha.ProfileDisplayName = "Renamed again";
        client.SaveDelay.SetResult();
        await saving;
        Assert.True(alpha.IsDirty);
        Assert.Equal("Renamed again", alpha.ProfileDisplayName);
        var written = Assert.Single(client.SaveProfileCalls);
        Assert.Equal("first", written.ExpectedRevision);
        Assert.Equal("a", written.Name);
        Assert.Equal("Renamed", written.Profile.Name);
        Assert.Equal(endpoints, written.Profile.Endpoints);
        var active = Assert.Single(written.Profile.FolderPairs);
        Assert.True(active.IsEnabled);
        Assert.Equal(("firebird", "aegis"), (active.LeftEndpointId, active.RightEndpointId));
        var revision = client.ProfilesByName["a"].Revision;
        await alpha.SaveAsync();
        Assert.False(alpha.IsDirty);
        Assert.Equal(revision, client.SaveProfileCalls[1].ExpectedRevision);
        Assert.Equal("Gamma", fresh.ProfileDisplayName);
        Assert.Equal("Beta", client.ProfilesByName["b"].Name);
        Assert.DoesNotContain("gamma", client.ProfilesByName.Keys);

        Select("a");
        var copy = Assert.IsType<ProfileEditorViewModel>(await jobs.OpenDefinitionDraftAsync(copy: true));
        Assert.Null(copy.ProfileId);
        await copy.SaveAsync();
        var copied = client.SaveProfileCalls[^1];
        Assert.Null(copied.ExpectedRevision);
        Assert.NotEqual("a", copied.Name);
        Assert.Equal(endpoints, copied.Profile.Endpoints);
        Assert.Equal(active, Assert.Single(copied.Profile.FolderPairs));
        Assert.Equal("Renamed again", client.ProfilesByName["a"].Name);

        Select("b");
        client.ProfilesByName["b"] = client.ProfilesByName["b"] with { Id = "recreated" };
        Assert.Null(await jobs.OpenDefinitionDraftAsync(copy: true));
        client.ProfilesByName.Remove("b");
        Assert.Null(await jobs.OpenDefinitionDraftAsync(copy: false));
        Assert.NotNull(jobs.ErrorMessage);
        Assert.Equal("Renamed again", alpha.ProfileDisplayName);
        Assert.Equal(3, client.SaveProfileCalls.Count);
    }

    [Fact]
    public async Task EarlierLoadOrSaveCannotOverwriteTheActiveInlineDraft()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "a", "Alpha");
        SeedDefinition(client, "b", "Beta");
        var editor = new ProfileEditorViewModel(client);
        client.GetProfileDelayGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var earlier = editor.LoadAsync("a");
        Assert.False(earlier.IsCompleted);
        editor.LoadProfile("b", client.ProfilesByName["b"] with { Revision = "original-b" });
        editor.ProfileDisplayName = "Beta edited";
        client.GetProfileDelayGate.SetResult();
        await earlier;
        Assert.Equal("Beta edited", editor.ProfileDisplayName);
        Assert.True(editor.IsDirty);

        client.SaveDelay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = editor.SaveAsync();
        Assert.False(pending.IsCompleted);
        var oldPair = Assert.Single(editor.FolderPairs);
        editor.LoadProfile("a", client.ProfilesByName["a"] with { Revision = "original-a" });
        oldPair.LeftPath = @"C:\Ignored";
        Assert.False(editor.IsDirty);
        editor.ProfileDisplayName = "Alpha edited";
        client.SaveDelay.SetResult();
        await pending;
        Assert.Equal("a", editor.ProfileName);
        Assert.Equal("Alpha edited", editor.ProfileDisplayName);
        Assert.True(editor.IsDirty);
        await editor.SaveAsync();
        Assert.Equal(["original-b", "original-a"], client.SaveProfileCalls.Select(r => r.ExpectedRevision));
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task PrepareEmptyDefinitionForEditing_WithSelection_StartsWithOneBlankPair()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        var editor = vm.CreateDefinitionDraft();
        Assert.Null(editor.ProfileDisplayName);
        var pair = Assert.Single(editor.FolderPairs);
        Assert.Same(pair, editor.SelectedPair);
        Assert.Equal("pair-1", pair.Id);
        Assert.Equal("Pair 1", pair.DisplayName);
        Assert.Equal("OneWayLeftToRight", pair.SyncMode);
        Assert.Equal("Fast", pair.CompareMode);
        Assert.Equal("", pair.LeftPath);
        Assert.Equal("", pair.RightPath);
        Assert.False(editor.CanSave);
    }

    [Fact]
    public async Task PrepareSelectedDefinitionCopyForEditing_WithSelection_LoadsUnsavedCopy()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        var editor = Assert.IsType<ProfileEditorViewModel>(await vm.OpenDefinitionDraftAsync(copy: true));
        Assert.Equal("Photos backup copy", editor.ProfileDisplayName);
        Assert.Single(editor.FolderPairs);
        Assert.Empty(client.SaveProfileCalls);
    }

    [Fact]
    public async Task LoadSelectedDefinitionForEditing_LoadsEditor()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        var editor = Assert.IsType<ProfileEditorViewModel>(await vm.OpenDefinitionDraftAsync(copy: false));
        Assert.Equal("photos", editor.ProfileName);
        Assert.Equal("Photos backup", editor.ProfileDisplayName);
    }

    [Fact]
    public async Task Refresh_LoadsSelectedDefinitionIntoInlineEditor()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();

        Assert.Equal("photos", vm.InlineDefinitionEditor.ProfileName);
        Assert.Equal("Photos backup", vm.InlineDefinitionEditor.ProfileDisplayName);
        Assert.Equal(@"D:\Photos", Assert.Single(vm.InlineDefinitionEditor.FolderPairs).LeftPath);
        Assert.False(vm.InlineDefinitionEditor.IsDirty);
    }

    [Fact]
    public async Task SaveInlineDefinition_SavesEditedFolderPairsAndRefreshes()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        var pair = Assert.Single(vm.InlineDefinitionEditor.FolderPairs);
        pair.RightPath = @"H:\Changed";

        Assert.True(vm.CanSaveInlineDefinition);
        await vm.SaveInlineDefinitionAsync();

        var saved = Assert.Single(client.SaveProfileCalls);
        Assert.Equal("photos", saved.Name);
        Assert.Equal(@"H:\Changed", Assert.Single(saved.Profile.FolderPairs).RightPath);
        Assert.False(vm.InlineDefinitionEditor.IsDirty);
        Assert.Equal(@"H:\Changed", Assert.Single(vm.InlineDefinitionEditor.FolderPairs).RightPath);
    }

    [Fact]
    public async Task SaveInlineDefinitionEdits_SavesWithoutForcingARefresh()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        var pair = Assert.Single(vm.InlineDefinitionEditor.FolderPairs);
        pair.RightPath = @"H:\Changed";

        var saved = await vm.SaveInlineDefinitionEditsAsync();

        Assert.True(saved);
        var call = Assert.Single(client.SaveProfileCalls);
        Assert.Equal("photos", call.Name);
        Assert.Equal("photos", vm.SelectedDefinition?.Key);
        Assert.False(vm.InlineDefinitionEditor.IsDirty);
        Assert.Equal(@"H:\Changed", Assert.Single(vm.InlineDefinitionEditor.FolderPairs).RightPath);
    }

    [Fact]
    public async Task AbandonInlineDefinitionChanges_AllowsSelectionToReloadDifferentJob()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        SeedDefinition(client, "docs", "Docs backup", [Pair("docs", "Docs", @"D:\Docs", @"H:\Docs")]);
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        vm.SelectedDefinition = vm.JobDefinitions.Single(d => d.Key == "photos");
        await WaitUntilAsync(() => vm.InlineDefinitionEditor.ProfileName == "photos");
        Assert.Equal("photos", vm.InlineDefinitionEditor.ProfileName);
        Assert.Equal(@"D:\Photos", Assert.Single(vm.InlineDefinitionEditor.FolderPairs).LeftPath);

        vm.InlineDefinitionEditor.FolderPairs[0].RightPath = @"H:\Changed";
        Assert.True(vm.InlineDefinitionEditor.IsDirty);

        vm.AbandonInlineDefinitionChanges();
        vm.SelectedDefinition = vm.JobDefinitions.Single(d => d.Key == "docs");

        await WaitUntilAsync(() => vm.InlineDefinitionEditor.ProfileName == "docs");
        Assert.Equal(@"D:\Docs", Assert.Single(vm.InlineDefinitionEditor.FolderPairs).LeftPath);
        Assert.False(vm.InlineDefinitionEditor.IsDirty);
    }

    [Fact]
    public async Task Refresh_DoesNotReloadInlineEditorWhileFolderPickerIsOpen()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var picker = new DelayedFolderPicker(@"D:\Picked");
        var vm = new JobsListViewModel(client, folderPicker: picker);

        await vm.RefreshAsync();
        var pair = Assert.Single(vm.InlineDefinitionEditor.FolderPairs);
        var pick = vm.InlineDefinitionEditor.PickLeftForPairAsync(pair);
        await picker.Requested.Task.WaitAsync(TimeSpan.FromSeconds(2));

        client.ProfilesByName["photos"] = new ProfileDto(
            "1",
            "photos",
            "Photos backup",
            [Pair("photos", "Photos", @"D:\Reloaded", @"H:\Photos")],
            []);
        await vm.RefreshAsync();

        picker.Complete();
        await pick;

        Assert.Equal(@"D:\Picked", Assert.Single(vm.InlineDefinitionEditor.FolderPairs).LeftPath);
        Assert.True(vm.InlineDefinitionEditor.IsDirty);
    }

    [Fact]
    public async Task ReloadInlineDefinition_RestoresSavedFolderPairs()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        var pair = Assert.Single(vm.InlineDefinitionEditor.FolderPairs);
        pair.RightPath = @"H:\Changed";

        await vm.ReloadInlineDefinitionAsync();

        Assert.Equal(@"H:\Photos", Assert.Single(vm.InlineDefinitionEditor.FolderPairs).RightPath);
        Assert.False(vm.InlineDefinitionEditor.IsDirty);
    }

    [Fact]
    public async Task DeleteSelectedDefinition_DeletesProfileAndRefreshes()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        SeedDefinition(client, "docs", "Docs backup");
        var vm = new JobsListViewModel(client);

        await vm.RefreshAsync();
        vm.SelectedDefinition = vm.JobDefinitions.Single(d => d.Key == "photos");
        await vm.DeleteSelectedDefinitionAsync();

        Assert.Equal(["photos"], client.DeleteProfileCalls);
        Assert.DoesNotContain(vm.JobDefinitions, d => d.Key == "photos");
        Assert.Contains(vm.JobDefinitions, d => d.Key == "docs");
        Assert.Equal("docs", vm.SelectedDefinition?.Key);
        Assert.Contains("Deleted job 'Photos backup'", vm.StatusMessage);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task DeleteAndRecreateDefinition_ClearsTheDeletedJobsInlineEdits()
    {
        const string key = "sync-test";
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, key, "Sync test");
        client.ProfilesByName[key] = client.ProfilesByName[key] with { Id = "deleted-definition" };
        var vm = new JobsListViewModel(client);
        ProfileSummaryDto? requested = null;
        vm.RunRequested += (_, definition) => requested = definition;

        await vm.RefreshAsync();
        vm.RemoveInlineFolderPair();
        await vm.RunAsync();
        Assert.True(vm.HasUnsavedInlineDefinitionChanges);
        Assert.Contains("Complete the folder-pair edits", vm.CurrentJobActionErrorMessage);

        await vm.DeleteSelectedDefinitionAsync();
        var editor = vm.CreateDefinitionDraft();
        editor.ProfileDisplayName = "Sync test";
        var first = Assert.Single(editor.FolderPairs);
        first.LeftPath = @"D:\New-A";
        first.RightPath = @"H:\New-A";
        first.SyncMode = "OneWayRightToLeft";
        editor.AddPair();
        var second = editor.FolderPairs[1];
        second.LeftPath = @"D:\New-B";
        second.RightPath = @"H:\New-B";
        await editor.SaveAsync();
        await vm.RefreshAsync();

        Assert.Equal(2, vm.SelectedDefinition?.Pairs);
        Assert.Equal(key, vm.SelectedDefinition?.Key);
        Assert.NotEqual("deleted-definition", vm.SelectedDefinition?.Id);
        Assert.Equal([@"D:\New-A", @"D:\New-B"], vm.InlineDefinitionEditor.FolderPairs.Select(pair => pair.LeftPath));
        Assert.Equal(["OneWayRightToLeft", "OneWayLeftToRight"], vm.InlineDefinitionEditor.FolderPairs.Select(pair => pair.SyncMode));
        Assert.False(vm.HasUnsavedInlineDefinitionChanges);
        Assert.Null(vm.CurrentJobActionErrorMessage);

        await vm.RunAsync();
        Assert.Equal(vm.SelectedDefinition?.Id, requested?.Id);
        Assert.Single(client.SaveProfileCalls);
        var persisted = Assert.IsType<ProfileDto>(await client.GetProfileAsync(key));
        Assert.Equal([@"H:\New-A", @"H:\New-B"], persisted.FolderPairs.Select(pair => pair.RightPath));
        Assert.Equal(["OneWayRightToLeft", "OneWayLeftToRight"], persisted.FolderPairs.Select(pair => pair.SyncMode));
    }

    [Fact]
    public async Task DeleteSelectedDefinition_WhenItsInlineReloadIsPending_ReleasesTheEditorForTheNextJob()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "first", "First job");
        var vm = new JobsListViewModel(client);
        await vm.RefreshAsync();

        var pendingProfile = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.GetProfileDelayGate = pendingProfile;
        var reload = vm.ReloadInlineDefinitionAsync();
        Assert.True(vm.InlineDefinitionEditor.IsBusy);

        try
        {
            await vm.DeleteSelectedDefinitionAsync();
            client.GetProfileDelayGate = null;
            SeedDefinition(client, "next", "Next job", [Pair("next", "Next", @"D:\Next", @"H:\Next")]);
            await vm.RefreshAsync();

            Assert.Equal("next", vm.SelectedDefinition?.Key);
            Assert.Equal("next", vm.InlineDefinitionEditor.ProfileName);
            Assert.False(vm.InlineDefinitionEditor.IsBusy);
        }
        finally
        {
            pendingProfile.TrySetResult();
            await reload;
        }

        Assert.Equal(@"D:\Next", Assert.Single(vm.InlineDefinitionEditor.FolderPairs).LeftPath);
        Assert.Null(vm.CurrentJobActionErrorMessage);
    }

    [Fact]
    public async Task RunWithDeepVerify_RaisesSelectedDefinitionWithoutQueuingDeepVerificationTask()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var tasks = new WizardTasksViewModel(client);
        var vm = new JobsListViewModel(client, wizardTasks: tasks);
        ProfileSummaryDto? requested = null;
        vm.RunWithDeepVerifyRequested += (_, definition) => requested = definition;

        await vm.RefreshAsync();
        await vm.RunWithDeepVerifyAsync();

        Assert.Equal("photos", requested?.Name);
        Assert.Empty(client.DeepVerificationCalls);
        Assert.Empty(tasks.Tasks);
        Assert.Empty(vm.SelectedDefinition!.Runs);
    }

    [Fact]
    public async Task RunWithDeepVerify_SavesInlineFolderPairEditsBeforeRequestingRun()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        var vm = new JobsListViewModel(client);
        ProfileSummaryDto? requested = null;
        vm.RunWithDeepVerifyRequested += (_, definition) => requested = definition;

        await vm.RefreshAsync();
        vm.InlineDefinitionEditor.FolderPairs[0].LeftPath = @"D:\Changed";
        await vm.RunWithDeepVerifyAsync();

        var saved = Assert.Single(client.SaveProfileCalls);
        Assert.Equal(@"D:\Changed", Assert.Single(saved.Profile.FolderPairs).LeftPath);
        Assert.Empty(client.DeepVerificationCalls);
        Assert.False(vm.InlineDefinitionEditor.IsDirty);
        Assert.Equal("photos", requested?.Name);
    }

    [Fact]
    public async Task RunDetailsUserRefresh_SavesInlineFolderPairEditsBeforeRefreshing()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            Now,
            Now,
            TotalActions: 1,
            Approved: 1,
            CopyingToStaging: 0,
            DestinationVerifying: 0,
            Finalized: 0,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false);
        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details: details);

        await vm.RefreshAsync();
        await details.LoadAsync("run-1");
        vm.InlineDefinitionEditor.FolderPairs[0].RightPath = @"H:\Changed";
        await details.RefreshUserActionAsync();

        var saved = Assert.Single(client.SaveProfileCalls);
        Assert.Equal(@"H:\Changed", Assert.Single(saved.Profile.FolderPairs).RightPath);
        Assert.False(vm.InlineDefinitionEditor.IsDirty);
    }

    [Fact]
    public async Task SelectingDeepVerification_LoadsTaskDetails()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.WizardTasks.Add(DeepVerificationTask(
            "verify-1",
            "photos",
            "Succeeded",
            problems: 2,
            outputFolder: @"C:\Verify\verify-1"));
        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();

        Assert.Equal(NamedJobStatus.Failed, vm.SelectedDefinition!.Status);
        Assert.Equal("Failed", vm.SelectedDefinition.StatusText);
        await WaitUntilAsync(() => details.IsDeepVerification && details.DeepVerificationTask is not null);
        Assert.Equal("verify-1", details.RunId);
        Assert.Equal("Status: Problems found", details.StatusText);
        Assert.Contains("2 problems", details.ProgressText);
        Assert.Equal(@"C:\Verify\verify-1", details.JobFolder);
        Assert.Equal(@"C:\Verify\verify-1\deep-verification.md", details.ReportFilePath);
    }

    [Fact]
    public async Task SelectingDeepVerification_LoadsDurableActivityRows()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.WizardTasks.Add(DeepVerificationTask(
            "verify-1",
            "photos",
            "Running",
            problems: 0,
            outputFolder: @"C:\Verify\verify-1",
            activity:
            [
                new WizardTaskActivityDto(
                    Index: 0,
                    Timestamp: Now,
                    RelativePath: @"Brugge\photo.jpg",
                    State: "Hashing",
                    Message: "[firebird left] Endpoint-local deep verification hashing.")
            ]));
        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();

        await WaitUntilAsync(() => details.IsDeepVerification && details.LiveFileEvents.Count == 1);
        var row = Assert.Single(details.LiveFileEvents);
        Assert.Equal(@"Brugge\photo.jpg", row.DisplayPath);
        Assert.Equal("Hashing", row.DisplayState);
        Assert.Contains("Endpoint-local deep verification hashing", row.DisplayMessage);
    }

    [Fact]
    public async Task SelectingDeepVerification_ShowsCompletedProblemRows()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.WizardTasks.Add(DeepVerificationTask(
            "verify-1",
            "photos",
            "Succeeded",
            problems: 2,
            outputFolder: @"C:\Verify\verify-1",
            issues:
            [
                new DeepVerificationIssueDto(
                    Index: 0,
                    PairId: "photos",
                    DisplayName: "Photos",
                    RelativePath: @"Brugge\missing.jpg",
                    Status: "OnlyInLeft",
                    Side: "Left",
                    Message: "File exists only on the left side."),
                new DeepVerificationIssueDto(
                    Index: 1,
                    PairId: "large",
                    DisplayName: "Large files",
                    RelativePath: "movie.mkv",
                    Status: "Mismatched",
                    Side: "Both",
                    Message: "File sizes differ.",
                    LeftSizeBytes: 10,
                    RightSizeBytes: 12)
            ]));
        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();

        await WaitUntilAsync(() => details.IsDeepVerification && details.LiveFileEvents.Count == 2);
        Assert.Equal(
            [@"Photos: Brugge\missing.jpg", "Large files: movie.mkv"],
            details.LiveFileEvents.Select(row => row.DisplayPath));
        Assert.Equal(["Only in left", "Mismatch"], details.LiveFileEvents.Select(row => row.DisplayState));
        Assert.Contains("File exists only on the left side", details.LiveFileEvents[0].DisplayMessage);
        Assert.Contains("Left size: 10", details.LiveFileEvents[1].DisplayMessage);
    }

    [Fact]
    public async Task VerificationKeepsIdenticalRelativePathsInDifferentPairsSeparate()
    {
        var client = new FakeOrchestratorControlClient();
        client.WizardTasks.Add(DeepVerificationTask("verify", "photos", "Running", 0, "output", activity:
        [
            new(0, Now, "shared.txt", "Hashing", "", FolderPairId: "a", FolderPairDisplayName: "Pair 1"),
            new(1, Now, "shared.txt", "Checked", "", FolderPairId: "b", FolderPairDisplayName: "Pair 2")
        ]));
        var details = new JobDetailsViewModel(client);
        await details.LoadDeepVerificationAsync("verify");
        await details.RefreshAsync();
        Assert.Equal(["Pair 1", "Pair 2"], details.LiveFileEvents.Select(row => row.Scope));

        client.WizardTasks[0] = DeepVerificationTask("verify", "photos", "Succeeded", 2, "output", issues:
        [
            new(0, "a", "Pair 1", "shared.txt", "OnlyInLeft", "Left", ""),
            new(1, "b", "Pair 2", "shared.txt", "Mismatched", "Both", "")
        ]);
        await details.RefreshAsync();
        Assert.Equal(["Pair 1", "Pair 2"], details.LiveFileEvents.Select(row => row.Scope));
        Assert.Equal(["Only in left", "Mismatch"], details.LiveFileEvents.Select(row => row.DisplayState));
    }

    [Fact]
    public async Task SelectingDeepVerification_UpdatesRowsWithoutReordering()
    {
        var client = new FakeOrchestratorControlClient();
        SeedDefinition(client, "photos", "Photos backup");
        client.WizardTasks.Add(DeepVerificationTask(
            "verify-1",
            "photos",
            "Running",
            problems: 0,
            outputFolder: @"C:\Verify\verify-1",
            activity:
            [
                new WizardTaskActivityDto(
                    Index: 0,
                    Timestamp: Now,
                    RelativePath: @"Brugge\a.jpg",
                    State: "Hashing",
                    Message: "[firebird left] Endpoint-local deep verification hashing."),
                new WizardTaskActivityDto(
                    Index: 1,
                    Timestamp: Now,
                    RelativePath: @"Brugge\b.jpg",
                    State: "Hashing",
                    Message: "[firebird left] Endpoint-local deep verification hashing.")
            ]));
        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();
        await WaitUntilAsync(() => details.IsDeepVerification && details.LiveFileEvents.Count == 2);
        Assert.Equal([@"Brugge\a.jpg", @"Brugge\b.jpg"], details.LiveFileEvents.Select(row => row.DisplayPath));

        client.WizardTasks[0] = DeepVerificationTask(
            "verify-1",
            "photos",
            "Running",
            problems: 0,
            outputFolder: @"C:\Verify\verify-1",
            activity:
            [
                new WizardTaskActivityDto(
                    Index: 0,
                    Timestamp: Now.AddSeconds(1),
                    RelativePath: @"Brugge\a.jpg",
                    State: "Checked",
                    Message: "[aegis right] Endpoint-local deep verification checked."),
                new WizardTaskActivityDto(
                    Index: 1,
                    Timestamp: Now,
                    RelativePath: @"Brugge\b.jpg",
                    State: "Hashing",
                    Message: "[firebird left] Endpoint-local deep verification hashing.")
            ]);

        await details.RefreshAsync();

        Assert.Equal([@"Brugge\a.jpg", @"Brugge\b.jpg"], details.LiveFileEvents.Select(row => row.DisplayPath));
        Assert.Equal("OK", details.LiveFileEvents[0].DisplayState);
    }

    private static void SeedDefinition(
        FakeOrchestratorControlClient client,
        string key,
        string displayName,
        IReadOnlyList<FolderPairDto>? pairs = null)
    {
        var folderPairs = pairs ??
        [
            Pair("photos", "Photos", @"D:\Photos", @"H:\Photos")
        ];
        var profile = new ProfileDto("1", key, displayName, folderPairs, []);
        client.Profiles.Add(new ProfileSummaryDto(
            key,
            $@"C:\profiles\{key}.profile.json",
            key,
            displayName,
            folderPairs.Count,
            DefinitionId: key));
        client.ProfilesByName[key] = profile;
    }

    private static FolderPairDto Pair(string id, string display, string left, string right) =>
        new(
            id, display, true,
            left, right,
            null, null,
            "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
            "Ignore", "LeaveUnresolved");

    // Supplies delayed folder picker state for jobs list view model.
    private sealed class DelayedFolderPicker(string pickedPath) : IFolderPicker
    {
        private readonly TaskCompletionSource _complete =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Requested { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<string?> PickFolderAsync(string? title = null, string? initialPath = null)
        {
            Requested.TrySetResult();
            await _complete.Task;
            return pickedPath;
        }

        public void Complete() => _complete.TrySetResult();
    }

    private static WizardTaskDto DeepVerificationTask(
        string taskId,
        string jobDefinitionName,
        string status,
        int problems,
        string outputFolder,
        IReadOnlyList<WizardTaskActivityDto>? activity = null,
        IReadOnlyList<DeepVerificationIssueDto>? issues = null) =>
        new(
            TaskId: taskId,
            Kind: "DeepVerification",
            Status: status,
            CreatedAt: Now,
            StartedAt: Now,
            CompletedAt: status is "Queued" or "Running" or "Cancelling" ? null : Now.AddMinutes(1),
            Progress: new WizardTaskProgressDto(
                status == "Succeeded" ? "Deep verification complete." : "Deep verifying...",
                FilesProcessed: 12,
                ErrorCount: 1,
                BytesProcessed: 4096,
                CurrentPath: null),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: status == "Failed" ? "Deep verification failed." : null,
            DeepVerificationResult: status == "Succeeded"
                ? new DeepVerificationResultDto(
                    RunId: taskId,
                    OutputFolder: outputFolder,
                    MarkdownReportPath: Path.Combine(outputFolder, "deep-verification.md"),
                    JsonReportPath: Path.Combine(outputFolder, "deep-verification.json"),
                    PairCount: 1,
                    TotalEntries: 12,
                    Matched: Math.Max(0, 12 - problems),
                    Mismatched: problems,
                    OnlyInLeft: 0,
                    OnlyInRight: 0,
                    Unstable: 0,
                    Errors: 1,
                    Problems: problems,
                    Issues: issues)
                : null,
            JobDefinitionName: jobDefinitionName,
            Activity: activity,
            JobDefinitionId: jobDefinitionName);

    private static WizardTaskDto RunPreparationTask(
        string taskId,
        string jobDefinitionName,
        string status) =>
        new(
            TaskId: taskId,
            Kind: "RunPreparation",
            Status: status,
            CreatedAt: Now,
            StartedAt: Now,
            CompletedAt: status is "Queued" or "Running" or "Cancelling" ? null : Now.AddMinutes(1),
            Progress: new WizardTaskProgressDto(
                status == "Cancelling" ? "Cancelling..." : "Preparing run...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 0,
                CurrentPath: null),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            JobDefinitionName: jobDefinitionName, JobDefinitionId: jobDefinitionName);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(2);
        while (!condition() && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(10);
        Assert.True(condition());
    }
}
