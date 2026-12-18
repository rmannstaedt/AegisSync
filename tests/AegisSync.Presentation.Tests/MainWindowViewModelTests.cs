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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TitleBarClosePreservesReviewUntilDiscardIsAcknowledged(bool timeout)
    {
        var client = new FakeOrchestratorControlClient
        {
            DiscardFailure = timeout ? new TaskCanceledException("offline") : new HttpRequestException("offline")
        };
        var vm = CreateViewModel(client);
        vm.CurrentPage = AppPage.NewJob;
        vm.NewJob.CurrentStep = WizardStep.PlanReview;
        vm.NewJob.PlanReviewStep.Load(new("draft", "L", "R", "OneWayLeftToRight", "Fast", 1, 1, 0, 0, 10,
            [new("act", "file", "CopyNew", "MissingRight", 10)]));
        Assert.True(await vm.TryNavigateToJobsForWindowCloseAsync());
        Assert.Equal(1, client.DiscardReviewCalls);
        Assert.Equal(AppPage.NewJob, vm.CurrentPage);
        Assert.Single(vm.NewJob.PlanReviewStep.Actions);
        Assert.Contains("offline", vm.NewJob.SubmitMessage);

        client.DiscardFailure = null;
        Assert.True(await vm.TryNavigateToJobsForWindowCloseAsync());
        Assert.Equal(2, client.DiscardReviewCalls);
        Assert.Equal(AppPage.Jobs, vm.CurrentPage);
        Assert.Empty(vm.NewJob.PlanReviewStep.Actions);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartupAppliesOneSavedSoundPreferenceBeforeProfileDefaults(bool legacy)
    {
        var client = new FakeOrchestratorControlClient
        {
            FirstProfileListDelayGate = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        client.Health = client.Health with
        {
            Configuration = legacy ? null : new() { UserInterface = new() { PlayCompletionSounds = false } }
        };
        var vm = CreateViewModel(client);
        await vm.InitializeStartupAsync();
        Assert.Equal(legacy, vm.JobsList.PlayCompletionSounds);
        Assert.Equal(legacy, vm.JobDetails.PlayCompletionSounds);
        Assert.Equal(legacy, vm.NewJob.PlayCompletionSounds);
        Assert.Equal(legacy, vm.NewJob.RunDetails.PlayCompletionSounds);
        client.FirstProfileListDelayGate.SetResult();
    }

    [Fact]
    public async Task InitializeStartup_LoadsJobsBeforeNewJobDefaultsCompletes()
    {
        var client = new FakeOrchestratorControlClient
        {
            FirstProfileListDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            ListProfilesRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        SeedRunnableProfile(client);
        var vm = CreateViewModel(client);

        await vm.InitializeStartupAsync();
        await client.ListProfilesRequestedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(vm.JobsList.IsLoading);
        Assert.Single(vm.JobsList.JobDefinitions);
        Assert.Equal(0, client.ClearWizardTaskCalls);

        client.FirstProfileListDelayGate.SetResult();
        Assert.Equal(0, client.ClearWizardTaskCalls);
    }

    [Fact]
    public async Task StartRunFromProfileRequest_WaitsForStartupDefaultsBeforeStartingPreparation()
    {
        var client = new FakeOrchestratorControlClient
        {
            FirstProfileListDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            ListProfilesRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            RunPreparationTaskStartedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var summary = SeedRunnableProfile(client);
        client.StartRunPreparationTaskFactory = request =>
            Task.FromResult(SucceededRunPreparationTask(request));
        var vm = CreateViewModel(client);

        await vm.InitializeStartupAsync();
        await client.ListProfilesRequestedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var runTask = vm.StartRunFromProfileRequestAsync(summary);
        var startedBeforeDefaultsFinished = await Task.WhenAny(
            client.RunPreparationTaskStartedSignal.Task,
            Task.Delay(100)) == client.RunPreparationTaskStartedSignal.Task;

        Assert.False(startedBeforeDefaultsFinished);

        client.FirstProfileListDelayGate.SetResult();
        await client.RunPreparationTaskStartedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await runTask;
    }

    [Fact]
    public async Task StartRunFromProfileRequest_DuringStartupRefreshWaitsForNewJobDefaultsBeforePreparation()
    {
        var client = new FakeOrchestratorControlClient
        {
            FirstProfileListDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            ListProfilesRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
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
        var startedBeforeDefaultsFinished = await Task.WhenAny(
            client.RunPreparationTaskStartedSignal.Task,
            Task.Delay(100)) == client.RunPreparationTaskStartedSignal.Task;

        Assert.False(startedBeforeDefaultsFinished);

        client.FirstProfileListDelayGate.SetResult();
        await client.RunPreparationTaskStartedSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));

        client.ListJobsDelayGate.SetResult();
        await startupTask;
        await runTask;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EarlierHealthResponseCannotUndoSavedSoundAndSafetySettings(bool refreshProfiles)
    {
        var client = new FakeOrchestratorControlClient();
        var previous = client.Health with { Configuration = new() };
        var delayed = new TaskCompletionSource<OrchestratorHealth>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ReadHealth = () => delayed.Task;
        var vm = CreateViewModel(client);
        await vm.Settings.LoadConfigurationAsync();
        vm.NewJob.PlanReviewStep.Load(new("draft", "L", "R", "OneWayLeftToRight", "Fast", 1, 1, 0, 0, 10,
            [new PlanActionDto("act-0001", "photo.jpg", "CopyNew", "MissingRight", 10)]));
        Assert.False(vm.NewJob.PlanReviewStep.HasSafetyWarning);

        var refresh = refreshProfiles ? vm.NewJob.RefreshProfilesAsync() : vm.ServiceStatus.RefreshAsync();
        Assert.False(refresh.IsCompleted);
        vm.Settings.PlayCompletionSounds = false;
        vm.Settings.MinimumActionCountForNewExtensionWave = 1;
        await vm.Settings.SaveConfigurationAsync();
        Assert.Null(vm.Settings.ConfigurationErrorMessage);
        Assert.True(vm.NewJob.PlanReviewStep.HasSafetyWarning);
        delayed.SetResult(previous);
        await refresh;

        Assert.False(vm.JobsList.PlayCompletionSounds);
        Assert.False(vm.JobDetails.PlayCompletionSounds);
        Assert.False(vm.NewJob.PlayCompletionSounds);
        Assert.False(vm.NewJob.RunDetails.PlayCompletionSounds);
        Assert.True(vm.NewJob.PlanReviewStep.HasSafetyWarning);
    }

    [Fact]
    public async Task FailedNewerHealthRequestDoesNotDiscardEarlierSuccessfulConfiguration()
    {
        var client = new FakeOrchestratorControlClient();
        var delayed = new TaskCompletionSource<OrchestratorHealth>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ReadHealth = () => delayed.Task;
        var vm = CreateViewModel(client);
        var startup = vm.ServiceStatus.RefreshAsync();
        Assert.False(startup.IsCompleted);
        client.ThrowOnHealth = true;
        await vm.NewJob.RefreshProfilesAsync();
        Assert.False(vm.JobsList.PlayCompletionSounds);

        delayed.SetResult(client.Health with { Configuration = new() });
        await startup;
        Assert.True(vm.JobsList.PlayCompletionSounds);
        Assert.True(vm.JobDetails.PlayCompletionSounds);
        Assert.True(vm.NewJob.RunDetails.PlayCompletionSounds);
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
                    "Ignore",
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
            Skipped: 0,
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
