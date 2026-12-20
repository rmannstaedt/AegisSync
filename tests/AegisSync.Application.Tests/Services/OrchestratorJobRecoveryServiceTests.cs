namespace AegisSync.Application.Tests;

// Verifies orchestrator job recovery service behavior against its callers' expectations.
public sealed class OrchestratorJobRecoveryServiceTests
{
    private const string DigestA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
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

    [Theory]
    [InlineData(JobOwner.Diagnostic)]
    [InlineData(JobOwner.Unspecified)]
    public async Task RecoveryPreservesRunsWithoutOrchestratorOwnership(JobOwner owner)
    {
        var store = new InMemoryJobStore();
        await store.SeedJobAsync("excluded", JobStatus.Running, "act-0001");
        store.ChangeOwner("excluded", owner);
        var executor = new RecordingInnerExecutor();
        var service = BuildRecovery(store, executor);
        var result = await service.RecoverAsync(Jobs);
        var deferred = await service.CompleteDeferredJobsAsync(["excluded"], [Jobs]);

        Assert.Equal(RecoveryOutcome.SkippedOwnership, Assert.Single(result.Jobs).Outcome);
        Assert.Equal(RecoveryOutcome.SkippedOwnership, Assert.Single(deferred.Jobs).Outcome);
        Assert.False(executor.WasInvoked);
        Assert.Empty(store.StatusTransitionsFor("excluded"));
        Assert.Empty(store.ReportsFor("excluded"));
    }

