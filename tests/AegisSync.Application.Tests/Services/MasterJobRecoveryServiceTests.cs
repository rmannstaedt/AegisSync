namespace AegisSync.Application.Tests;

public sealed class MasterJobRecoveryServiceTests
{
    private const string Jobs = @"H:\AegisSyncJobs";
    private const string SourceEndpointJobs = @"F:\AegisSyncJobs";
    private static readonly DateTimeOffset Now = new(2026, 5, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RecoverAsync_NoNonTerminalJobs_ReportsEmpty()
    {
        var store = new InMemoryJobStore();
        var executor = new RecordingInnerExecutor();
        var svc = BuildRecovery(store, executor);

        var report = await svc.RecoverAsync(Jobs);

        Assert.Empty(report.Jobs);
        Assert.False(executor.WasInvoked);
    }

    [Fact]
    public async Task RecoverAsync_RunningJob_GetsExecutedAndMarkedCompleted()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("run-1", JobStatus.Running, "act-0001");
        var executor = new RecordingInnerExecutor();
        var svc = BuildRecovery(store, executor);

        var report = await svc.RecoverAsync(Jobs);

        var recovered = Assert.Single(report.Jobs);
        Assert.Equal("run-1", recovered.RunId);
        Assert.Equal(RecoveryOutcome.Completed, recovered.Outcome);
        Assert.Equal([JobStatus.Completed], store.StatusTransitionsFor(job.RunId));
        Assert.True(executor.WasInvoked);
    }

    [Fact]
    public async Task RecoverAsync_UserCancelDuringExecution_MarksJobCancelled()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("run-1", JobStatus.Running, "act-0001");
        var executor = new UserCancelExecutor();
        var svc = BuildRecovery(store, executor);

        var report = await svc.RecoverAsync(Jobs);

