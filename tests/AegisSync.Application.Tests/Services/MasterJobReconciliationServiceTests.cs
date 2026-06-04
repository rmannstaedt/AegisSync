namespace AegisSync.Application.Tests;

public sealed class MasterJobReconciliationServiceTests
{
    private const string Jobs = @"H:\AegisSyncJobs";
    private const string SourceEndpointJobs = @"F:\AegisSyncJobs";
    private static readonly DateTimeOffset Now = new(2026, 5, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Reconcile_NoEndpointArtifacts_SynthesizesNothing()
    {
        var log = new FakeActionEventLog();
        var resultReader = new FakeEndpointResultReader(new FakeEndpointResultWriter(new FakeFileSystem()));
        var abandonedReader = new FakeAbandonedRecordReader();
        var svc = new MasterJobReconciliationService(resultReader, abandonedReader, new FakeClock(Now));

        var outcome = await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(0, outcome.SynthesizedEventCount);
        Assert.Empty(log.Events);
    }

    [Fact]
    public async Task Reconcile_CompletedResult_AppendsFinalizedEvent()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.DestinationVerifying));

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

        var svc = new MasterJobReconciliationService(
            new FakeEndpointResultReader(resultWriter),
            new FakeAbandonedRecordReader(),
            new FakeClock(Now));

        var outcome = await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(1, outcome.SynthesizedEventCount);
        var ev = log.Events[^1];
        Assert.Equal(ActionState.Finalized, ev.ToState);
        Assert.Equal(ActionState.DestinationVerifying, ev.FromState);
        Assert.Equal("endpoint-completed", ev.Details!["source"]);
    }

    [Fact]
    public async Task Reconcile_MultipleEndpointRoots_AppendsCompletedResultFromSecondRoot()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.DestinationVerifying));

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

        var svc = new OrchestratorJobReconciliationService(
            new FakeEndpointResultReader(resultWriter),
            new FakeAbandonedRecordReader(),
            new FakeClock(Now));

        var outcome = await svc.ReconcileAsync(
            Job("run-1", log, "act-0001"),
            [Jobs, SourceEndpointJobs]);

        Assert.Equal(1, outcome.SynthesizedEventCount);
        var ev = log.Events[^1];
        Assert.Equal(ActionState.Finalized, ev.ToState);
        Assert.Equal("endpoint-completed", ev.Details!["source"]);
        Assert.Equal(SourceEndpointJobs, ev.Details!["endpointJobsFolder"]);
    }

    [Fact]
    public async Task Reconcile_MultipleEndpointRoots_AbandonedRecordWinsOverCompletedResult()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.DestinationVerifying));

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

        var abandonedReader = new FakeAbandonedRecordReader();
        abandonedReader.Records[EndpointJobLayout.AbandonedRecordPath(SourceEndpointJobs, "run-1", "act-0001")] =
            new AbandonedRecord
            {
                RunId = "run-1",
                ActionId = "act-0001",
                Reason = AbandonReason.EndpointRestartedWithClaimedMarker,
                ObservedAt = Now
            };

        var svc = new OrchestratorJobReconciliationService(
            new FakeEndpointResultReader(resultWriter),
            abandonedReader,
            new FakeClock(Now));

        await svc.ReconcileAsync(Job("run-1", log, "act-0001"), [Jobs, SourceEndpointJobs]);

        var ev = log.Events[^1];
        Assert.Equal(ActionState.Failed, ev.ToState);
        Assert.Equal("endpoint-abandoned", ev.Details!["source"]);
        Assert.Equal(SourceEndpointJobs, ev.Details!["endpointJobsFolder"]);
    }

    [Fact]
    public async Task Reconcile_FailedHashMismatch_AppendsVerificationFailedEvent()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.DestinationVerifying));

        var fs = new FakeFileSystem();
        var resultWriter = new FakeEndpointResultWriter(fs);
        await resultWriter.WriteFailureAsync(new EndpointFailure
        {
            RunId = "run-1",
            ActionId = "act-0001",
            FailureStage = "EndpointHashMismatch",
            RecordedAt = Now,
            ExpectedChecksum = "abc",
            ActualChecksum = "zzz"
        }, EndpointJobLayout.FailedFailurePath(Jobs, "run-1", "act-0001"));

        var svc = new MasterJobReconciliationService(
            new FakeEndpointResultReader(resultWriter),
            new FakeAbandonedRecordReader(),
            new FakeClock(Now));

        await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(ActionState.DestinationVerificationFailed, log.Events[^1].ToState);
        Assert.Equal("EndpointHashMismatch", log.Events[^1].Details!["failureStage"]);
    }

    [Fact]
    public async Task Reconcile_AbandonedRecord_AppendsFailedEventEvenIfCompletedAlsoPresent()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.CopyingToStaging));

        var fs = new FakeFileSystem();
        var resultWriter = new FakeEndpointResultWriter(fs);
        // Simulate the rare/impossible: both a completed result and an abandoned record exist.
        // Abandoned must win.
        await resultWriter.WriteResultAsync(new EndpointResult
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Status = EndpointResultStatus.Succeeded,
            CompletedAt = Now,
            ExpectedChecksum = "x",
            ActualChecksum = "x"
        }, EndpointJobLayout.CompletedResultPath(Jobs, "run-1", "act-0001"));

        var abandonedReader = new FakeAbandonedRecordReader();
        abandonedReader.Records[EndpointJobLayout.AbandonedRecordPath(Jobs, "run-1", "act-0001")] =
            new AbandonedRecord
            {
                RunId = "run-1",
                ActionId = "act-0001",
                Reason = AbandonReason.EndpointRestartedWithClaimedMarker,
                ObservedAt = Now
            };

        var svc = new MasterJobReconciliationService(
            new FakeEndpointResultReader(resultWriter),
            abandonedReader,
            new FakeClock(Now));

        await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(ActionState.Failed, log.Events[^1].ToState);
        Assert.Equal("endpoint-abandoned", log.Events[^1].Details!["source"]);
    }

    [Fact]
    public async Task Reconcile_AlreadyTerminalAction_SkipsSynthesis()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.Finalized));

        var fs = new FakeFileSystem();
        var resultWriter = new FakeEndpointResultWriter(fs);
        await resultWriter.WriteResultAsync(new EndpointResult
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Status = EndpointResultStatus.Succeeded,
            CompletedAt = Now
        }, EndpointJobLayout.CompletedResultPath(Jobs, "run-1", "act-0001"));

        var svc = new MasterJobReconciliationService(
            new FakeEndpointResultReader(resultWriter),
            new FakeAbandonedRecordReader(),
            new FakeClock(Now));

        var outcome = await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(0, outcome.SynthesizedEventCount);
        Assert.Single(log.Events); // no new event appended
    }

    [Fact]
    public async Task Reconcile_IsIdempotent()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.DestinationVerifying));

        var fs = new FakeFileSystem();
        var resultWriter = new FakeEndpointResultWriter(fs);
        await resultWriter.WriteResultAsync(new EndpointResult
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Status = EndpointResultStatus.Succeeded,
            CompletedAt = Now
        }, EndpointJobLayout.CompletedResultPath(Jobs, "run-1", "act-0001"));

        var svc = new MasterJobReconciliationService(
            new FakeEndpointResultReader(resultWriter),
            new FakeAbandonedRecordReader(),
            new FakeClock(Now));

        await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);
        var countAfterFirst = log.Events.Count;
        await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(countAfterFirst, log.Events.Count);
    }

    private static ActionEvent Transition(string actionId, ActionState from, ActionState to) => new()
    {
        ActionId = actionId,
        Timestamp = Now,
        FromState = from,
        ToState = to
    };

    private static JobHandle Job(string runId, IActionEventLog log, params string[] actionIds) => new()
    {
        RunId = runId,
        JobFolder = @"C:\Jobs\" + runId,
        Metadata = new JobMetadata { RunId = runId, CreatedAt = Now, Status = JobStatus.Running },
        Plan = new SyncPlan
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
        },
        EventLog = log
    };
}
