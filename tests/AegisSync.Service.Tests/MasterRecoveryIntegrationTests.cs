using System.Security.Cryptography;
using System.Text;

namespace AegisSync.Service.Tests;

// Phase 7: real-disk integration tests for the master-host recovery flow.
// Exercises FileSystemJobStore + JsonlActionEventLog + MasterJobReconciliationService
// + ResumableStagedExecutor + MasterJobRecoveryService end-to-end.
public sealed class MasterRecoveryIntegrationTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Recovery_RunningJob_WithCompletedEndpointResult_FinalizesAndMarksCompleted()
    {
        // 1. Arrange a master job folder for a running job whose only action has not yet been
        //    finalized by the master, but whose endpoint has already written a completed result.
        var jobsRoot = Path.Combine(_dir.Root, "Jobs");
        var endpointJobs = Path.Combine(_dir.Root, "EndpointJobs");
        Directory.CreateDirectory(endpointJobs);

        var clock = new SystemClock();
        var jobStore = new FileSystemJobStore(jobsRoot, clock);

        var plan = SimplePlan("run-1", _dir.Root);
        var job = await jobStore.CreateJobAsync(plan);
        await jobStore.UpdateExecutionDispatchProofAsync(job, DispatchProof("run-1"));
        await jobStore.UpdateStatusAsync(job, JobStatus.Running);

        // Simulate "master started copying, then died before staging finished" — append a
        // mid-flight event so the action's state is non-terminal (CopyingToStaging).
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = clock.UtcNow,
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Message = "Streaming source to staging."
        });

        // Endpoint already wrote a completed result for act-0001.
        var completedPath = EndpointJobLayout.CompletedResultPath(endpointJobs, "run-1", "act-0001");
        Directory.CreateDirectory(Path.GetDirectoryName(completedPath)!);
        await new JsonEndpointResultWriter().WriteResultAsync(new EndpointResult
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Status = EndpointResultStatus.Succeeded,
            CompletedAt = clock.UtcNow,
            ExpectedChecksum = "abc",
            ActualChecksum = "abc"
        }, completedPath);

        // 2. Build the same composition the service host uses.
        var fs = new SystemFileSystem();
        var resultReader = new JsonEndpointResultReader();
        var abandonedReader = new JsonAbandonedRecordReader();
        var markerWriter = new JsonReadyMarkerWriter();
        var staging = new MasterStagingService(fs, markerWriter, clock);
        var inner = new StagedTransferExecutor(fs, staging, resultReader, clock,
            new StagedTransferExecutorOptions { PerActionTimeout = TimeSpan.FromSeconds(5) });
        var executor = new ResumableStagedExecutor(inner, clock);
        var reconciliation = new MasterJobReconciliationService(resultReader, abandonedReader, clock);
        var recovery = new MasterJobRecoveryService(
            jobStore, executor, reconciliation,
            clock,
            new ReportBuilder(clock),
            new MarkdownReportWriter(),
            new JsonReportWriter());

        // 3. Run recovery.
        var report = await recovery.RecoverAsync(endpointJobs);

        // 4. Assert: the job is reported as Completed and the event log has the synthesized event.
        var recovered = Assert.Single(report.Jobs);
        Assert.Equal("run-1", recovered.RunId);
        Assert.Equal(RecoveryOutcome.Completed, recovered.Outcome);

        // Reload metadata: status should now be Completed.
        var reloaded = await jobStore.LoadJobAsync("run-1");
        Assert.Equal(JobStatus.Completed, reloaded.Metadata.Status);

        // Event log includes the synthesized "Reconciled from endpoint completed result." event.
        var events = new List<ActionEvent>();
        await foreach (var ev in reloaded.EventLog.ReadAllAsync()) events.Add(ev);
        Assert.Contains(events, e => e.ToState == ActionState.Finalized &&
            (e.Message ?? "").Contains("Reconciled"));

        // Reports written.
        Assert.True(File.Exists(Path.Combine(reloaded.JobFolder, "reports", "report.md")));
        Assert.True(File.Exists(Path.Combine(reloaded.JobFolder, "reports", "report.json")));
    }

    [Fact]
    public async Task Recovery_IsIdempotent_TerminalOutcomeDoesNotDuplicateEvents()
    {
        var jobsRoot = Path.Combine(_dir.Root, "Jobs");
        var endpointJobs = Path.Combine(_dir.Root, "EndpointJobs");
        Directory.CreateDirectory(endpointJobs);

        var clock = new SystemClock();
        var jobStore = new FileSystemJobStore(jobsRoot, clock);
        var plan = SimplePlan("run-2", _dir.Root);
        var job = await jobStore.CreateJobAsync(plan);
        await jobStore.UpdateExecutionDispatchProofAsync(job, DispatchProof("run-2"));
        await jobStore.UpdateStatusAsync(job, JobStatus.Running);

        var fs = new SystemFileSystem();
        var resultReader = new JsonEndpointResultReader();
        var abandonedReader = new JsonAbandonedRecordReader();
        var staging = new MasterStagingService(fs, new JsonReadyMarkerWriter(), clock);
        var inner = new StagedTransferExecutor(fs, staging, resultReader, clock,
            new StagedTransferExecutorOptions { PerActionTimeout = TimeSpan.FromSeconds(2) });
        var executor = new ResumableStagedExecutor(inner, clock);
        var reconciliation = new MasterJobReconciliationService(resultReader, abandonedReader, clock);
        var recovery = new MasterJobRecoveryService(
            jobStore, executor, reconciliation,
            clock,
            new ReportBuilder(clock),
            new MarkdownReportWriter(),
            new JsonReportWriter());

        await recovery.RecoverAsync(endpointJobs);
        var reloaded = await jobStore.LoadJobAsync("run-2");
        var eventsAfterFirst = new List<ActionEvent>();
        await foreach (var ev in reloaded.EventLog.ReadAllAsync()) eventsAfterFirst.Add(ev);

        await recovery.RecoverAsync(endpointJobs);
        var reloaded2 = await jobStore.LoadJobAsync("run-2");
        var eventsAfterSecond = new List<ActionEvent>();
        await foreach (var ev in reloaded2.EventLog.ReadAllAsync()) eventsAfterSecond.Add(ev);

        // After both runs the job is terminal; the second run sees no non-terminal jobs and
        // therefore appends nothing. The missing source is now a failed safety outcome.
        Assert.Equal(JobStatus.Failed, reloaded2.Metadata.Status);
        Assert.Equal(eventsAfterFirst.Count, eventsAfterSecond.Count);
    }

    private static SyncPlan SimplePlan(string runId, string root) => new()
    {
        RunIdCandidate = runId,
        LeftRoot = Path.Combine(root, "Left"),
        RightRoot = Path.Combine(root, "Right"),
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        GeneratedAt = DateTimeOffset.UtcNow,
        Actions =
        [
            new SyncAction
            {
                ActionId = "act-0001",
                RelativePath = RelativeFilePath.Parse("payload.bin"),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.OnlyInLeft,
                ExpectedSizeBytes = 0,
                ExpectedChecksum = "abc"
            }
        ]
    };

    private static JobExecutionDispatchProof DispatchProof(string runId) => new()
    {
        ProofId = "test-proof-" + runId,
        CreatedAt = new DateTimeOffset(2026, 6, 4, 12, 0, 0, TimeSpan.Zero),
        DestinationSpaceProofSatisfied = true,
        PlanSafetyProofSatisfied = true,
        ExecutorKind = JobExecutionDispatchProof.CompatibilityExecutorKind
    };
}