    [Fact]
    public async Task DeferredProgress_ObservesReportedActionsBeforeTerminalBatchResults()
    {
        const string runId = "run-1";
        const string operation = "run-1-copy-batch-source";
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync(runId, JobStatus.Running, new JobExecutionDispatchProof
        {
            CreatedAt = Now,
            ProofId = "observation-proof",
            PathReservation = new(@"C:\left", @"H:\right"), VolumeReservations = [new("H", 200)],
            PlanSafetyProofSatisfied = true,
            DestinationSpaceProofSatisfied = true,
            EndpointOperationIds = [operation, "run-1-copy-batch-destination"]
        }, "act-0001", "act-0002");
        var artifacts = new FakeEndpointWorkArtifactStore();
        var source = EndpointIdentity.Parse("firebird");
        var operationId = EndpointOperationId.Parse(operation);
        await artifacts.WriteProgressAsync(new EndpointWorkProgress
        {
            OperationId = operationId,
            EndpointId = source,
            Status = EndpointOperationStatus.Running,
            SequenceNumber = 1,
            UpdatedAt = Now,
            CurrentActionId = "act-0002"
        }, Path.Combine(EndpointJobLayout.Working(SourceEndpointJobs), EndpointJobLayout.EndpointWorkProgressFileName(operation)));
        foreach (var action in job.Plan.Actions)
        {
            await artifacts.WriteItemStateAsync(new EndpointWorkItemState
            {
                OperationId = operationId, EndpointId = source, RunId = runId,
                ActionId = action.ActionId, RelativePath = action.RelativePath.Value,
                SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right,
                Status = EndpointWorkItemStatus.Succeeded, FinalSizeBytes = action.ExpectedSizeBytes,
                StagedPayloadPath = FixtureDispatchReader.Stage(action.ActionId),
                SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(SourceEndpointJobs, operation, action.ActionId),
                ExpectedChecksum = DigestA, ChecksumAlgorithm = "SHA-256",
                FinalDestinationPath = Path.Combine(job.Plan.RightRoot, action.RelativePath.Value), UpdatedAt = Now
            }, EndpointJobLayout.EndpointWorkItemStatePath(SourceEndpointJobs, operation, action.ActionId));
        }

        var executor = new RecordingInnerExecutor(delivered: true);
        await BuildRecovery(store, executor, artifacts).CompleteDeferredJobsAsync([runId], [SourceEndpointJobs, Jobs]);

        var observed = Assert.Single(((FakeActionEventLog)job.EventLog).Events);
        Assert.Equal("act-0002", observed.ActionId);
        Assert.Equal(ActionState.CopiedToStaging, observed.ToState);
        Assert.False(executor.WasInvoked);
        Assert.Equal(JobStatus.Running, (await store.LoadJobAsync(runId)).Metadata.Status);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task OriginalInterruptionBoundsOrchestratorRecovery(int ticks)
    {
        var store = new InMemoryJobStore();
        await store.SeedJobAsync("window", JobStatus.Running, "act-0001");
        var executor = new RecordingInnerExecutor();
        var recovery = BuildRecovery(store, executor, now: Now.AddHours(24).AddTicks(ticks));
        var result = Assert.Single((await recovery.RecoverAsync(Jobs)).Jobs);
        Assert.Equal(ticks < 0, executor.WasInvoked);
        Assert.Equal(ticks < 0 ? RecoveryOutcome.Completed : RecoveryOutcome.ExecuteFailed, result.Outcome);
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
    public async Task RecoverAsync_DisregardsAStaleExecutorObservationAfterTerminalEvidence()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("contested-run", JobStatus.Running, "act-0001");
        var service = BuildRecovery(store, new LateFailureExecutor());

        await service.RecoverAsync(Jobs);

        var terminal = Assert.Single(((FakeActionEventLog)job.EventLog).Events);
        Assert.Equal(ActionState.Finalized, terminal.ToState);
        Assert.Equal(JobStatus.Completed, (await store.LoadJobAsync(job.RunId)).Metadata.Status);
    }

    // Supplies late failure executor state for orchestrator job recovery service.
    private sealed class LateFailureExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => true;

        public async Task ExecuteAsync(JobHandle job, string endpointJobsFolder, EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken = default)
        {
            var terminal = new ActionEvent
            {
                ActionId = job.Plan.Actions[0].ActionId,
                Timestamp = Now,
                FromState = ActionState.Approved,
                ToState = ActionState.Finalized,
                Details = FixtureDispatchReader.Finalized(job, job.Plan.Actions[0])
            };
            await job.EventLog.AppendAsync(terminal, cancellationToken);
            await job.EventLog.AppendAsync(terminal with { ToState = ActionState.Failed }, cancellationToken);
        }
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

    [Theory]
    [InlineData("intent", "intact")]
    [InlineData("state", "intact")]
    [InlineData("report.md", "intact")]
    [InlineData("report.json", "intact")]
    [InlineData("metadata", "intact")]
    [InlineData("intent", "truncated")]
    [InlineData("state", "truncated")]
    [InlineData("report.md", "plan")]
    [InlineData("report.md", "unbound-plan")]
    [InlineData("report.json", "generation")]
    [InlineData("metadata", "verdict")]
    [InlineData("metadata", "time")]
    [InlineData("report.json", "changed-row")]
    public async Task PublicationRetryRequiresTheSameEvidence(string fault, string damage)
    {
        var store = new InMemoryJobStore { InterruptAt = fault };
        var job = await store.SeedJobAsync("publish", JobStatus.Running, "act-0001", "act-0002");
        var first = await BuildRecovery(store, new RecordingInnerExecutor()).RecoverAsync(Jobs);
        Assert.Equal(RecoveryOutcome.Running, Assert.Single(first.Jobs).Outcome);
        var pending = Assert.IsType<JobCompletion>((await store.LoadJobAsync(job.RunId)).Metadata.PendingCompletion);
        Assert.Equal(JobStatus.Completed, pending.Status);

        var events = Assert.IsType<FakeActionEventLog>(job.EventLog).Events;
        if (damage == "truncated")
            events.RemoveAt(events.Count - 1);
        if (damage == "changed-row")
            events[^1] = events[^1] with { Message = "substitute evidence" };
        if (damage is "plan" or "unbound-plan")
        {
            var substitute = job.Plan with { LeftRoot = @"C:\substitute" };
            store.SubstitutePlan(job.RunId, substitute);
            if (damage == "plan")
            {
                // Even internally consistent replacement assignments cannot replace the original report binding.
                var changed = await store.LoadJobAsync(job.RunId);
                await store.UpdateExecutionDispatchProofAsync(changed, changed.Metadata.ExecutionDispatchProof! with
                {
                    PlanRevision = PlanRevision.Compute(substitute),
                    PathReservation = new(substitute.LeftRoot, substitute.RightRoot)
                });
            }
        }
        var altered = damage switch
        {
            "verdict" => pending with { Status = JobStatus.Cancelled },
            "generation" => pending with { BaselineGeneration = Guid.NewGuid().ToString("N") },
            "time" => pending with { RecordedAt = pending.RecordedAt.AddHours(1) },
            _ => pending
        };
        if (altered != pending)
            await store.WriteCompletionAsync(job, altered, null, TestContext.Current.CancellationToken);

        var executor = new RecordingInnerExecutor();
        var result = await BuildRecovery(store, executor, CompletedBatches(job)).CompleteDeferredJobsAsync([job.RunId], [Jobs]);
        var outcome = Assert.Single(result.Jobs);
        Assert.False(executor.WasInvoked);
        var current = (await store.LoadJobAsync(job.RunId)).Metadata;
        if (damage == "unbound-plan")
        {
            Assert.Equal(RecoveryOutcome.Running, outcome.Outcome);
            Assert.Equal(pending, current.PendingCompletion);
            Assert.Null(current.CompletionRevision);
            Assert.Single(await store.ListNonTerminalJobsAsync());
            return;
        }
        Assert.Null(current.PendingCompletion);
        var expected = damage == "intact" ? JobStatus.Completed : JobStatus.Unverified;
        Assert.Equal(expected, current.Status);
        Assert.Equal(damage == "intact" ? RecoveryOutcome.Completed : RecoveryOutcome.Unverified, outcome.Outcome);
        Assert.Equal(damage == "intact", pending.Revision == current.CompletionRevision);
        Assert.NotNull(current.CompletionRevision);
        foreach (var name in new[] { "report.md", "report.json" })
        {
            var report = store.SavedReports[name];
            Assert.Equal(current.CompletionRevision, report.CompletionRevision);
            Assert.Equal(current.Status, report.TerminalStatus);
            Assert.Null(report.BaselineGeneration);
            if (damage == "intact")
                Assert.Equal(2, report.Summary.Finalized);
            else
                Assert.NotEmpty(report.UnverifiedReason!);
        }
    }


    [Theory]
    [InlineData(JobStatus.Completed)]
    [InlineData(JobStatus.Failed)]
    [InlineData(JobStatus.Cancelled)]
    public async Task RecoverAsync_ReportFailureRetriesTheSameTerminalRevision(JobStatus expected)
    {
        var store = new InMemoryJobStore { FailNextJsonReportWrite = true };
        var job = await store.SeedJobAsync("report-fault", JobStatus.Running, "act-0001");
        IStagedPlanExecutor executor = expected switch
        {
            JobStatus.Failed => new ThrowingExecutor("Test execution failure."),
            JobStatus.Cancelled => new UserCancelExecutor(),
            _ => new RecordingInnerExecutor()
        };
        var first = await BuildRecovery(store, executor).RecoverAsync(Jobs);
        var pendingJob = await store.LoadJobAsync(job.RunId);
        var pending = Assert.IsType<JobCompletion>(pendingJob.Metadata.PendingCompletion);

        Assert.Equal(RecoveryOutcome.Running, Assert.Single(first.Jobs).Outcome);
        Assert.Equal(JobStatus.Running, pendingJob.Metadata.Status);
        Assert.Equal(expected, pending.Status);

        var restartedExecutor = new RecordingInnerExecutor();
        await BuildRecovery(store, restartedExecutor, expected == JobStatus.Completed ? CompletedBatches(job) : null)
            .CompleteDeferredJobsAsync([job.RunId], [Jobs]);
        var completed = await store.LoadJobAsync(job.RunId);
        Assert.Equal(expected, completed.Metadata.Status);
        Assert.Equal(pending.Revision, completed.Metadata.CompletionRevision);
        Assert.Null(completed.Metadata.PendingCompletion);
        Assert.False(restartedExecutor.WasInvoked);
        Assert.Contains("report.md", store.ReportsFor(job.RunId).Keys);
        Assert.Contains("report.json", store.ReportsFor(job.RunId).Keys);
    }

    [Theory]
    [InlineData(false, "Copied and verified.")]
    [InlineData(true, "Recovered after interruption. Copied and verified.")]
    public async Task ReconcileEndpointWorkResult_ReportsInterruptionOnlyAfterRecovery(bool restart, string expectedMessage)
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("run-1", JobStatus.Running, new JobExecutionDispatchProof
        {
            ProofId = "test-run-proof", CreatedAt = Now, DestinationSpaceProofSatisfied = true, PlanSafetyProofSatisfied = true,
            PathReservation = new(@"C:\left", @"H:\right"), VolumeReservations = [new("H", 100)],
            EndpointOperationIds = ["run-1-copy-batch-source", "run-1-copy-batch-destination"]
        }, "act-0001");

        var artifacts = new FakeEndpointWorkArtifactStore();
        AddEndpointWorkResult(artifacts, Jobs, "run-1", "source", "act-0001");
        AddEndpointWorkResult(artifacts, Jobs, "run-1", "destination", "act-0001");

        var executor = new RecordingInnerExecutor();
        var reconcile = new OrchestratorJobReconciliationService(
            artifacts,
            new FakeClock(Now), dispatches: new FixtureDispatchReader());

        var svc = new OrchestratorJobRecoveryService(
            store,
            executor,
            reconcile,
            new FakeClock(Now),
            new ReportBuilder(new FakeClock(Now)),
            new RecoveryFakeMarkdownReportWriter(),
            new RecoveryFakeJsonReportWriter());

        if (restart)
            await svc.RecoverAsync(Jobs);
        else
            await svc.CompleteDeferredJobsAsync([job.RunId], [Jobs]);

        var log = ((FakeActionEventLog)job.EventLog).Events;
        Assert.Equal(expectedMessage, Assert.Single(log, e => e.ToState == ActionState.Finalized).Message);
    }

