namespace AegisSync.Application.Tests;

public sealed class OrchestratorJobRecoveryServiceTests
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
    public async Task RecoverAsync_ReconcilesEndpointWorkResultBeforeExecuting()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("run-1", JobStatus.Running, "act-0001");

        var artifacts = new FakeEndpointWorkArtifactStore();
        AddEndpointWorkResult(artifacts, Jobs, "run-1", "act-0001", "destination");

        var executor = new RecordingInnerExecutor();
        var reconcile = new OrchestratorJobReconciliationService(
            artifacts,
            new FakeClock(Now));

        var svc = new OrchestratorJobRecoveryService(
            store,
            executor,
            reconcile,
            new FakeClock(Now),
            new ReportBuilder(new FakeClock(Now)),
            new RecoveryFakeMarkdownReportWriter(),
            new RecoveryFakeJsonReportWriter());

        await svc.RecoverAsync(Jobs);

        var log = ((FakeActionEventLog)job.EventLog).Events;
        Assert.Contains(log, e => e.ToState == ActionState.Finalized &&
            (e.Message ?? "").Contains("Reconciled"));
    }

    [Fact]
    public async Task RecoverAsync_ReconcilesEndpointWorkResultFromSecondEndpointRoot()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("run-1", JobStatus.Running, "act-0001");

        var artifacts = new FakeEndpointWorkArtifactStore();
        AddEndpointWorkResult(artifacts, SourceEndpointJobs, "run-1", "act-0001", "destination");

        var executor = new RecordingInnerExecutor();
        var reconcile = new OrchestratorJobReconciliationService(
            artifacts,
            new FakeClock(Now));

        var svc = new OrchestratorJobRecoveryService(
            store,
            executor,
            reconcile,
            new FakeClock(Now),
            new ReportBuilder(new FakeClock(Now)),
            new RecoveryFakeMarkdownReportWriter(),
            new RecoveryFakeJsonReportWriter());

        await svc.RecoverAsync(Jobs, [Jobs, SourceEndpointJobs]);

        var log = ((FakeActionEventLog)job.EventLog).Events;
        Assert.Contains(log, e =>
            e.ToState == ActionState.Finalized &&
            e.Details?["endpointJobRoot"] == SourceEndpointJobs);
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

    [Fact]
    public async Task RecoverAsync_PreconditionedExecutorWithoutDurableDispatchProof_FailsClosed()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("run-proofless", JobStatus.Running, "act-0001");
        var executor = new PreconditionedRecoveryExecutor();
        var svc = BuildRecovery(store, executor);

        var report = await svc.RecoverAsync(Jobs);

        var recovered = Assert.Single(report.Jobs);
        Assert.Equal(RecoveryOutcome.ExecuteFailed, recovered.Outcome);
        Assert.Contains("dispatch proof", recovered.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(executor.WasInvoked);
        Assert.Equal([JobStatus.Failed], store.StatusTransitionsFor(job.RunId));
        Assert.Contains("report.md", store.ReportsFor(job.RunId).Keys);
        Assert.Contains("report.json", store.ReportsFor(job.RunId).Keys);
        Assert.Contains(((FakeActionEventLog)job.EventLog).Events, e =>
            e.ToState == ActionState.Failed &&
            (e.Message ?? "").Contains("dispatch proof", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RecoverAsync_ExecutionException_MarksJobFailedAndWritesFailureArtifacts()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("run-execute-failed", JobStatus.Running, "act-0001");
        var executor = new ThrowingExecutor("executor failed during recovery");
        var svc = BuildRecovery(store, executor);

        var report = await svc.RecoverAsync(Jobs);

        var recovered = Assert.Single(report.Jobs);
        Assert.Equal("run-execute-failed", recovered.RunId);
        Assert.Equal(RecoveryOutcome.ExecuteFailed, recovered.Outcome);
        Assert.Equal([JobStatus.Failed], store.StatusTransitionsFor(job.RunId));
        Assert.Contains("report.md", store.ReportsFor(job.RunId).Keys);
        Assert.Contains("report.json", store.ReportsFor(job.RunId).Keys);
        Assert.Contains(((FakeActionEventLog)job.EventLog).Events, e =>
            e.ActionId == "act-0001" &&
            e.ToState == ActionState.Failed &&
            (e.Message ?? "").Contains("executor failed during recovery"));
    }

    [Fact]
    public async Task RecoverAsync_PreconditionedExecutorWithDurableDispatchProof_UsesProofOverload()
    {
        var store = new InMemoryJobStore();
        var proof = new JobExecutionDispatchProof
        {
            ProofId = "proof-run-1",
            CreatedAt = Now,
            DestinationSpaceProofSatisfied = true,
            PlanSafetyProofSatisfied = true
        };
        var job = await store.SeedJobAsync("run-proofed", JobStatus.Running, proof, "act-0001");
        var executor = new PreconditionedRecoveryExecutor();
        var svc = BuildRecovery(store, executor);

        var report = await svc.RecoverAsync(Jobs);

        var recovered = Assert.Single(report.Jobs);
        Assert.Equal(RecoveryOutcome.Completed, recovered.Outcome);
        Assert.False(executor.CalledWithoutProof);
        Assert.Equal(job.RunId, executor.RunId);
        Assert.Equal(proof.ProofId, executor.DispatchPreconditions?.ProofId);
        Assert.True(executor.DispatchPreconditions?.DestinationSpaceProofSatisfied);
        Assert.True(executor.DispatchPreconditions?.PlanSafetyProofSatisfied);
        Assert.Equal([JobStatus.Completed], store.StatusTransitionsFor(job.RunId));
    }

    [Fact]
    public async Task RecoverAsync_DeferredJobCompletesAfterBothBatchesReportTerminalResults()
    {
        var store = new InMemoryJobStore();
        var proof = new JobExecutionDispatchProof
        {
            ProofId = "proof-run-still-running",
            CreatedAt = Now,
            DestinationSpaceProofSatisfied = true,
            PlanSafetyProofSatisfied = true,
            ExecutorKind = JobExecutionDispatchProof.EndpointPreconditionedExecutorKind,
            EndpointOperationIds =
            [
                "run-still-running-copy-batch-source",
                "run-still-running-copy-batch-destination"
            ]
        };
        var job = await store.SeedJobAsync("run-still-running", JobStatus.Running, proof, "act-0001");
        var executor = new PreconditionedRecoveryExecutor
        {
            ThrowStillRunning = true
        };
        var artifacts = new FakeEndpointWorkArtifactStore();
        var svc = BuildRecovery(store, new ResumableStagedExecutor(executor, new FakeClock(Now)), artifacts);

        var report = await svc.RecoverAsync(Jobs);

        var recovered = Assert.Single(report.Jobs);
        Assert.Equal("run-still-running", recovered.RunId);
        Assert.Equal(RecoveryOutcome.Running, recovered.Outcome);
        Assert.Contains("still running", recovered.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("proof-run-still-running", recovered.Message, StringComparison.Ordinal);
        Assert.Contains("run-still-running-copy-batch-source", recovered.Message, StringComparison.Ordinal);
        Assert.Contains("run-still-running-copy-batch-destination", recovered.Message, StringComparison.Ordinal);
        Assert.Equal([JobStatus.Running], store.StatusTransitionsFor(job.RunId));
        Assert.Contains("report.md", store.ReportsFor(job.RunId).Keys);
        Assert.Contains("report.json", store.ReportsFor(job.RunId).Keys);
        Assert.DoesNotContain(((FakeActionEventLog)job.EventLog).Events, e => e.ToState == ActionState.Failed);

        PublishBatchResult("source", "firebird", SourceEndpointJobs);
        var waiting = await svc.CompleteDeferredJobsAsync([job.RunId], [SourceEndpointJobs, Jobs]);
        Assert.Empty(waiting.Jobs);
        Assert.Equal([JobStatus.Running], store.StatusTransitionsFor(job.RunId));

        PublishBatchResult("destination", "aegis", Jobs);
        executor.ThrowStillRunning = false;
        store.FailNextJsonReportWrite = true;
        var interruptedReport = await svc.CompleteDeferredJobsAsync([job.RunId], [SourceEndpointJobs, Jobs]);
        Assert.Equal(RecoveryOutcome.Running, Assert.Single(interruptedReport.Jobs).Outcome);
        Assert.Equal([JobStatus.Running], store.StatusTransitionsFor(job.RunId));

        var completed = await svc.CompleteDeferredJobsAsync([job.RunId], [SourceEndpointJobs, Jobs]);

        Assert.Equal(RecoveryOutcome.Completed, Assert.Single(completed.Jobs).Outcome);
        Assert.Equal([JobStatus.Running, JobStatus.Completed], store.StatusTransitionsFor(job.RunId));
        Assert.Equal(ActionState.Finalized, Assert.Single(((FakeActionEventLog)job.EventLog).Events).ToState);

        void PublishBatchResult(string suffix, string endpointId, string root)
        {
            var operationId = EndpointOperationId.Parse($"{job.RunId}-copy-batch-{suffix}");
            artifacts.Results[EndpointJobLayout.CompletedEndpointWorkResultPath(root, operationId.Value)] =
                new EndpointWorkResult
                {
                    OperationId = operationId,
                    EndpointId = EndpointIdentity.Parse(endpointId),
                    Status = EndpointOperationStatus.Succeeded,
                    CompletedAt = Now
                };
        }
    }

    private static OrchestratorJobRecoveryService BuildRecovery(
        InMemoryJobStore store,
        IStagedPlanExecutor executor,
        FakeEndpointWorkArtifactStore? artifacts = null) =>
        new(
            store,
            executor,
            new OrchestratorJobReconciliationService(
                artifacts ?? new FakeEndpointWorkArtifactStore(),
                new FakeClock(Now)),
            new FakeClock(Now),
            new ReportBuilder(new FakeClock(Now)),
            new RecoveryFakeMarkdownReportWriter(),
            new RecoveryFakeJsonReportWriter());

    private static void AddEndpointWorkResult(
        FakeEndpointWorkArtifactStore artifacts,
        string root,
        string runId,
        string actionId,
        string suffix)
    {
        var operationId = EndpointOperationId.Parse($"{runId}-{actionId}-{suffix}");
        artifacts.Results[EndpointJobLayout.CompletedEndpointWorkResultPath(root, operationId.Value)] =
            new EndpointWorkResult
            {
                OperationId = operationId,
                EndpointId = EndpointIdentity.Parse("aegis"),
                Status = EndpointOperationStatus.Succeeded,
                CompletedAt = Now,
                ExpectedChecksum = "abc",
                ActualChecksum = "abc",
                FinalSizeBytes = 10
            };
    }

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

    private sealed class ThrowingExecutor(string message) : IStagedPlanExecutor
    {
        public Task ExecuteAsync(JobHandle job, string endpointJobsFolder, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(message);
    }

    private sealed class PreconditionedRecoveryExecutor : IEndpointPreconditionedStagedPlanExecutor
    {
        public string? RunId { get; private set; }
        public bool WasInvoked { get; private set; }
        public bool CalledWithoutProof { get; private set; }
        public EndpointExecutionDispatchPreconditions? DispatchPreconditions { get; private set; }

        public Task ExecuteAsync(JobHandle job, string endpointJobsFolder, CancellationToken cancellationToken = default)
        {
            WasInvoked = true;
            CalledWithoutProof = true;
            return Task.CompletedTask;
        }

        public async Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            EndpointExecutionDispatchPreconditions dispatchPreconditions,
            CancellationToken cancellationToken = default)
        {
            WasInvoked = true;
            RunId = job.RunId;
            DispatchPreconditions = dispatchPreconditions;
            if (ThrowStillRunning)
                throw new EndpointWorkStillRunningException("source and destination buckets are still running");

            foreach (var action in job.Plan.Actions)
            {
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = action.ActionId,
                    Timestamp = Now,
                    FromState = ActionState.Approved,
                    ToState = ActionState.Finalized,
                    Message = "Recovered with durable dispatch proof."
                }, cancellationToken);
            }
        }

        public bool ThrowStillRunning { get; set; }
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
        public bool FailNextJsonReportWrite { get; set; }

        public Task<JobHandle> SeedJobAsync(
            string runId,
            JobStatus status,
            params string[] actionIds) =>
            SeedJobAsync(runId, status, dispatchProof: null, actionIds);

        public Task<JobHandle> SeedJobAsync(
            string runId,
            JobStatus status,
            JobExecutionDispatchProof? dispatchProof,
            params string[] actionIds)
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
                    Reason = ActionReason.MissingRight
                }).ToArray()
            };
            var handle = new JobHandle
            {
                RunId = runId,
                JobFolder = @"C:\Jobs\" + runId,
                Metadata = new JobMetadata
                {
                    RunId = runId,
                    CreatedAt = Now,
                    Status = status,
                    ExecutionDispatchProof = dispatchProof
                },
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
            CancellationToken cancellationToken = default,
            string? folderPairId = null) =>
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

        public Task UpdateExecutionDispatchProofAsync(
            JobHandle job,
            JobExecutionDispatchProof proof,
            CancellationToken cancellationToken = default)
        {
            _jobs[job.RunId] = new JobHandle
            {
                RunId = job.RunId,
                JobFolder = job.JobFolder,
                Metadata = job.Metadata with { ExecutionDispatchProof = proof },
                Plan = job.Plan,
                EventLog = job.EventLog
            };
            return Task.CompletedTask;
        }

        public Task WriteCurrentStateAsync(JobHandle job, IReadOnlyList<ActionCurrentState> states, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task WriteReportAsync(JobHandle job, string reportFileName, string content, CancellationToken cancellationToken = default)
        {
            if (reportFileName == "report.json" && FailNextJsonReportWrite)
            {
                FailNextJsonReportWrite = false;
                throw new IOException("Report temporarily unavailable.");
            }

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
