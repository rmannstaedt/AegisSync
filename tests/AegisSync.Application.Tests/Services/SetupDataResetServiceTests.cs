namespace AegisSync.Application.Tests;

// Verifies setup data reset service behavior against its callers' expectations.
public sealed class SetupDataResetServiceTests
{
    [Fact]
    public async Task ResetAsync_RejectsNonTerminalJobsBeforeCleaning()
    {
        var jobs = new FakeJobStore(
        [
            new JobSummary("active-run", DateTimeOffset.UtcNow, TestPath("jobs", "active-run"), JobStatus.Running)
        ]);
        var tasks = new InMemoryWizardTaskStore();
        var cleaner = new RecordingCleaner();
        var service = CreateService(jobs, tasks, cleaner);

        var result = await service.ResetAsync(Request(Target("Jobs", "jobs", SetupDataResetTargetKind.JobsRoot)));

        Assert.False(result.Succeeded);
        Assert.Equal("active-jobs-present", result.ErrorCode);
        Assert.Equal(["active-run"], result.ActiveRunIds);
        Assert.Empty(cleaner.Calls);
    }

    [Fact]
    public async Task ResetAsync_RejectsNonTerminalWizardTasksBeforeCleaning()
    {
        var tasks = new InMemoryWizardTaskStore();
        tasks.Save(WizardTask("wiz-running", "Running"));
        var cleaner = new RecordingCleaner();
        var service = CreateService(new FakeJobStore(), tasks, cleaner);

        var result = await service.ResetAsync(Request(Target("Scratch", "scratch", SetupDataResetTargetKind.WizardScratch)));

        Assert.False(result.Succeeded);
        Assert.Equal("active-wizard-tasks-present", result.ErrorCode);
        Assert.Equal(["wiz-running"], result.ActiveWizardTaskIds);
        Assert.Empty(cleaner.Calls);
    }

    [Fact]
    public async Task PreviewAndReset_RejectAcceptedRunsBeforeAJobIsMaterialized()
    {
        var cleaner = new RecordingCleaner();
        var service = CreateService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner, ["queued-run"]);
        var request = Request(Target("Jobs", "jobs", SetupDataResetTargetKind.JobsRoot));

        var preview = await service.PreviewAsync(request);
        var result = await service.ResetAsync(request with { PreviewRevision = "prior-preview" });

