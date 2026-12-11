namespace AegisSync.Application.Tests;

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
        var service = new SetupDataResetService(jobs, tasks, cleaner);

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
        var service = new SetupDataResetService(new FakeJobStore(), tasks, cleaner);

        var result = await service.ResetAsync(Request(Target("Scratch", "scratch", SetupDataResetTargetKind.WizardScratch)));

        Assert.False(result.Succeeded);
        Assert.Equal("active-wizard-tasks-present", result.ErrorCode);
        Assert.Equal(["wiz-running"], result.ActiveWizardTaskIds);
        Assert.Empty(cleaner.Calls);
    }

    [Fact]
    public async Task ResetAsync_UsesOwnedRootModeForKnownOperationalDefaults()
    {
        var cleaner = new RecordingCleaner();
        var service = new SetupDataResetService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner);

        var result = await service.ResetAsync(Request(
            Target("Jobs", "jobs", SetupDataResetTargetKind.JobsRoot, isKnownOwnedRoot: true)));

        Assert.True(result.Succeeded);
        var call = Assert.Single(cleaner.Calls);
        Assert.Equal(SetupDataResetCleanupMode.OwnedRootContents, call.Mode);
        var path = Assert.Single(result.Paths);
        Assert.Equal(SetupDataResetCleanupMode.OwnedRootContents, path.Mode);
    }

    [Fact]
    public async Task ResetAsync_UsesArtifactOnlyModeForConfiguredContainers()
    {
        var cleaner = new RecordingCleaner();
        var service = new SetupDataResetService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner);

        var result = await service.ResetAsync(Request(Target("Profiles", "profiles", SetupDataResetTargetKind.Profiles)));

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
        var service = new SetupDataResetService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner);

        var result = await service.ResetAsync(Request(Target("Scratch", "scratch", SetupDataResetTargetKind.WizardScratch)));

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
        var service = new SetupDataResetService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner);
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
        var service = new SetupDataResetService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner);

        var result = await service.ResetAsync(Request(Target("Submit queue", "submit", SetupDataResetTargetKind.SubmitQueue)));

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
        var service = new SetupDataResetService(new FakeJobStore(), new InMemoryWizardTaskStore(), cleaner);

        var result = await service.PreviewAsync(Request(Target("Jobs", "jobs", SetupDataResetTargetKind.JobsRoot)));

        Assert.True(result.Succeeded);
        Assert.Empty(cleaner.Calls);
        var previewPath = Assert.Single(result.Paths);
        Assert.Equal("Jobs", previewPath.Name);
        Assert.Equal(SetupDataResetPreviewPathStatus.WouldDelete, previewPath.Status);
        Assert.Equal(SetupDataResetPreviewItemKind.Directory, Assert.Single(previewPath.Entries).Kind);
        Assert.Single(cleaner.PreviewCalls);
    }

    private static SetupDataResetRequest Request(params SetupDataResetTarget[] targets) => new(targets);

    private static SetupDataResetTarget Target(
        string name,
        string folderName,
        SetupDataResetTargetKind kind,
        bool isKnownOwnedRoot = false) =>
        new(name, TestPath(folderName), kind, isKnownOwnedRoot);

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
            CancellationToken cancellationToken = default)
        {
            Calls.Add(target);
            return Task.FromResult(_result);
        }
    }

    private sealed class InMemoryWizardTaskStore : IWizardTaskStore
    {
        private readonly List<WizardTaskDto> _tasks = [];

        public WizardTaskDto? Read(string taskId) =>
            _tasks.FirstOrDefault(t => string.Equals(t.TaskId, taskId, StringComparison.OrdinalIgnoreCase));

        public IReadOnlyList<WizardTaskDto> List() => _tasks.ToArray();

        public void Save(WizardTaskDto task) => _tasks.Add(task);

        public bool Delete(string taskId) => _tasks.RemoveAll(t => t.TaskId == taskId) > 0;

        public int DeleteAll()
        {
            var count = _tasks.Count;
            _tasks.Clear();
            return count;
        }
    }

    private sealed class FakeJobStore(IReadOnlyList<JobSummary>? nonTerminalJobs = null) : IJobStore
    {
        public Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(nonTerminalJobs ?? []);

        public Task<JobHandle> CreateJobAsync(
            SyncPlan plan,
            string? profileId = null,
            string? displayName = null,
            CancellationToken cancellationToken = default,
            string? folderPairId = null) =>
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