    [Fact]
    public async Task RecoverAsync_ReconcilesEndpointWorkResultFromSecondEndpointRoot()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("run-1", JobStatus.Running, new JobExecutionDispatchProof
        {
            ProofId = "test-run-proof", CreatedAt = Now, DestinationSpaceProofSatisfied = true, PlanSafetyProofSatisfied = true,
            PathReservation = new(@"C:\left", @"H:\right"), VolumeReservations = [new("H", 100)],
            EndpointOperationIds = ["run-1-copy-batch-source", "run-1-copy-batch-destination"]
        }, "act-0001");

        var artifacts = new FakeEndpointWorkArtifactStore();
        AddEndpointWorkResult(artifacts, Jobs, "run-1", "source", "act-0001");
        AddEndpointWorkResult(artifacts, SourceEndpointJobs, "run-1", "destination", "act-0001");

        var executor = new RecordingInnerExecutor();
        var reconcile = new OrchestratorJobReconciliationService(
            artifacts,
            new FakeClock(Now), dispatches: new FixtureDispatchReader());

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
    public async Task RunningWithoutProofRetainsReservationUntilOriginalEvidenceReturns()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("run-proofed", JobStatus.Running, dispatchProof: null, "act-0001");
        var executor = new PreconditionedRecoveryExecutor();
        var svc = BuildRecovery(store, executor);
        var recovered = Assert.Single((await svc.RecoverAsync(Jobs)).Jobs);
        Assert.Equal(RecoveryOutcome.Running, recovered.Outcome);
        Assert.Contains("Reservations remain held", recovered.Message);
        Assert.False(executor.WasInvoked);
        Assert.Single(await store.ListNonTerminalJobsAsync());
        Assert.Empty(store.ReportsFor(job.RunId));
        Assert.Empty(((FakeActionEventLog)job.EventLog).Events);