        Assert.Equal("accepted-work-present", preview.ErrorCode);
        Assert.Equal("accepted-work-present", result.ErrorCode);
        Assert.Equal(["queued-run"], result.ActiveRunIds);
        Assert.Empty(cleaner.PreviewCalls);
        Assert.Empty(cleaner.Calls);
    }

    [Fact]
    public async Task ResetAsync_RecordsAnInterruptedTargetAndStopsBeforeTheNextOne()
    {
        var journal = new RecordingJournal();
        var cleaner = new RecordingCleaner(new SetupDataResetCleanupResult(
            true, 1, SetupDataResetPathStatus.Rejected, "An approved directory gained an entry."));
        var service = CreateService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner, journal: journal);
        var request = Request(
            Target("Jobs", "jobs", SetupDataResetTargetKind.JobsRoot),
            Target("Profiles", "profiles", SetupDataResetTargetKind.Profiles));

        var result = await ResetConfirmedAsync(service, request);

        Assert.Equal("clear-interrupted", result.ErrorCode);
        Assert.Single(cleaner.Calls);
        Assert.Collection(journal.Entries,
            started =>
            {
                Assert.Equal(SetupDataCleanupState.InProgress, started.State);
                Assert.Equal(2, started.Scope.Count);
                Assert.Empty(started.Results);
            },
            interrupted =>
            {
                Assert.Equal(result.OperationId, interrupted.OperationId);
                Assert.Equal(SetupDataCleanupState.Interrupted, interrupted.State);
                Assert.Equal("Jobs", Assert.Single(interrupted.Results).Name);
                Assert.Equal(1, Assert.Single(interrupted.Results).DeletedEntries);
            });
    }

    [Fact]
    public async Task ResetAsync_RequiresCurrentPreviewBeforeCleaning()
    {
        var cleaner = new RecordingCleaner();
        var service = CreateService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner);
        var request = Request(Target("Jobs", "jobs", SetupDataResetTargetKind.JobsRoot));

        var missing = await service.ResetAsync(request);
        var stale = await service.ResetAsync(request with { PreviewRevision = "old" });

        Assert.Equal("clear-preview-required", missing.ErrorCode);
        Assert.Equal("stale-clear-preview", stale.ErrorCode);
        Assert.Empty(cleaner.Calls);
    }

    [Fact]
    public async Task ResetAsync_UsesArtifactOnlyModeForConfiguredContainers()
    {
        var cleaner = new RecordingCleaner();
        var service = CreateService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner);

        var result = await ResetConfirmedAsync(service, Request(Target("Profiles", "profiles", SetupDataResetTargetKind.Profiles)));

        Assert.True(result.Succeeded);
        var call = Assert.Single(cleaner.Calls);
        Assert.Equal(SetupDataResetCleanupMode.OwnedArtifactsOnly, call.Mode);
        var path = Assert.Single(result.Paths);
        Assert.Equal(SetupDataResetCleanupMode.OwnedArtifactsOnly, path.Mode);
    }

    [Fact]
    public async Task ResetAsync_UsesOwnedRootModeForValidOwnershipMarker()
    {
        var cleaner = new RecordingCleaner(hasValidOwnershipMarker: true);
        var service = CreateService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner);

        var result = await ResetConfirmedAsync(service, Request(Target("Scratch", "scratch", SetupDataResetTargetKind.WizardScratch)));

        Assert.True(result.Succeeded);
        var call = Assert.Single(cleaner.Calls);
        Assert.Equal(SetupDataResetCleanupMode.OwnedRootContents, call.Mode);
        var path = Assert.Single(result.Paths);
        Assert.Equal(SetupDataResetCleanupMode.OwnedRootContents, path.Mode);
    }

    [Fact]
    public async Task ResetAsync_RejectsFilesystemRootWithoutCleaning()
    {
        var cleaner = new RecordingCleaner();
        var service = CreateService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner);
        var root = Path.GetPathRoot(Path.GetFullPath(TestPath("jobs")))!;

        var result = await service.ResetAsync(new SetupDataResetRequest(
        [
            new SetupDataResetTarget("Unsafe", root, SetupDataResetTargetKind.JobsRoot)
        ]));

        Assert.False(result.Succeeded);
        Assert.Equal("unsafe-clear-target", result.ErrorCode);
        var path = Assert.Single(result.Paths);
        Assert.Equal(SetupDataResetPathStatus.Rejected, path.Status);
        Assert.Empty(cleaner.Calls);
    }

    [Fact]
    public async Task ResetAsync_ReturnsCleanerOutcomePerTarget()
    {
        var cleaner = new RecordingCleaner(
            new SetupDataResetCleanupResult(
                WasPresent: true,
                DeletedEntries: 2,
                SetupDataResetPathStatus.Cleared));
        var service = CreateService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner);

        var result = await ResetConfirmedAsync(service, Request(Target("Submit queue", "submit", SetupDataResetTargetKind.SubmitQueue)));

        Assert.True(result.Succeeded);
        var path = Assert.Single(result.Paths);
        Assert.Equal("Submit queue", path.Name);
        Assert.True(path.WasPresent);
        Assert.Equal(2, path.DeletedEntries);
        Assert.Equal(SetupDataResetPathStatus.Cleared, path.Status);
    }

    [Fact]
    public async Task PreviewAsync_ReturnsCleanerEntriesWithoutCleaning()
    {
        var cleaner = new RecordingCleaner(
            preview: new SetupDataResetCleanupPreview(
                WasPresent: true,
                Entries: [new SetupDataResetPreviewItem(TestPath("jobs", "run-1"), SetupDataResetPreviewItemKind.Directory)],
                SetupDataResetPreviewPathStatus.WouldDelete));
        var service = CreateService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner);

        var result = await service.PreviewAsync(Request(Target("Jobs", "jobs", SetupDataResetTargetKind.JobsRoot)));

        Assert.True(result.Succeeded);
        Assert.Empty(cleaner.Calls);
        var previewPath = Assert.Single(result.Paths);
        Assert.Equal("Jobs", previewPath.Name);
        Assert.Equal(SetupDataResetPreviewPathStatus.WouldDelete, previewPath.Status);
        Assert.Equal(SetupDataResetPreviewItemKind.Directory, Assert.Single(previewPath.Entries).Kind);
        Assert.Single(cleaner.PreviewCalls);
    }

    private static SetupDataResetService CreateService(
        IJobStore jobs,
        IWizardTaskActivity wizardActivity,
        ISetupDataCleaner cleaner,
        IReadOnlyList<string>? acceptedRuns = null,
        RecordingJournal? journal = null) =>
        new(jobs, wizardActivity, cleaner, new SetupGate(), new AdmissionQueue(acceptedRuns ?? []),
            journal ?? new RecordingJournal());

    private static async Task<SetupDataResetResult> ResetConfirmedAsync(
        SetupDataResetService service, SetupDataResetRequest request)
    {
        var preview = await service.PreviewAsync(request);
        Assert.True(preview.Succeeded);
        return await service.ResetAsync(request with { PreviewRevision = preview.Revision });
    }

    // Supplies setup gate state for setup data reset service.
    private sealed class SetupGate : ISetupWorkGate, IAsyncDisposable
    {
        public Task<IAsyncDisposable> EnterAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IAsyncDisposable>(this);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // Records journal interactions so the test can assert what was sent.
    private sealed class RecordingJournal : ISetupDataCleanupJournal
    {
        public List<SetupDataCleanupAttempt> Entries { get; } = [];

        public Task SaveAsync(SetupDataCleanupAttempt attempt, CancellationToken cancellationToken = default)
        {
            Entries.Add(attempt);
            return Task.CompletedTask;
        }
    }

    // Supplies admission queue state for setup data reset service.
    private sealed class AdmissionQueue(IReadOnlyList<string> accepted) : IJobAdmissionQueue
    {
        public bool HasPendingSubmission(string runId) => accepted.Contains(runId);

        public string ApprovedPlanPath(string runId) => throw new NotSupportedException();

        public string SubmitPath(string runId, bool groupChild) => throw new NotSupportedException();

        public Task StageAsync(
            SyncPlan plan, OrchestratorPlanSubmissionRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> ListAcceptedRunIdsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(accepted);
    }

    private static SetupDataResetRequest Request(params SetupDataResetTarget[] targets) => new(targets);

    private static SetupDataResetTarget Target(
        string name,
        string folderName,
        SetupDataResetTargetKind kind) =>
        new(name, TestPath(folderName), kind);

    private static string TestPath(params string[] parts) =>
        Path.Combine([Path.GetTempPath(), "AegisSyncResetTests", .. parts]);

    private static WizardTaskDto WizardTask(string taskId, string status) => new(
        TaskId: taskId,
        Kind: "Scan",
        Status: status,
        CreatedAt: DateTimeOffset.UtcNow,
        StartedAt: null,
        CompletedAt: null,
        Progress: new WizardTaskProgressDto("Testing.", 0, 0, 0, null),
        PlanResult: null,
        PreflightResult: null,
        ErrorMessage: null);

    // Records cleaner interactions so the test can assert what was sent.
    private sealed class RecordingCleaner : ISetupDataCleaner
    {
        private readonly SetupDataResetCleanupResult _result;
        private readonly SetupDataResetCleanupPreview _preview;
        private readonly bool _hasValidOwnershipMarker;

        public RecordingCleaner()
            : this(new SetupDataResetCleanupResult(
                WasPresent: true,
                DeletedEntries: 1,
                SetupDataResetPathStatus.Cleared))
        {
        }

        public RecordingCleaner(
            SetupDataResetCleanupResult? result = null,
            SetupDataResetCleanupPreview? preview = null,
            bool hasValidOwnershipMarker = false)
        {
            _result = result ?? new SetupDataResetCleanupResult(
                WasPresent: true,
                DeletedEntries: 1,
                SetupDataResetPathStatus.Cleared);
            _preview = preview ?? new SetupDataResetCleanupPreview(
                WasPresent: true,
                Entries: [new SetupDataResetPreviewItem(TestPath("preview"), SetupDataResetPreviewItemKind.Directory)],
                SetupDataResetPreviewPathStatus.WouldDelete);
            _hasValidOwnershipMarker = hasValidOwnershipMarker;
        }

        public List<SetupDataResetCleanupTarget> Calls { get; } = [];
        public List<SetupDataResetCleanupTarget> PreviewCalls { get; } = [];

        public Task<bool> HasValidOwnershipMarkerAsync(
            string path,
            SetupDataResetTargetKind kind,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_hasValidOwnershipMarker);

        public Task<SetupDataResetCleanupPreview> PreviewAsync(
            SetupDataResetCleanupTarget target,
            CancellationToken cancellationToken = default)
        {
            PreviewCalls.Add(target);
            return Task.FromResult(_preview);
        }

        public Task<SetupDataResetCleanupResult> CleanAsync(
            SetupDataResetCleanupTarget target,
            SetupDataResetCleanupPreview approved,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(target);
            return Task.FromResult(_result);
        }
    }

    // Keeps wizard task store state in memory so tests can inspect its application-level effects.
    private sealed class InMemoryWizardTaskStore : IWizardTaskActivity
    {
        private readonly List<WizardTaskDto> _tasks = [];

        public IReadOnlyList<string> ListActiveTaskIds(CancellationToken ct = default) =>
            _tasks.Select(t => t.TaskId).ToArray();

        public void Save(WizardTaskDto task) => _tasks.Add(task);

    }

    // Provides a controllable job store so the test can exercise its caller in isolation.
    private sealed class FakeJobStore(IReadOnlyList<JobSummary>? nonTerminalJobs = null) : IJobStore
    {
        public Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(nonTerminalJobs ?? []);

        public Task<JobHandle> CreateJobAsync(
            SyncPlan plan,
            string? profileId = null,
            string? displayName = null,
            CancellationToken cancellationToken = default,
            string? folderPairId = null,
            JobExecutionDispatchProof? dispatchProof = null,
            JobRecoveryContext? recovery = null) =>
            throw new NotSupportedException();

        public Task<JobHandle> LoadJobAsync(string runId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task UpdateStatusAsync(JobHandle job, JobStatus status, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task UpdateExecutionDispatchProofAsync(
            JobHandle job,
            JobExecutionDispatchProof proof,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task WriteCurrentStateAsync(
            JobHandle job,
            IReadOnlyList<ActionCurrentState> states,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task WriteReportAsync(
            JobHandle job,
            string reportFileName,
            string content,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
