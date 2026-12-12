namespace AegisSync.Presentation.Tests;

// Checks navigation and the shell's response to run and definition requests.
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

    [Fact]
    public async Task StartRunFromProfileRequest_ContainsCancellationWithoutThrowing()
    {
        var client = new FakeOrchestratorControlClient();
        var summary = SeedRunnableProfile(client);
        client.RunPreparationResultFactory = _ => throw new OperationCanceledException("cancelled");
        var vm = CreateViewModel(client);

        await vm.StartRunFromProfileRequestAsync(summary);

        Assert.Equal(AppPage.NewJob, vm.CurrentPage);
        Assert.Equal("Run preparation was cancelled.", vm.NewJob.WizardStatusText);
    }

    [Fact]
    public async Task InitializeStartup_LoadsJobsBeforeNewJobCleanupCompletes()
    {
        var client = new FakeOrchestratorControlClient
        {
            ClearWizardTasksDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            ClearWizardTasksRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        SeedRunnableProfile(client);
        var vm = CreateViewModel(client);

        await vm.InitializeStartupAsync();
        await client.ClearWizardTasksRequestedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(vm.JobsList.IsLoading);
        Assert.Single(vm.JobsList.JobDefinitions);
        Assert.Equal(0, client.ClearWizardTaskCalls);

        client.ClearWizardTasksDelayGate.SetResult();
        await WaitUntilAsync(() => client.ClearWizardTaskCalls == 1);
    }

    [Fact]
    public async Task StartRunFromProfileRequest_WaitsForStartupCleanupBeforeStartingPreparation()
    {
        var client = new FakeOrchestratorControlClient
        {
            ClearWizardTasksDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            ClearWizardTasksRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            RunPreparationTaskStartedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var summary = SeedRunnableProfile(client);
        client.StartRunPreparationTaskFactory = request =>
            Task.FromResult(SucceededRunPreparationTask(request));
        var vm = CreateViewModel(client);

        await vm.InitializeStartupAsync();
        await client.ClearWizardTasksRequestedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var runTask = vm.StartRunFromProfileRequestAsync(summary);
        var startedBeforeCleanupFinished = await Task.WhenAny(
            client.RunPreparationTaskStartedSignal.Task,
            Task.Delay(100)) == client.RunPreparationTaskStartedSignal.Task;

        Assert.False(startedBeforeCleanupFinished);

        client.ClearWizardTasksDelayGate.SetResult();
        await client.RunPreparationTaskStartedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await runTask;
    }

    [Fact]
    public async Task StartRunFromProfileRequest_DuringStartupRefreshWaitsForNewJobCleanupBeforePreparation()
    {
        var client = new FakeOrchestratorControlClient
        {
            ClearWizardTasksDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            ClearWizardTasksRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            ListJobsDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            ListJobsRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            RunPreparationTaskStartedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var summary = SeedRunnableProfile(client);
        client.StartRunPreparationTaskFactory = request =>
            Task.FromResult(SucceededRunPreparationTask(request));
        var vm = CreateViewModel(client);

        var startupTask = vm.InitializeStartupAsync();
        await client.ListJobsRequestedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var runTask = vm.StartRunFromProfileRequestAsync(summary);
        var startedBeforeCleanupFinished = await Task.WhenAny(
            client.RunPreparationTaskStartedSignal.Task,
            Task.Delay(100)) == client.RunPreparationTaskStartedSignal.Task;

        Assert.False(startedBeforeCleanupFinished);

        client.ClearWizardTasksDelayGate.SetResult();
        await client.RunPreparationTaskStartedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));

        client.ListJobsDelayGate.SetResult();
        await startupTask;
        await runTask;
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

    private static ProfileSummaryDto SeedRunnableProfile(FakeOrchestratorControlClient client)
    {
        var summary = new ProfileSummaryDto("photos", @"C:\profiles\photos.profile.json", "p1", "Photos", 1);
        client.Profiles.Add(summary);
        client.ProfilesByName["photos"] = new ProfileDto(
            "1",
            "p1",
            "Photos",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1",
                    "Photos",
                    true,
                    @"D:\Photos",
                    @"E:\Backup\Photos",
                    null,
                    null,
                    "OneWayLeftToRight",
                    "Checksum",
                    "ModifiedAndNewFilesOnly",
                    "ReportOnly",
                    "LeaveUnresolved")
            ],
            Endpoints: []);
        return summary;
    }

    private static WizardTaskDto SucceededRunPreparationTask(RunPreparationRequestDto request)
    {
        var now = DateTimeOffset.UtcNow;
        var plan = new PlanResultDto(
            @"C:\scratch\photos.plan.json",
            @"D:\Photos",
            @"E:\Backup\Photos",
            request.FolderPairs[0].SyncMode,
            request.FolderPairs[0].CompareMode,
            TotalActions: 1,
            CopyNew: 1,
            CopyOverwrite: 0,
            Verify: 0,
            Report: 0,
            TotalCopyBytes: 10,
            Actions:
            [
                new PlanActionDto("act-0001", "photo.jpg", "CopyNew", "MissingRight", 10)
            ]);
        var result = new RunPreparationResultDto(
            [plan],
            new PreflightResultDto([]),
            new RunPreparationSnapshotDto(
                "prep-1",
                "Succeeded",
                TotalPairs: 1,
                PlansPrepared: 1,
                FilesHashed: 0,
                BytesHashed: 0,
                Endpoints: []),
            [
                new RunPreparationPairResultDto(
                    request.FolderPairs[0].Id,
                    request.FolderPairs[0].DisplayName,
                    request.FolderPairs[0].LeftPath,
                    request.FolderPairs[0].RightPath,
                    "Planned",
                    plan)
            ]);

        return new WizardTaskDto(
            "wiz-started",
            "RunPreparation",
            "Succeeded",
            now,
            now,
            now,
            new WizardTaskProgressDto("Preparation complete.", 1, 0, 10, null),
            PlanResult: null,
            PreflightResult: result.Preflight,
            ErrorMessage: null,
            RunPreparationResult: result,
            PreparationSnapshot: result.Snapshot);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(2);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (condition())
                return;

            await Task.Delay(10);
        }

        Assert.True(condition());
    }
}
