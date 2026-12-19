namespace AegisSync.Application.Tests;

// Checks how endpoint evidence advances action state and settles deferred jobs.
public sealed class OrchestratorJobReconciliationServiceTests
{
    private const string DigestA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Jobs = @"H:\AegisSyncJobs";
    private const string SourceEndpointJobs = @"F:\AegisSyncJobs";
    private static readonly DateTimeOffset Now = new(2026, 5, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Reconcile_NoEndpointArtifacts_SynthesizesNothing()
    {
        var log = new FakeActionEventLog();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var svc = Reconciler(artifacts);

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
        var svc = Reconciler(artifacts);

        var outcome = await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(1, outcome.SynthesizedEventCount);
        var ev = log.Events[^1];
        Assert.Equal(ActionState.Finalized, ev.ToState);
        Assert.Equal(ActionState.DestinationVerifying, ev.FromState);
        Assert.Equal("endpoint-work-destination-item-result", ev.Details!["source"]);
        Assert.Equal("run-1-copy-batch-destination", ev.Details!["endpointOperationId"]);
    }

    [Fact]
    public async Task Reconcile_DestinationCompletedResultForDifferentOperation_SynthesizesNothing()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.DestinationVerifying));
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddResult(artifacts, Jobs, "run-1", "act-0001", "destination", EndpointOperationStatus.Succeeded);
        var path = EndpointJobLayout.CompletedEndpointWorkResultPath(Jobs, "run-1-copy-batch-destination");
        artifacts.Results[path] = artifacts.Results[path] with
        {
            OperationId = EndpointOperationId.Parse("run-1-act-9999-destination")
        };
        var svc = Reconciler(artifacts);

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
        var svc = Reconciler(artifacts);

        var outcome = await svc.ReconcileAsync(
            Job("run-1", log, "act-0001"),
            [Jobs, SourceEndpointJobs]);

        Assert.Equal(1, outcome.SynthesizedEventCount);
        var ev = log.Events[^1];
        Assert.Equal(ActionState.Finalized, ev.ToState);
        Assert.Equal("endpoint-work-destination-item-result", ev.Details!["source"]);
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
        var svc = Reconciler(artifacts);

        await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(ActionState.DestinationVerificationFailed, log.Events[^1].ToState);
        Assert.Equal("endpoint-work-destination-item-result", log.Events[^1].Details!["source"]);
        Assert.Equal(DigestA, log.Events[^1].Details!["expectedHash"]);
        Assert.Equal("zzz", log.Events[^1].Details!["actualHash"]);
    }

    [Fact]
    public async Task Reconcile_SourceCompletedResult_AppendsCopiedToStagingEvent()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.CopyingToStaging));
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddResult(artifacts, Jobs, "run-1", "act-0001", "source", EndpointOperationStatus.Succeeded);
        var svc = Reconciler(artifacts);

        await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(ActionState.CopiedToStaging, log.Events[^1].ToState);
        Assert.Equal("endpoint-work-source-item-result", log.Events[^1].Details!["source"]);
        Assert.Equal("run-1-copy-batch-source", log.Events[^1].Details!["endpointOperationId"]);
    }

    [Fact]
    public async Task Reconcile_AlreadyTerminalAction_SkipsSynthesis()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.Finalized));
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddResult(artifacts, Jobs, "run-1", "act-0001", "destination", EndpointOperationStatus.Succeeded);
        var svc = Reconciler(artifacts);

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
        var svc = Reconciler(artifacts);

        await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);
        var countAfterFirst = log.Events.Count;
        await svc.ReconcileAsync(Job("run-1", log, "act-0001"), Jobs);

        Assert.Equal(countAfterFirst, log.Events.Count);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task RestartWaitsForEndpointSettlementEvenWhenTheProofIsAccessible(bool sender, bool both)
    {
        var log = new FakeActionEventLog();
        var artifacts = new FakeEndpointWorkArtifactStore();
        const string action = "act-0001";
        const string source = "run-1-copy-batch-source";
        const string receiver = "run-1-copy-batch-destination";
        AddItemState(artifacts, Jobs, sender ? source : receiver, action, EndpointWorkItemStatus.Succeeded);
        var (key, saved) = Assert.Single(artifacts.ItemStates);
        var since = Now.AddMinutes(-3);
        artifacts.ItemStates[key] = saved with { LockedSinceUtc = since, RecordWait = new(since, null, null) };
        if (both)
            AddItemState(artifacts, Jobs, sender ? receiver : source, action, EndpointWorkItemStatus.Succeeded);

        var outcome = await Reconciler(artifacts).ReconcileAsync(BatchJob("run-1", log, action), Jobs);
        Assert.Null(outcome.DisputedEvidence);
        Assert.Empty(log.Events);
    }

    [Fact]
    public async Task Reconcile_SourceBatchItemStateSucceeded_AppendsCopiedToStagingEvent()
    {
        var log = new FakeActionEventLog();
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddItemState(
            artifacts,
            Jobs,
            "run-1-copy-batch-source",
            "act-0001",
            EndpointWorkItemStatus.Succeeded);
        var svc = Reconciler(artifacts);

        var outcome = await svc.ReconcileAsync(BatchJob("run-1", log, "act-0001"), Jobs);

        Assert.Equal(1, outcome.SynthesizedEventCount);
        var ev = Assert.Single(log.Events);
        Assert.Equal(ActionState.CopiedToStaging, ev.ToState);
        Assert.Equal("endpoint-work-source-item-state", ev.Details!["source"]);
        Assert.Equal("run-1-copy-batch-source", ev.Details!["endpointOperationId"]);
    }

    [Fact]
    public async Task Reconcile_DestinationBatchWaitingForSourceProof_DoesNotFail()
    {
        var log = new FakeActionEventLog();
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddItemState(
            artifacts,
            Jobs,
            "run-1-copy-batch-destination",
            "act-0001",
            EndpointWorkItemStatus.WaitingForSourceProof);
        var svc = Reconciler(artifacts);

        var outcome = await svc.ReconcileAsync(BatchJob("run-1", log, "act-0001"), Jobs);

        Assert.Equal(0, outcome.SynthesizedEventCount);
        Assert.Empty(log.Events);
    }

    [Fact]
    public async Task Reconcile_DestinationBatchItemStateVerifying_AppendsCopiedAndVerifyingEvents()
    {
        var log = new FakeActionEventLog();
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddItemState(
            artifacts,
            Jobs,
            "run-1-copy-batch-destination",
            "act-0001",
            EndpointWorkItemStatus.DestinationVerifying);
        var svc = Reconciler(artifacts);

        var outcome = await svc.ReconcileAsync(BatchJob("run-1", log, "act-0001"), Jobs);

        Assert.Equal(2, outcome.SynthesizedEventCount);
        Assert.Equal(
            [ActionState.CopiedToStaging, ActionState.DestinationVerifying],
            log.Events.Select(e => e.ToState).ToArray());
    }

    [Theory]
    [InlineData(null, "Copied and verified.")]
    [InlineData("Recovered verified destination rename.", "Recovered after interruption. Copied and verified.")]
    public async Task Reconcile_DestinationBatchItemStateSucceeded_AppendsPathToFinalized(
        string? endpointMessage, string expectedMessage)
    {
        var log = new FakeActionEventLog();
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddItemState(
            artifacts,
            Jobs,
            "run-1-copy-batch-destination",
            "act-0001",
            EndpointWorkItemStatus.Succeeded,
            completionMessage: endpointMessage);
        var svc = Reconciler(artifacts);

        var outcome = await svc.ReconcileAsync(BatchJob("run-1", log, "act-0001"), Jobs);

        Assert.Equal(3, outcome.SynthesizedEventCount);
        Assert.Equal(ActionState.Finalized, log.Events[^1].ToState);
        Assert.Equal(expectedMessage, log.Events[^1].Message);
        Assert.Equal("endpoint-work-destination-item-state", log.Events[^1].Details!["source"]);
    }

    [Theory]
    [InlineData(true, EndpointSide.Right, 3)]
    [InlineData(false, EndpointSide.Right, 0)]
    [InlineData(true, EndpointSide.Left, 0)]
    public async Task Reconcile_RightToLeft_UsesOnlyMatchingReceiverEvidence(
        bool onReceiver, EndpointSide evidenceSourceSide, int expectedEvents)
    {
        const string runId = "run-1";
        const string actionId = "act-0001";
        const string operation = "run-1-copy-batch-destination";
        var log = new FakeActionEventLog();
        var proof = DispatchProof(runId) with { SourceSide = EndpointSide.Right };
        var original = Job(runId, log, proof, actionId);
        var paths = new EndpointPathNamespaces([new(ManagedEndpointRoles.LeftId, original.Plan.LeftRoot, @"E:\Mirror")]);
        var job = new JobHandle
        {
            RunId = runId, JobFolder = original.JobFolder, EventLog = log,
            Plan = original.Plan with { SyncMode = SyncMode.OneWayRightToLeft, EndpointPathRevision = paths.Revision },
            Metadata = original.Metadata with { OrchestratorExecutionInterrupted = true }
        };
        var roots = EndpointJobRootMap.FromDictionary(new Dictionary<string, string>
        {
            [ManagedEndpointRoles.LeftId] = SourceEndpointJobs,
            [ManagedEndpointRoles.RightId] = Jobs
        });
        var root = onReceiver ? SourceEndpointJobs : Jobs;
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddItemState(artifacts, root, operation, actionId, EndpointWorkItemStatus.Succeeded);
        var path = EndpointJobLayout.EndpointWorkItemStatePath(root, operation, actionId);
        artifacts.ItemStates[path] = artifacts.ItemStates[path] with
        {
            EndpointId = ManagedEndpointRoles.Left, SourceSide = evidenceSourceSide, DestinationSide = evidenceSourceSide.Opposite(),
            FinalDestinationPath = @"E:\Mirror\act-0001.bin"
        };
        var service = new OrchestratorJobReconciliationService(artifacts, new FakeClock(Now), roots, endpointPaths: paths,
            dispatches: new FixtureDispatchReader(paths));

        var result = await service.ReconcileAsync(job, [Jobs, SourceEndpointJobs]);

        Assert.Equal(expectedEvents, result.SynthesizedEventCount);
        if (expectedEvents != 0)
        {
            Assert.Equal(ActionState.Finalized, log.Events[^1].ToState);
            Assert.Equal("Recovered after interruption. Copied and verified.", log.Events[^1].Message);
            Assert.Equal(ManagedEndpointRoles.LeftId, log.Events[^1].Details!["destinationEndpointId"]);
        }
    }

    [Theory]
    [InlineData("run")]
    [InlineData("endpoint")]
    [InlineData("destination")]
    [InlineData("checksum")]
    [InlineData("algorithm")]
    [InlineData("size")]
    [InlineData("stage")]
    [InlineData("equal-malformed")]
    [InlineData("attempt")]
    public async Task Reconcile_DestinationSuccessWithMismatchedEvidence_IsIgnored(string mismatch)
    {
        var log = new FakeActionEventLog();
        var artifacts = new FakeEndpointWorkArtifactStore();
        const string operation = "run-1-copy-batch-destination";
        const string action = "act-0001";
        AddItemState(artifacts, Jobs, operation, action, EndpointWorkItemStatus.Succeeded);
        var path = EndpointJobLayout.EndpointWorkItemStatePath(Jobs, operation, action);
        var state = artifacts.ItemStates[path];
        artifacts.ItemStates[path] = mismatch switch
        {
            "run" => state with { RunId = "different-run" },
            "endpoint" => state with { EndpointId = EndpointIdentity.Parse("firebird") },
            "destination" => state with { FinalDestinationPath = @"H:\right\other.bin" },
            "checksum" => state with { ActualChecksum = "changed" },
            "algorithm" => state with { ChecksumAlgorithm = "SHA-512" },
            "stage" => state with { StagedPayloadPath = "bogus" },
            "equal-malformed" => state with { ExpectedChecksum = "abc", ActualChecksum = "abc" },
            "size" => state with { FinalSizeBytes = 9 },
            "attempt" => state with { AttemptCount = 3 },
            _ => throw new ArgumentOutOfRangeException(nameof(mismatch))
        };
        var service = Reconciler(artifacts);

        var outcome = await service.ReconcileAsync(BatchJob("run-1", log, action), Jobs);

        Assert.Equal(0, outcome.SynthesizedEventCount);
        Assert.Empty(log.Events);
    }

    [Fact]
    public async Task Reconcile_DestinationBatchResultItemSucceeded_AppendsPathToFinalized()
    {
        var log = new FakeActionEventLog();
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddBatchResultItem(
            artifacts,
            Jobs,
            "run-1-copy-batch-destination",
            "act-0001",
            EndpointOperationStatus.Succeeded);
        var svc = Reconciler(artifacts);

        var outcome = await svc.ReconcileAsync(BatchJob("run-1", log, "act-0001"), Jobs);

        Assert.Equal(3, outcome.SynthesizedEventCount);
        Assert.Equal(ActionState.Finalized, log.Events[^1].ToState);
        Assert.Equal("endpoint-work-destination-item-result", log.Events[^1].Details!["source"]);
    }

    [Fact]
    public async Task Reconcile_DestinationBatchItemStateRetryExhausted_AppendsFailed()
    {
        var log = new FakeActionEventLog();
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddItemState(
            artifacts,
            Jobs,
            "run-1-copy-batch-destination",
            "act-0001",
            EndpointWorkItemStatus.Failed,
            attemptCount: 3);
        var svc = Reconciler(artifacts);

        var outcome = await svc.ReconcileAsync(BatchJob("run-1", log, "act-0001"), Jobs);

        Assert.Equal(1, outcome.SynthesizedEventCount);
        Assert.Equal(ActionState.Failed, log.Events[^1].ToState);
        Assert.Equal("3", log.Events[^1].Details!["attemptCount"]);
    }

    [Fact]
    public async Task Reconcile_DestinationBatchItemStateNonExhaustedFailure_DoesNotFail()
    {
        var log = new FakeActionEventLog();
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddItemState(
            artifacts,
            Jobs,
            "run-1-copy-batch-destination",
            "act-0001",
            EndpointWorkItemStatus.Failed,
            attemptCount: 1);
        var svc = Reconciler(artifacts);

        var outcome = await svc.ReconcileAsync(BatchJob("run-1", log, "act-0001"), Jobs);

        Assert.Equal(0, outcome.SynthesizedEventCount);
        Assert.Empty(log.Events);
    }

    [Fact]
    public async Task Reconcile_BatchItemState_DoesNotDuplicateEvents()
    {
        var log = new FakeActionEventLog();
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddItemState(
            artifacts,
            Jobs,
            "run-1-copy-batch-destination",
            "act-0001",
            EndpointWorkItemStatus.Succeeded);
        var svc = Reconciler(artifacts);

        await svc.ReconcileAsync(BatchJob("run-1", log, "act-0001"), Jobs);
        var countAfterFirst = log.Events.Count;
        await svc.ReconcileAsync(BatchJob("run-1", log, "act-0001"), Jobs);

        Assert.Equal(countAfterFirst, log.Events.Count);
    }

    [Fact]
    public async Task Reconcile_ConcurrentCallsForSameRun_DoNotDuplicateSynthesizedEvents()
    {
        var log = new BlockingFirstReadActionEventLog();
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddItemState(
            artifacts,
            Jobs,
            "run-1-copy-batch-destination",
            "act-0001",
            EndpointWorkItemStatus.Succeeded);
        var svc = Reconciler(artifacts);

        var first = svc.ReconcileAsync(BatchJob("run-1", log, "act-0001"), Jobs);
        await log.FirstReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = svc.ReconcileAsync(BatchJob("run-1", log, "act-0001"), Jobs);

        log.AllowFirstReadToComplete.SetResult();
        var outcomes = await Task.WhenAll(first, second);

        Assert.Equal(3, outcomes.Sum(o => o.SynthesizedEventCount));
        Assert.Equal(
            [ActionState.CopiedToStaging, ActionState.DestinationVerifying, ActionState.Finalized],
            log.Snapshot().Select(e => e.ToState).ToArray());
    }

    [Fact]
    public async Task Reconcile_BatchItemFailure_DoesNotDowngradeCompletedAction()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.Finalized));
        var artifacts = new FakeEndpointWorkArtifactStore();
        AddItemState(
            artifacts,
            Jobs,
            "run-1-copy-batch-destination",
            "act-0001",
            EndpointWorkItemStatus.Failed,
            attemptCount: 3);
        var svc = Reconciler(artifacts);

        var outcome = await svc.ReconcileAsync(BatchJob("run-1", log, "act-0001"), Jobs);

        Assert.Equal(0, outcome.SynthesizedEventCount);
        Assert.Single(log.Events);
        Assert.Equal(ActionState.Finalized, log.Events[^1].ToState);
    }

    private static OrchestratorJobReconciliationService Reconciler(FakeEndpointWorkArtifactStore artifacts) =>
        new(artifacts, new FakeClock(Now), dispatches: new FixtureDispatchReader());

    private static void AddResult(
        FakeEndpointWorkArtifactStore artifacts,
        string root,
        string runId,
        string actionId,
        string suffix,
        EndpointOperationStatus status,
        bool failed = false,
        string actualChecksum = DigestA)
    {
        AddBatchResultItem(artifacts, root, $"{runId}-copy-batch-{suffix}", actionId, status, failed, actualChecksum);
    }

    private static void AddBatchResultItem(
        FakeEndpointWorkArtifactStore artifacts,
        string root,
        string operationId,
        string actionId,
        EndpointOperationStatus status,
        bool failed = false,
        string actualChecksum = DigestA)
    {
        var parsedOperationId = EndpointOperationId.Parse(operationId);
        var path = failed
            ? EndpointJobLayout.FailedEndpointWorkFailurePath(root, parsedOperationId.Value)
            : EndpointJobLayout.CompletedEndpointWorkResultPath(root, parsedOperationId.Value);
        artifacts.Results[path] = new EndpointWorkResult
        {
            OperationId = parsedOperationId,
            EndpointId = EndpointIdentity.Parse(operationId.EndsWith("source", StringComparison.Ordinal) ? "firebird" : "aegis"),
            Status = status == EndpointOperationStatus.Succeeded ? EndpointOperationStatus.Succeeded : EndpointOperationStatus.Failed,
            CompletedAt = Now,
            Items =
            [
                new EndpointWorkResultItem
                {
                    ActionId = actionId,
                    RelativePath = $"{actionId}.bin",
                    Status = status,
                    AttemptCount = 0,
                    StagedPayloadPath = FixtureDispatchReader.Stage(actionId),
                    DestinationPath = $@"H:\right\{actionId}.bin",
                    ExpectedChecksum = DigestA,
                    ActualChecksum = actualChecksum,
                    ChecksumAlgorithm = "SHA-256",
                    FinalSizeBytes = 10
                }
            ]
        };
    }

    private static void AddItemState(
        FakeEndpointWorkArtifactStore artifacts,
        string root,
        string operationId,
        string actionId,
        EndpointWorkItemStatus status,
        int attemptCount = 1,
        string? completionMessage = null)
    {
        var parsedOperationId = EndpointOperationId.Parse(operationId);
        var path = EndpointJobLayout.EndpointWorkItemStatePath(root, parsedOperationId.Value, actionId);
        artifacts.ItemStates[path] = new EndpointWorkItemState
        {
            OperationId = parsedOperationId,
            EndpointId = EndpointIdentity.Parse(operationId.EndsWith("source", StringComparison.Ordinal) ? "firebird" : "aegis"),
            RunId = "run-1",
            ActionId = actionId,
            RelativePath = $"{actionId}.bin",
            StagedPayloadPath = FixtureDispatchReader.Stage(actionId),
            SourceProofPath = operationId.EndsWith("source", StringComparison.Ordinal)
                ? EndpointJobLayout.EndpointSourceProofPath(root, operationId, actionId) : null,
            FinalDestinationPath = $@"H:\right\{actionId}.bin",
            SourceSide = EndpointSide.Left,
            DestinationSide = EndpointSide.Right,
            Status = status,
            AttemptCount = attemptCount,
            CompletionMessage = completionMessage,
            LastFailureKind = status == EndpointWorkItemStatus.Failed ? EndpointFailureKind.EndpointReturnedError : null,
            LastFailureMessage = status == EndpointWorkItemStatus.Failed ? "failed" : null,
            ExpectedChecksum = DigestA,
            ActualChecksum = status == EndpointWorkItemStatus.DestinationVerificationFailed ? "zzz" : DigestA,
            ChecksumAlgorithm = "SHA-256",
            FinalSizeBytes = 10,
            UpdatedAt = Now
        };
    }

    private static ActionEvent Transition(string actionId, ActionState from, ActionState to) => new()
    {
        ActionId = actionId,
        Timestamp = Now,
        FromState = from,
        ToState = to
    };

    private static JobHandle BatchJob(string runId, IActionEventLog log, params string[] actionIds) =>
        Job(runId, log, DispatchProof(runId), actionIds);

    private static JobHandle Job(string runId, IActionEventLog log, params string[] actionIds) =>
        BatchJob(runId, log, actionIds);

    private static JobHandle Job(
        string runId,
        IActionEventLog log,
        JobExecutionDispatchProof? dispatchProof,
        params string[] actionIds) => new()
    {
        RunId = runId,
        JobFolder = @"C:\Jobs\" + runId,
        Metadata = new JobMetadata
        {
            RunId = runId,
            CreatedAt = Now,
            Status = JobStatus.Running,
            ExecutionDispatchProof = dispatchProof
        },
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
                ExpectedSizeBytes = 10, ExpectedChecksum = DigestA, ExpectedLastModifiedUtc = Now,
                Reason = ActionReason.MissingRight
            }).ToArray()
        },
        EventLog = log
    };

    private static JobExecutionDispatchProof DispatchProof(string runId) => new()
    {
        ProofId = "proof-" + runId,
        CreatedAt = Now,
        DestinationSpaceProofSatisfied = true,
        PlanSafetyProofSatisfied = true,
        ExecutorKind = JobExecutionDispatchProof.EndpointPreconditionedExecutorKind,
        EndpointOperationIds =
        [
            $"{runId}-copy-batch-source",
            $"{runId}-copy-batch-destination"
        ]
    };

    // Holds first read action event log work at a controlled boundary so the test can observe the in-flight state.
    private sealed class BlockingFirstReadActionEventLog : IActionEventLog
    {
        private readonly object _gate = new();
        private readonly List<ActionEvent> _events = [];
        private bool _firstReadBlocked;

        public TaskCompletionSource FirstReadStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource AllowFirstReadToComplete { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task AppendAsync(ActionEvent ev, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _events.Add(ev);
            }

            return Task.CompletedTask;
        }

        public async IAsyncEnumerable<ActionEvent> ReadAllAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var shouldBlock = false;
            lock (_gate)
            {
                if (!_firstReadBlocked)
                {
                    _firstReadBlocked = true;
                    shouldBlock = true;
                }
            }

            if (shouldBlock)
            {
                FirstReadStarted.SetResult();
                await AllowFirstReadToComplete.Task.WaitAsync(cancellationToken);
            }

            ActionEvent[] snapshot;
            lock (_gate)
            {
                snapshot = [.. _events];
            }

            foreach (var ev in snapshot)
                yield return ev;
        }

        public IReadOnlyList<ActionEvent> Snapshot()
        {
            lock (_gate)
            {
                return [.. _events];
            }
        }
    }
}