        await store.UpdateExecutionDispatchProofAsync(job, new JobExecutionDispatchProof
        {
            ProofId = "original", CreatedAt = Now, PlanRevision = PlanRevision.Compute(job.Plan),
            PathReservation = new(@"C:\left", @"H:\right"), VolumeReservations = [new("H", 100)],
            EndpointOperationIds = ["run-proofed-copy-batch-source", "run-proofed-copy-batch-destination"],
            DestinationSpaceProofSatisfied = true, PlanSafetyProofSatisfied = true
        });
        Assert.Equal(RecoveryOutcome.Completed, Assert.Single((await svc.RecoverAsync(Jobs)).Jobs).Outcome);
        Assert.Empty(await store.ListNonTerminalJobsAsync());
    }

    [Fact]
    public async Task RecoverAsync_PreconditionedExecutorWithoutDurableDispatchProof_FailsClosed()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("run-proofless", JobStatus.Created, dispatchProof: null, "act-0001");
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
    public async Task MissingLifetimeInspectorCannotSettleRoutedWork()
    {
        var store = new InMemoryJobStore();
        var proof = new JobExecutionDispatchProof
        {
            ProofId = "proof-run-1", CreatedAt = Now, PathReservation = new(@"C:\left", @"H:\right"),
            VolumeReservations = [new("H", 100)], DestinationSpaceProofSatisfied = true, PlanSafetyProofSatisfied = true,
            EndpointOperationIds = ["run-proofed-copy-batch-source", "run-proofed-copy-batch-destination"]
        };
        var job = await store.SeedJobAsync("run-proofed", JobStatus.Running, proof, "act-0001");
        var clock = new FakeClock(Now);
        var recovery = new OrchestratorJobRecoveryService(store, new PreconditionedRecoveryExecutor(),
            new OrchestratorJobReconciliationService(new FakeEndpointWorkArtifactStore(), clock), clock,
            new ReportBuilder(clock), new RecoveryFakeMarkdownReportWriter(), new RecoveryFakeJsonReportWriter());
        var result = Assert.Single((await recovery.RecoverAsync(Jobs)).Jobs);
        Assert.Equal(RecoveryOutcome.Running, result.Outcome);
        Assert.Equal(JobStatus.Running, (await store.LoadJobAsync(job.RunId)).Metadata.Status);
    }

    [Fact]
    public async Task RecoverAsync_PreconditionedExecutorWithDurableDispatchProof_UsesProofOverload()
    {
        var store = new InMemoryJobStore();
        var proof = new JobExecutionDispatchProof
        {
            ProofId = "proof-run-1",
            CreatedAt = Now,
            PathReservation = new(@"C:\left", @"H:\right"),
            VolumeReservations = [new("H", 100)],
            EndpointOperationIds = ["run-proofed-copy-batch-source", "run-proofed-copy-batch-destination"],
            DestinationSpaceProofSatisfied = true,
            PlanSafetyProofSatisfied = true
        };
        var job = await store.SeedJobAsync("run-proofed", JobStatus.Running, proof, "act-0001");
        var executor = new PreconditionedRecoveryExecutor();
        var svc = BuildRecovery(store, executor);

        var report = await svc.RecoverAsync(Jobs);

        var recovered = Assert.Single(report.Jobs);
        Assert.Equal(RecoveryOutcome.Completed, recovered.Outcome);
        Assert.NotNull(executor.DispatchPreconditions);
        Assert.Equal(job.RunId, executor.RunId);
        Assert.Equal(proof.ProofId, executor.DispatchPreconditions?.ProofId);
        Assert.True(executor.DispatchPreconditions?.DestinationSpaceProofSatisfied);
        Assert.True(executor.DispatchPreconditions?.PlanSafetyProofSatisfied);
        Assert.Equal([JobStatus.Completed], store.StatusTransitionsFor(job.RunId));
    }

    [Fact]
    public async Task RecoverAsync_ChangedDurablePlanDoesNotRedispatch()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("changed-plan", JobStatus.Running, "act-0001");
        await store.UpdateExecutionDispatchProofAsync(job, new JobExecutionDispatchProof
        {
            ProofId = "reviewed",
            CreatedAt = Now,
            DestinationSpaceProofSatisfied = true,
            PlanSafetyProofSatisfied = true,
            PlanRevision = PlanRevision.Compute(job.Plan with { RightRoot = @"H:\earlier-destination" })
        });
        var executor = new PreconditionedRecoveryExecutor();

        var report = await BuildRecovery(store, executor).RecoverAsync(Jobs);

        var result = Assert.Single(report.Jobs);
        Assert.Equal(RecoveryOutcome.Running, result.Outcome);
        Assert.Empty(store.StatusTransitionsFor(job.RunId));
        Assert.Empty(store.ReportsFor(job.RunId));
        Assert.Contains("changed since it was reviewed", result.Message);
        Assert.Null(executor.DispatchPreconditions);
    }

    [Fact]
    public async Task RecoverAsync_DeferredJobCompletesAfterBothBatchesReportTerminalResults()
    {
        var store = new InMemoryJobStore();
        var proof = new JobExecutionDispatchProof
        {
            ProofId = "proof-run-still-running",
            PathReservation = new(@"C:\left", @"H:\right"),
            VolumeReservations = [new("H", 100)],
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

        AddEndpointWorkResult(artifacts, SourceEndpointJobs, job.RunId, "source", "act-0001");
        var waiting = await svc.CompleteDeferredJobsAsync([job.RunId], [SourceEndpointJobs, Jobs]);
        Assert.Empty(waiting.Jobs);
        Assert.Equal([JobStatus.Running], store.StatusTransitionsFor(job.RunId));

        AddEndpointWorkResult(artifacts, Jobs, job.RunId, "destination", "act-0001");
        executor.ThrowStillRunning = false;
        store.FailNextJsonReportWrite = true;
        var interruptedReport = await svc.CompleteDeferredJobsAsync([job.RunId], [SourceEndpointJobs, Jobs]);
        Assert.Equal(RecoveryOutcome.Running, Assert.Single(interruptedReport.Jobs).Outcome);
        Assert.Equal([JobStatus.Running], store.StatusTransitionsFor(job.RunId));

        var completed = await svc.CompleteDeferredJobsAsync([job.RunId], [SourceEndpointJobs, Jobs]);

        Assert.Equal(RecoveryOutcome.Completed, Assert.Single(completed.Jobs).Outcome);
        Assert.Equal([JobStatus.Running, JobStatus.Completed], store.StatusTransitionsFor(job.RunId));
        Assert.Single(((FakeActionEventLog)job.EventLog).Events, e => e.ToState == ActionState.Finalized);
    }

    private static OrchestratorJobRecoveryService BuildRecovery(
        InMemoryJobStore store,
        IStagedPlanExecutor executor,
        FakeEndpointWorkArtifactStore? artifacts = null, DateTimeOffset? now = null) =>
        new(
            store,
            executor,
            new OrchestratorJobReconciliationService(
                artifacts ?? new FakeEndpointWorkArtifactStore(),
                new FakeClock(Now), dispatches: new FixtureDispatchReader()),
            new FakeClock(now ?? Now),
            new ReportBuilder(new FakeClock(Now)),
            new RecoveryFakeMarkdownReportWriter(),
            new RecoveryFakeJsonReportWriter(), operations: new LocalOnlyDispatch());

    private static FakeEndpointWorkArtifactStore CompletedBatches(JobHandle job)
    {
        var artifacts = new FakeEndpointWorkArtifactStore();
        var ids = job.Plan.Actions.Select(action => action.ActionId).ToArray();
        AddEndpointWorkResult(artifacts, Jobs, job.RunId, "source", ids);
        AddEndpointWorkResult(artifacts, Jobs, job.RunId, "destination", ids);
        return artifacts;
    }

    private static void AddEndpointWorkResult(
        FakeEndpointWorkArtifactStore artifacts,
        string root,
        string runId,
        string suffix,
        params string[] actionIds)
    {
        var operationId = EndpointOperationId.Parse($"{runId}-copy-batch-{suffix}");
        artifacts.Results[EndpointJobLayout.CompletedEndpointWorkResultPath(root, operationId.Value)] =
            new EndpointWorkResult
            {
                OperationId = operationId,
                EndpointId = suffix == "source" ? ManagedEndpointRoles.Left : ManagedEndpointRoles.Right,
                Status = EndpointOperationStatus.Succeeded,
                CompletedAt = Now,
                Items = actionIds.Select(actionId => new EndpointWorkResultItem
                {
                    ActionId = actionId, RelativePath = $"{actionId}.bin", AttemptCount = 0,
                    Status = EndpointOperationStatus.Succeeded,
                    StagedPayloadPath = FixtureDispatchReader.Stage(actionId),
                    DestinationPath = $@"H:\right\{actionId}.bin",
                    ExpectedChecksum = DigestA, ActualChecksum = DigestA, ChecksumAlgorithm = "SHA-256", FinalSizeBytes = 100
                }).ToArray()
            };
    }

    // Records inner executor interactions so the test can assert what was sent.
    private sealed class RecordingInnerExecutor(bool delivered = false) : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => !delivered;

        public bool WasInvoked { get; private set; }

        public async Task ExecuteAsync(JobHandle job, string endpointJobsFolder, EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken = default)
        {
            WasInvoked = true;
            var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
            foreach (var state in states.Where(state => !ActionStates.IsTerminal(state.State)))
            {
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = state.ActionId, Timestamp = Now, FromState = state.State, ToState = ActionState.Finalized,
                    Details = FixtureDispatchReader.Finalized(job, job.Plan.Actions.Single(a => a.ActionId == state.ActionId))
                }, cancellationToken);
            }
        }
    }

    // Supplies user cancel executor state for orchestrator job recovery service.
    private sealed class UserCancelExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => true;

        public Task ExecuteAsync(JobHandle job, string endpointJobsFolder, EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken = default) =>
            throw new OperationCanceledException("Cancelled via control channel.");
    }

    // Makes executor calls fail to detect unexpected use or exercise the failure boundary.
    private sealed class ThrowingExecutor(string message) : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => true;

        public Task ExecuteAsync(JobHandle job, string endpointJobsFolder, EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(message);
    }

    // Supplies preconditioned recovery executor state for orchestrator job recovery service.
    private sealed class PreconditionedRecoveryExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public string? RunId { get; private set; }
        public bool WasInvoked { get; private set; }
        public EndpointExecutionDispatchPreconditions? DispatchPreconditions { get; private set; }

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
                    Details = FixtureDispatchReader.Finalized(job, action),
                    Message = "Recovered with durable dispatch proof."
                }, cancellationToken);
            }
        }

        public bool ThrowStillRunning { get; set; }
    }

    // Supplies recovery fake markdown report writer state for orchestrator job recovery service.
    private sealed class RecoveryFakeMarkdownReportWriter : IMarkdownReportWriter
    {
        public string Render(RunReport report) => "md";
    }

    // Supplies recovery fake JSON report writer state for orchestrator job recovery service.
    private sealed class RecoveryFakeJsonReportWriter : IJsonReportWriter
    {
        public string Render(RunReport report) => "{}";
    }

    // Minimal in-memory job store for recovery testing.
    [Fact]
    public async Task RecoveryFixturePreservesWriterExclusionAndCompletionRevision()
    {
        var store = new InMemoryJobStore();
        var job = await store.SeedJobAsync("contract", JobStatus.Running, "act-0001");
        await AegisSync.Tests.JobRecoveryContract.VerifyAsync(
            () => store, job.RunId, () => Task.FromResult(store.SnapshotRevision));
    }

    private sealed class InMemoryJobStore : IJobRecoveryStore
    {
        public Task<IReadOnlyList<JobSummary>> InspectActiveJobsAsync(CancellationToken cancellationToken) =>
            ListNonTerminalJobsAsync(cancellationToken);
        private readonly Dictionary<string, JobHandle> _jobs = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<JobStatus>> _transitions = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<string, string>> _reports = new(StringComparer.OrdinalIgnoreCase);
        public bool FailNextJsonReportWrite { get; set; }
        public string? InterruptAt { get; set; }
        public Dictionary<string, RunReport> SavedReports { get; } = [];

        private void Interrupt(string stage)
        {
            if (stage != InterruptAt)
                return;
            InterruptAt = null;
            throw new IOException($"Simulated interruption at {stage}.");
        }

        public void SubstitutePlan(string id, SyncPlan substitute)
        {
            var stored = _jobs[id];
            _jobs[id] = new JobHandle
            {
                RunId = id, JobFolder = stored.JobFolder, Plan = substitute,
                Metadata = stored.Metadata, EventLog = stored.EventLog
            };
        }

        public Task WriteReportAsync(JobHandle job, string name, RunReport report, IRunReportWriter writer,
            CancellationToken cancellationToken)
        {
            Interrupt(name);
            SavedReports[name] = report;
            return WriteReportAsync(job, name, writer.Render(report), cancellationToken);
        }

        public Task<JobHandle> SeedJobAsync(
            string runId,
            JobStatus status,
            params string[] actionIds) =>
            SeedJobAsync(runId, status, new JobExecutionDispatchProof
            {
                ProofId = "test-admission", CreatedAt = Now, PathReservation = new(@"C:\left", @"H:\right"),
                VolumeReservations = [new("H", 100 * actionIds.Length)],
                EndpointOperationIds = [EndpointCopyBatchOperations.SourceFor(runId).Value,
                    EndpointCopyBatchOperations.DestinationFor(runId).Value],
                DestinationSpaceProofSatisfied = true, PlanSafetyProofSatisfied = true
            }, actionIds);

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
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = 100, ExpectedChecksum = DigestA,
                    ExpectedLastModifiedUtc = Now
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
                    ExecutionDispatchProof = dispatchProof is null
                        ? null
                        : dispatchProof with { PlanRevision = dispatchProof.PlanRevision ?? PlanRevision.Compute(plan) }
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

        public void ChangeOwner(string runId, JobOwner owner)
        {
            var old = _jobs[runId];
            _jobs[runId] = new JobHandle
            {
                RunId = old.RunId, JobFolder = old.JobFolder, Plan = old.Plan, EventLog = old.EventLog,
                Metadata = old.Metadata with { Owner = owner }
            };
        }

        public IReadOnlyDictionary<string, string> ReportsFor(string runId) =>
            _reports.TryGetValue(runId, out var dict) ? dict : new Dictionary<string, string>();

        public Task<JobHandle> LoadJobAsync(string runId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_jobs[runId]);

        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _writers = new();
        public Guid? SnapshotRevision { get; private set; }

        public Task<IAsyncDisposable?> TryAcquireRunWriterAsync(string runId, CancellationToken cancellationToken) =>
            Task.FromResult<IAsyncDisposable?>(_writers.TryAdd(runId, 0)
                ? new TestRunWriter(() => _writers.TryRemove(runId, out _)) : null);

        public Task CheckpointAsync(string runId, CancellationToken ct) =>
            SaveMetadata(runId, _jobs[runId].Metadata with { LastUpdatedAt = Now });

        public Task RecordResumptionAsync(string runId, DateTimeOffset interruption, CancellationToken ct)
        {
            var metadata = _jobs[runId].Metadata;
            Assert.Equal(interruption, metadata.InterruptedAt);
            return SaveMetadata(runId, metadata with
                { LastUpdatedAt = Now, InterruptedAt = null, OrchestratorExecutionInterrupted = false });
        }

        private Task SaveMetadata(string runId, JobMetadata metadata)
        {
            var old = _jobs[runId];
            _jobs[runId] = new JobHandle
            {
                RunId = old.RunId, JobFolder = old.JobFolder, Plan = old.Plan, EventLog = old.EventLog, Metadata = metadata
            };
            return Task.CompletedTask;
        }

        public Task RecordOrchestratorInterruptionAsync(string runId, CancellationToken cancellationToken)
        {
            var old = _jobs[runId];
            _jobs[runId] = new JobHandle
            {
                RunId = old.RunId, JobFolder = old.JobFolder, Plan = old.Plan, EventLog = old.EventLog,
                Metadata = old.Metadata with
                {
                    OrchestratorExecutionInterrupted = true,
                    InterruptedAt = old.Metadata.InterruptedAt ?? old.Metadata.LastUpdatedAt ?? old.Metadata.CreatedAt
                }
            };
            return Task.CompletedTask;
        }

        public Task WriteCompletionAsync(
            JobHandle job, JobCompletion completion, JobActionFailureSummary? publishedOutcome, CancellationToken cancellationToken)
        {
            if (publishedOutcome is not null)
                Interrupt("metadata");
            var stored = _jobs[job.RunId];
            var metadata = publishedOutcome is null
                ? stored.Metadata with { PendingCompletion = completion }
                : stored.Metadata with
                {
                    PendingCompletion = null,
                    CompletionRevision = completion.Revision,
                    Status = completion.Status
                };
            _jobs[job.RunId] = new JobHandle
            {
                RunId = stored.RunId,
                JobFolder = stored.JobFolder,
                Plan = stored.Plan,
                EventLog = stored.EventLog,
                Metadata = metadata
            };
            if (publishedOutcome is null)
                Interrupt("intent");
            return publishedOutcome is null ? Task.CompletedTask : UpdateStatusAsync(job, completion.Status, cancellationToken);
        }

        // Provides a controllable run writer so the test can exercise its caller in isolation.
        private sealed class TestRunWriter(Action release) : IAsyncDisposable
        {
            private Action? _release = release;
            public ValueTask DisposeAsync()
            {
                Interlocked.Exchange(ref _release, null)?.Invoke();
                return ValueTask.CompletedTask;
            }
        }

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

        public Task WriteCurrentStateAsync(JobHandle job, IReadOnlyList<ActionCurrentState> states,
            Guid? revision, CancellationToken cancellationToken)
        {
            Assert.Equal(_jobs[job.RunId].Metadata.PendingCompletion?.Revision, revision);
            Interrupt("state");
            SnapshotRevision = revision;
            return Task.CompletedTask;
        }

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