        var recovered = Assert.Single(report.Jobs);
        Assert.Equal("run-1", recovered.RunId);
        Assert.Equal(RecoveryOutcome.Cancelled, recovered.Outcome);
        Assert.Equal([JobStatus.Cancelled], store.StatusTransitionsFor(job.RunId));
        Assert.Contains("report.md", store.ReportsFor(job.RunId).Keys);
        Assert.Contains("report.json", store.ReportsFor(job.RunId).Keys);
    }

    [Fact]
    public async Task RecoverAsync_ReconcilesEndpointResultBeforeExecuting()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("run-1", JobStatus.Running, "act-0001");

        var fs = new FakeFileSystem();
        var resultWriter = new FakeEndpointResultWriter(fs);
        await resultWriter.WriteResultAsync(new EndpointResult
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Status = EndpointResultStatus.Succeeded,
            CompletedAt = Now,
            ExpectedChecksum = "abc",
            ActualChecksum = "abc"
        }, EndpointJobLayout.CompletedResultPath(Jobs, "run-1", "act-0001"));

        var executor = new RecordingInnerExecutor();
        var reconcile = new MasterJobReconciliationService(
            new FakeEndpointResultReader(resultWriter),
            new FakeAbandonedRecordReader(),
            new FakeClock(Now));

        var svc = new MasterJobRecoveryService(
            store,
            executor,
            reconcile,
            new ReportBuilder(new FakeClock(Now)),
            new RecoveryFakeMarkdownReportWriter(),
            new RecoveryFakeJsonReportWriter());

        await svc.RecoverAsync(Jobs);

        var log = ((FakeActionEventLog)job.EventLog).Events;
        Assert.Contains(log, e => e.ToState == ActionState.Finalized &&
            (e.Message ?? "").Contains("Reconciled"));
    }

    [Fact]
    public async Task RecoverAsync_ReconcilesEndpointResultFromSecondEndpointRoot()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("run-1", JobStatus.Running, "act-0001");

        var fs = new FakeFileSystem();
        var resultWriter = new FakeEndpointResultWriter(fs);
        await resultWriter.WriteResultAsync(new EndpointResult
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Status = EndpointResultStatus.Succeeded,
            CompletedAt = Now,
            ExpectedChecksum = "abc",
            ActualChecksum = "abc"
        }, EndpointJobLayout.CompletedResultPath(SourceEndpointJobs, "run-1", "act-0001"));

        var executor = new RecordingInnerExecutor();
        var reconcile = new OrchestratorJobReconciliationService(
            new FakeEndpointResultReader(resultWriter),
            new FakeAbandonedRecordReader(),
            new FakeClock(Now));

        var svc = new OrchestratorJobRecoveryService(
            store,
            executor,
            reconcile,
            new ReportBuilder(new FakeClock(Now)),
            new RecoveryFakeMarkdownReportWriter(),
            new RecoveryFakeJsonReportWriter());

        await svc.RecoverAsync(Jobs, [Jobs, SourceEndpointJobs]);

        var log = ((FakeActionEventLog)job.EventLog).Events;
        Assert.Contains(log, e =>
            e.ToState == ActionState.Finalized &&
            e.Details?["endpointJobsFolder"] == SourceEndpointJobs);
    }

    [Fact]
    public async Task RecoverAsync_WritesReportArtifactsAfterExecution()
    {
        var store = new InMemoryJobStore();
        await store.SeedJobAsync("run-1", JobStatus.Running, "act-0001");
        var executor = new RecordingInnerExecutor();
        var svc = BuildRecovery(store, executor);

        await svc.RecoverAsync(Jobs);

        Assert.Contains("report.md", store.ReportsFor("run-1").Keys);
        Assert.Contains("report.json", store.ReportsFor("run-1").Keys);
    }

    private static MasterJobRecoveryService BuildRecovery(
        InMemoryJobStore store,
        IStagedPlanExecutor executor) =>
        new(
            store,
            executor,
            new MasterJobReconciliationService(
                new FakeEndpointResultReader(new FakeEndpointResultWriter()),
                new FakeAbandonedRecordReader(),
                new FakeClock(Now)),
            new ReportBuilder(new FakeClock(Now)),
            new RecoveryFakeMarkdownReportWriter(),
            new RecoveryFakeJsonReportWriter());

    private sealed class RecordingInnerExecutor : IStagedPlanExecutor
    {
        public bool WasInvoked { get; private set; }

        public Task ExecuteAsync(JobHandle job, string endpointJobsFolder, CancellationToken cancellationToken = default)
        {
            WasInvoked = true;
            return Task.CompletedTask;
        }
    }

    private sealed class UserCancelExecutor : IStagedPlanExecutor
    {
        public Task ExecuteAsync(JobHandle job, string endpointJobsFolder, CancellationToken cancellationToken = default) =>
            throw new OperationCanceledException("Cancelled via control channel.");
    }

    private sealed class RecoveryFakeMarkdownReportWriter : IMarkdownReportWriter
    {
        public string Render(RunReport report) => "md";
    }

    private sealed class RecoveryFakeJsonReportWriter : IJsonReportWriter
    {
        public string Render(RunReport report) => "{}";
    }

    // Minimal in-memory job store for recovery testing.
    private sealed class InMemoryJobStore : IJobStore
    {
        private readonly Dictionary<string, JobHandle> _jobs = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<JobStatus>> _transitions = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<string, string>> _reports = new(StringComparer.OrdinalIgnoreCase);

        public Task<JobHandle> SeedJobAsync(string runId, JobStatus status, params string[] actionIds)
        {
            var plan = new SyncPlan
            {
                RunIdCandidate = runId,
                LeftRoot = @"C:\left",
                RightRoot = @"H:\right",
                SyncMode = SyncMode.OneWayLeftToRight,
                CompareMode = CompareMode.Checksum,
                GeneratedAt = Now,
                Actions = actionIds.Select(id => new SyncAction
                {
                    ActionId = id,
                    RelativePath = RelativeFilePath.Parse($"{id}.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.OnlyInLeft
                }).ToArray()
            };
            var handle = new JobHandle
            {
                RunId = runId,
                JobFolder = @"C:\Jobs\" + runId,
                Metadata = new JobMetadata { RunId = runId, CreatedAt = Now, Status = status },
                Plan = plan,
                EventLog = new FakeActionEventLog()
            };
            _jobs[runId] = handle;
            _reports[runId] = new(StringComparer.OrdinalIgnoreCase);
            return Task.FromResult(handle);
        }

        public IReadOnlyList<JobStatus> StatusTransitionsFor(string runId) =>
            _transitions.TryGetValue(runId, out var list) ? list : [];

        public IReadOnlyDictionary<string, string> ReportsFor(string runId) =>
            _reports.TryGetValue(runId, out var dict) ? dict : new Dictionary<string, string>();

        public Task<JobHandle> CreateJobAsync(
            SyncPlan plan,
            string? profileId = null,
            string? displayName = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<JobHandle> LoadJobAsync(string runId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_jobs[runId]);

        public Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobSummary>>(
                _jobs.Values.Select(j => new JobSummary(j.RunId, j.Metadata.CreatedAt, j.JobFolder, j.Metadata.Status)).ToList());

        public Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobSummary>>(
                _jobs.Values.Where(j => !JobStatuses.IsTerminal(j.Metadata.Status))
                    .Select(j => new JobSummary(j.RunId, j.Metadata.CreatedAt, j.JobFolder, j.Metadata.Status))
                    .ToList());

        public Task UpdateStatusAsync(JobHandle job, JobStatus status, CancellationToken cancellationToken = default)
        {
            if (!_transitions.TryGetValue(job.RunId, out var list))
            {
                list = [];
                _transitions[job.RunId] = list;
            }
            list.Add(status);
            return Task.CompletedTask;
        }

        public Task WriteCurrentStateAsync(JobHandle job, IReadOnlyList<ActionCurrentState> states, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task WriteReportAsync(JobHandle job, string reportFileName, string content, CancellationToken cancellationToken = default)
        {
            if (!_reports.TryGetValue(job.RunId, out var dict))
            {
                dict = new(StringComparer.OrdinalIgnoreCase);
                _reports[job.RunId] = dict;
            }
            dict[reportFileName] = content;
            return Task.CompletedTask;
        }
    }
}
