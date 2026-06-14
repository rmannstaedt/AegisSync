namespace AegisSync.Application.Tests;

public sealed class OrchestratorJobReconciliationServiceTests
{
    private const string Jobs = @"H:\AegisSyncJobs";
    private const string SourceEndpointJobs = @"F:\AegisSyncJobs";
    private static readonly DateTimeOffset Now = new(2026, 5, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Reconcile_NoEndpointArtifacts_SynthesizesNothing()
    {
        var log = new FakeActionEventLog();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var svc = new OrchestratorJobReconciliationService(artifacts, new FakeClock(Now));

        var outcome = await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(0, outcome.SynthesizedEventCount);
        Assert.Empty(log.Events);
        Assert.Empty(artifacts.ResultReadPaths);
    }

    [Fact]
    public async Task Reconcile_DestinationCompletedResult_AppendsFinalizedEvent()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.DestinationVerifying));
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddResult(artifacts, Jobs, "run-1", "act-0001", "destination", EndpointOperationStatus.Succeeded);
        var svc = new OrchestratorJobReconciliationService(artifacts, new FakeClock(Now));

        var outcome = await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(1, outcome.SynthesizedEventCount);
        var ev = log.Events[^1];
        Assert.Equal(ActionState.Finalized, ev.ToState);
        Assert.Equal(ActionState.DestinationVerifying, ev.FromState);
        Assert.Equal("endpoint-work-destination-completed", ev.Details!["source"]);
        Assert.Equal("run-1-act-0001-destination", ev.Details!["endpointOperationId"]);
    }

    [Fact]
    public async Task Reconcile_DestinationCompletedResultForDifferentOperation_SynthesizesNothing()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.DestinationVerifying));
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddResult(artifacts, Jobs, "run-1", "act-0001", "destination", EndpointOperationStatus.Succeeded);
        var path = EndpointJobLayout.CompletedEndpointWorkResultPath(Jobs, "run-1-act-0001-destination");
        artifacts.Results[path] = artifacts.Results[path] with
        {
            OperationId = EndpointOperationId.Parse("run-1-act-9999-destination")
        };
        var svc = new OrchestratorJobReconciliationService(artifacts, new FakeClock(Now));

        var outcome = await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(0, outcome.SynthesizedEventCount);
        Assert.Single(log.Events);
    }

    [Fact]
    public async Task Reconcile_MultipleEndpointRoots_AppendsCompletedResultFromSecondRoot()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.DestinationVerifying));
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddResult(artifacts, SourceEndpointJobs, "run-1", "act-0001", "destination", EndpointOperationStatus.Succeeded);
        var svc = new OrchestratorJobReconciliationService(artifacts, new FakeClock(Now));

        var outcome = await svc.ReconcileAsync(
            Job("run-1", log, "act-0001"),
            [Jobs, SourceEndpointJobs]);

        Assert.Equal(1, outcome.SynthesizedEventCount);
        var ev = log.Events[^1];
        Assert.Equal(ActionState.Finalized, ev.ToState);
        Assert.Equal("endpoint-work-destination-completed", ev.Details!["source"]);
        Assert.Equal(SourceEndpointJobs, ev.Details!["endpointJobRoot"]);
    }

    [Fact]
    public async Task Reconcile_DestinationFailedHashMismatch_AppendsVerificationFailedEvent()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.DestinationVerifying));
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddResult(
            artifacts,
            Jobs,
            "run-1",
            "act-0001",
            "destination",
            EndpointOperationStatus.Failed,
            failed: true,
            actualChecksum: "zzz");
        var svc = new OrchestratorJobReconciliationService(artifacts, new FakeClock(Now));

        await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(ActionState.DestinationVerificationFailed, log.Events[^1].ToState);
        Assert.Equal("endpoint-work-destination-failed", log.Events[^1].Details!["source"]);
        Assert.Equal("abc", log.Events[^1].Details!["expectedHash"]);
        Assert.Equal("zzz", log.Events[^1].Details!["actualHash"]);
    }

    [Fact]
    public async Task Reconcile_SourceCompletedResult_AppendsCopiedToStagingEvent()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.CopyingToStaging));
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddResult(artifacts, Jobs, "run-1", "act-0001", "source", EndpointOperationStatus.Succeeded);
        var svc = new OrchestratorJobReconciliationService(artifacts, new FakeClock(Now));

        await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(ActionState.CopiedToStaging, log.Events[^1].ToState);
        Assert.Equal("endpoint-work-source-completed", log.Events[^1].Details!["source"]);
        Assert.Equal("run-1-act-0001-source", log.Events[^1].Details!["endpointOperationId"]);
    }

    [Fact]
    public async Task Reconcile_AlreadyTerminalAction_SkipsSynthesis()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.Finalized));
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddResult(artifacts, Jobs, "run-1", "act-0001", "destination", EndpointOperationStatus.Succeeded);
        var svc = new OrchestratorJobReconciliationService(artifacts, new FakeClock(Now));

        var outcome = await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(0, outcome.SynthesizedEventCount);
        Assert.Single(log.Events);
    }

    [Fact]
    public async Task Reconcile_IsIdempotent()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.DestinationVerifying));
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddResult(artifacts, Jobs, "run-1", "act-0001", "destination", EndpointOperationStatus.Succeeded);
        var svc = new OrchestratorJobReconciliationService(artifacts, new FakeClock(Now));

        await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);
        var countAfterFirst = log.Events.Count;
        await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(countAfterFirst, log.Events.Count);
    }

    private static void AddResult(
        FakeEndpointWorkArtifactStore artifacts,
        string root,
        string runId,
        string actionId,
        string suffix,
        EndpointOperationStatus status,
        bool failed = false,
        string actualChecksum = "abc")
    {
        var operationId = EndpointOperationId.Parse($"{runId}-{actionId}-{suffix}");
        var path = failed
            ? EndpointJobLayout.FailedEndpointWorkFailurePath(root, operationId.Value)
            : EndpointJobLayout.CompletedEndpointWorkResultPath(root, operationId.Value);
        artifacts.Results[path] = new EndpointWorkResult
        {
            OperationId = operationId,
            EndpointId = EndpointIdentity.Parse(suffix == "source" ? "firebird" : "aegis"),
            Status = status,
            CompletedAt = Now,
            FailureKind = failed ? EndpointFailureKind.EndpointReturnedError : null,
            ExpectedChecksum = "abc",
            ActualChecksum = actualChecksum,
            FinalSizeBytes = 10
        };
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
                Reason = ActionReason.MissingRight
            }).ToArray()
        },
        EventLog = log
    };
}
