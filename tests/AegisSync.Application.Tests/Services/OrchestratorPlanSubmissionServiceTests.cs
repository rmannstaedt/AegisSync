namespace AegisSync.Application.Tests;

// Verifies orchestrator plan submission service behavior against its callers' expectations.
public sealed class OrchestratorPlanSubmissionServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 19, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(false, "no bound plan approval")]
    [InlineData(true, "changed since it was reviewed")]
    public async Task ProcessAsync_RequiresTheApprovedPlanRevision(bool bindDifferentPlan, string expectedMessage)
    {
        var reviewed = Plan();
        var submitted = reviewed with { RightRoot = @"H:\other-target" };
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(submitted), new FinalizingExecutor());

        var result = await service.ProcessAsync(new OrchestratorPlanSubmissionRequest
        {
            RunId = "reviewed-run",
            PlanPath = "approved-plan.json",
            PlanRevision = bindDifferentPlan ? PlanRevision.Compute(reviewed) : null,
            SafetyOverrideApproved = true
        });

        Assert.Equal(SubmissionClaimDisposition.ArchiveRejected, result.Disposition);
        Assert.Null(result.TerminalStatus);
        Assert.Contains(expectedMessage, result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(store.CreatedJob);
    }

    [Fact]
    public async Task ProcessAsync_RejectsAnOverrideForADifferentSafetyAssessment()
    {
        var plan = Plan();
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(plan), new FinalizingExecutor());

        var result = await service.ProcessAsync(new OrchestratorPlanSubmissionRequest
        {
            RunId = "changed-assessment",
            PlanPath = "approved-plan.json",
            PlanRevision = PlanRevision.Compute(plan),
            SafetyOverrideApproved = true,
            SafetyAssessmentRevision = PlanRevision.ComputeSafetyAssessment(
                new PlanSafetyAssessment(true, [new PlanSafetyFinding("earlier-warning", "Earlier warning", 1, null)]))
        });

        Assert.Equal(SubmissionClaimDisposition.ArchiveRejected, result.Disposition);
        Assert.Null(result.TerminalStatus);
        Assert.Contains("safety findings changed", result.Message);
        Assert.Null(store.CreatedJob);
    }

    [Theory]
    [InlineData(SyncMode.TwoWay, SyncActionType.CopyNew, "cannot be executed")]
    [InlineData(SyncMode.VerifyOnly, SyncActionType.CopyNew, "verify-only plan")]
    [InlineData(SyncMode.OneWayLeftToRight, SyncActionType.CopyOverwrite, "destination size or timestamp")]
    public async Task ProcessAsync_RejectsUnsupportedActionsAndIncompleteOverwrites(
        SyncMode mode, SyncActionType type, string expectedMessage)
    {
        var source = Plan();
        var plan = source with { SyncMode = mode, Actions = [source.Actions.Single() with { Type = type }] };
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(plan), new FinalizingExecutor());

        var result = await service.ProcessAsync(new OrchestratorPlanSubmissionRequest
        {
            RunId = "invalid-plan",
            PlanPath = "approved-plan.json",
            PlanRevision = PlanRevision.Compute(plan)
        });

        Assert.Equal(SubmissionClaimDisposition.ArchiveRejected, result.Disposition);
        Assert.Null(result.TerminalStatus);
        Assert.Contains(expectedMessage, result.Message);
        Assert.Null(store.CreatedJob);
    }

    [Fact]
    public async Task ProcessAsync_DoesNotRequireSingularEndpointJobRoot()
    {
        var store = new FakeJobStore();
        var executor = new FinalizingExecutor();
        var service = BuildService(store, new FakePlanReader(Plan()), executor);

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest { RunId = "run-1", PlanPath = "plan.json", PlanRevision = PlanRevision.Compute(Plan()) });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Completed, result.TerminalStatus);
        Assert.Equal("", executor.EndpointRootArgument);
        Assert.NotNull(store.CreatedJob);
        Assert.Equal([JobStatus.Running, JobStatus.Completed], store.StatusTransitions);
    }

    [Fact]
    public async Task ProcessAsync_ExecutesSubmittedPlan_AndWritesStateAndReports()
    {
        var plan = Plan();
        var store = new FakeJobStore();
        var executor = new FinalizingExecutor();
        var service = BuildService(store, new FakePlanReader(plan), executor);

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = plan.RunIdCandidate,
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(plan),
                SubmittedAt = Now
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Completed, result.TerminalStatus);
        Assert.Equal(plan.RunIdCandidate, result.RunId);
        Assert.Equal("", executor.EndpointRootArgument);
        Assert.NotNull(store.CreatedJob);
        Assert.Single(store.WrittenStates);
        Assert.Contains("report.md", store.Reports.Keys);
        Assert.Contains("report.json", store.Reports.Keys);
        Assert.Equal(1, result.Summary?.Finalized);
        Assert.Equal([JobStatus.Running, JobStatus.Completed], store.StatusTransitions);
    }

    [Fact]
    public async Task ProcessAsync_SafetySkippedAction_MarksJobFailed()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(Plan()), new SafetySkippedExecutor());

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-skip",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(Plan()),
                SubmittedAt = Now
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Failed, result.TerminalStatus);
        Assert.Equal(1, result.Summary?.Skipped);
        Assert.Equal([JobStatus.Running, JobStatus.Failed], store.StatusTransitions);
    }

    [Fact]
    public async Task ProcessAsync_UserIgnoredAction_MarksJobCompleted()
    {
        var basePlan = Plan();
        var plan = basePlan with
        {
            Actions =
            [
                basePlan.Actions[0] with { Approval = PlanActionApproval.Ignore }
            ]
        };
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(plan), new SafetySkippedExecutor());

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-ignore",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(plan),
                SubmittedAt = Now
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Completed, result.TerminalStatus);
        Assert.Equal(1, result.Summary?.Skipped);
        Assert.Equal([JobStatus.Running, JobStatus.Completed], store.StatusTransitions);
    }

    [Fact]
    public async Task ProcessAsync_UsesSubmitRequestRunId_AsAuthoritativeJobId()
    {
        var plan = Plan() with { RunIdCandidate = "plan-run" };
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(plan), new FinalizingExecutor());

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "submit-run",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(plan),
                SubmittedAt = Now
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Completed, result.TerminalStatus);
        Assert.Equal("submit-run", result.RunId);
        Assert.Equal("submit-run", store.CreatedJob?.Plan.RunIdCandidate);
    }

    [Fact]
    public async Task ProcessAsync_StoresNamedJobDefinitionMetadata()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(Plan()), new FinalizingExecutor());

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "submit-run",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(Plan()),
                SubmittedAt = Now,
                JobDefinitionName = "photos",
                JobName = "Photos",
                FolderPairId = "pair-photos"
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Completed, result.TerminalStatus);
        Assert.Equal("photos", store.CreatedJob?.Metadata.ProfileId);
        Assert.Equal("Photos", store.CreatedJob?.Metadata.DisplayName);
        Assert.Equal("pair-photos", store.CreatedJob?.Metadata.FolderPairId);
    }

    [Fact]
    public async Task ProcessAsync_CompletedEligibleJob_RecordsPerformanceAfterTerminalStatus()
    {
        var operations = new List<string>();
        var store = new FakeJobStore(operations);
        var history = new RecordingPerformanceHistoryStore(operations);
        var service = BuildService(
            store,
            new FakePlanReader(LargePlan()),
            new TimedFinalizingExecutor(),
            performanceHistoryStore: history);

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-history",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(LargePlan()),
                SubmittedAt = Now,
                JobDefinitionName = "backup",
                JobName = "Backup",
                FolderPairId = "photos"
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Completed, result.TerminalStatus);
        var observation = Assert.Single(history.Observations);
        Assert.Equal("backup", observation.Key.ProfileId);
        Assert.Equal("photos", observation.Key.FolderPairId);
        Assert.Equal("SHA-256", observation.Key.HashAlgorithm);
        Assert.Equal(JobExecutionDispatchProof.EndpointPreconditionedExecutorKind, observation.Key.TransferMode);
        Assert.True(operations.IndexOf("status:Completed") < operations.IndexOf("history"));
    }

    [Fact]
    public async Task ProcessAsync_HistoryWriteFailure_DoesNotFailCompletedJob()
    {
        var store = new FakeJobStore();
        var service = BuildService(
            store,
            new FakePlanReader(LargePlan()),
            new TimedFinalizingExecutor(),
            performanceHistoryStore: new ThrowingPerformanceHistoryStore());

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-history-fail",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(LargePlan()),
                SubmittedAt = Now,
                JobDefinitionName = "backup",
                FolderPairId = "photos"
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Completed, result.TerminalStatus);
        Assert.Equal([JobStatus.Running, JobStatus.Completed], store.StatusTransitions);
    }

    [Fact]
    public async Task ProcessAsync_FailureDominatedJob_DoesNotRecordPerformance()
    {
        var store = new FakeJobStore();
        var history = new RecordingPerformanceHistoryStore();
        var service = BuildService(
            store,
            new FakePlanReader(LargePlan()),
            new ThrowingExecutor("executor failed"),
            performanceHistoryStore: history);

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-failed-history",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(LargePlan()),
                SubmittedAt = Now,
                JobDefinitionName = "backup",
                FolderPairId = "photos"
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Failed, result.TerminalStatus);
        Assert.Empty(history.Observations);
    }

    [Fact]
    public async Task ProcessAsync_SuspiciousPlan_CreatesFailedJobArtifact()
    {
        var plan = Plan() with
        {
            Actions = Enumerable.Range(1, 20).Select(i => new SyncAction
            {
                ActionId = $"act-{i:0000}",
                RelativePath = RelativeFilePath.Parse($"file-{i}.txt"),
                Type = SyncActionType.CopyOverwrite,
                Reason = ActionReason.NewerLeft,
                ExpectedDestinationSizeBytes = 90,
                ExpectedDestinationLastModifiedUtc = Now,
                ExpectedSizeBytes = 100,
                ExpectedLastModifiedUtc = Now
            }).ToArray()
        };
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(plan), new FinalizingExecutor());

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-suspicious",
                RecoveryHours = 36,
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(plan),
                SubmittedAt = Now
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Failed, result.TerminalStatus);
        Assert.Contains("suspicious-batch", result.Message);
        Assert.NotNull(result.JobFolder);
        Assert.NotNull(store.CreatedJob);
        Assert.Equal(36, store.CreatedJob.Metadata.RecoveryHours);
        Assert.Equal([JobStatus.Failed], store.StatusTransitions);
        Assert.Contains("suspicious-batch", store.Reports["failure.md"]);
    }

    [Fact]
    public async Task ProcessAsync_InsufficientDestinationSpace_CreatesFailedJobArtifactBeforeExecution()
    {
        var plan = Plan() with
        {
            RightRoot = @"C:\right",
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("big.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = 10L * 1024 * 1024,
                    ExpectedLastModifiedUtc = Now
                }
            ]
        };
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\right");
        fs.AvailableFreeSpaceByRoot[@"C:\"] = 5L * 1024 * 1024;
        var store = new FakeJobStore();
        var service = BuildService(
            store,
            new FakePlanReader(plan),
            new FinalizingExecutor(),
            new DestinationSpaceScheduler(fs));

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-space",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(plan),
                SubmittedAt = Now
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Failed, result.TerminalStatus);
        Assert.Contains("Destination-space safety", result.Message);
        Assert.NotNull(result.JobFolder);
        Assert.NotNull(store.CreatedJob);
        Assert.Equal([JobStatus.Failed], store.StatusTransitions);
        Assert.Contains("Destination-space safety", store.Reports["failure.md"]);
    }

    [Fact]
    public async Task ProcessAsync_EndpointPreconditionedExecutorReceivesDispatchProofAfterSafetyGates()
    {
        var store = new FakeJobStore();
        var executor = new ProofRecordingExecutor();
        var service = BuildService(store, new FakePlanReader(Plan()), executor);

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-endpoint-proof",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(Plan()),
                SubmittedAt = Now
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Completed, result.TerminalStatus);
        Assert.NotNull(executor.DispatchPreconditions);
        Assert.True(executor.DispatchPreconditions.DestinationSpaceProofSatisfied);
        Assert.True(executor.DispatchPreconditions.PlanSafetyProofSatisfied);
        Assert.Contains("run-endpoint-proof", executor.DispatchPreconditions.ProofId);
    }

    [Fact]
    public async Task ProcessAsync_PersistsDispatchProofBeforeRunningAndExecution()
    {
        var operations = new List<string>();
        var store = new FakeJobStore(operations);
        var executor = new ProofRecordingExecutor(operations);
        var service = BuildService(store, new FakePlanReader(Plan()), executor);

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-durable-proof",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(Plan()),
                SubmittedAt = Now
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Completed, result.TerminalStatus);
        var proof = Assert.Single(store.DispatchProofs);
        Assert.Equal("submission-run-durable-proof", proof.ProofId);
        Assert.Equal(Now, proof.CreatedAt);
        Assert.True(proof.DestinationSpaceProofSatisfied);
        Assert.True(proof.PlanSafetyProofSatisfied);
        Assert.True(operations.IndexOf("proof") < operations.IndexOf("status:Running"));
        Assert.True(operations.IndexOf("proof") < operations.IndexOf("execute-with-proof"));
    }

    [Fact]
    public async Task ProcessAsync_UnreadablePlan_FailsWithoutCreatingJobArtifact()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new ThrowingPlanReader("bad json"), new FinalizingExecutor());

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-bad-plan",
                PlanPath = "bad-plan.json",
                PlanRevision = PlanRevision.Compute(Plan()),
                SubmittedAt = Now
            });

        Assert.Equal(SubmissionClaimDisposition.ArchiveRejected, result.Disposition);
        Assert.Null(result.TerminalStatus);
        Assert.Null(result.JobFolder);
        Assert.Null(store.CreatedJob);
        Assert.Contains("Could not read submitted plan", result.Message);
    }

    [Fact]
    public async Task ProcessAsync_UnsafeRunId_FailsWithoutCreatingJobArtifact()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(Plan()), new FinalizingExecutor());

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = @"..\escape",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(Plan()),
                SubmittedAt = Now
            });

        Assert.Equal(SubmissionClaimDisposition.ArchiveRejected, result.Disposition);
        Assert.Null(result.TerminalStatus);
        Assert.Null(result.JobFolder);
        Assert.Null(store.CreatedJob);
        Assert.Contains("unsafe", result.Message);
    }

    [Fact]
    public async Task ProcessAsync_SuspiciousPlanWithSafetyOverride_Executes()
    {
        var plan = Plan() with
        {
            Actions = Enumerable.Range(1, 20).Select(i => new SyncAction
            {
                ActionId = $"act-{i:0000}",
                RelativePath = RelativeFilePath.Parse($"file-{i}.txt"),
                Type = SyncActionType.CopyOverwrite,
                Reason = ActionReason.NewerLeft,
                ExpectedDestinationSizeBytes = 90,
                ExpectedDestinationLastModifiedUtc = Now,
                ExpectedSizeBytes = 100,
                ExpectedLastModifiedUtc = Now
            }).ToArray()
        };
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(plan), new FinalizingExecutor());

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-reviewed",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(plan),
                SubmittedAt = Now,
                SafetyOverrideApproved = true,
                SafetyAssessmentRevision = PlanRevision.ComputeSafetyAssessment(new SuspiciousBatchPlanSafetyGuard().Assess(plan))
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Completed, result.TerminalStatus);
        Assert.NotNull(store.CreatedJob);
    }

    [Fact]
    public async Task ProcessAsync_UserCancellation_MarksJobCancelled()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(Plan()), new UserCancelExecutor());

        await Assert.ThrowsAsync<OperationCanceledException>(() => service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-cancel",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(Plan()),
                SubmittedAt = Now
            }));

        Assert.Equal([JobStatus.Running, JobStatus.Cancelled], store.StatusTransitions);
        Assert.Single(store.WrittenStates);
        Assert.Contains("report.md", store.Reports.Keys);
        Assert.Contains("report.json", store.Reports.Keys);
    }

    [Fact]
    public async Task ProcessAsync_UserCancellation_WritesPartialStateAndReports()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(TwoActionPlan()), new PartiallyFinalizingCancelExecutor());

        await Assert.ThrowsAsync<OperationCanceledException>(() => service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-cancel",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(TwoActionPlan()),
                SubmittedAt = Now
            }));

        Assert.Contains(store.WrittenStates, s => s.ActionId == "act-0001" && s.State == ActionState.Finalized);
        Assert.Contains(store.WrittenStates, s => s.ActionId == "act-0002" && s.State == ActionState.Approved);
        Assert.Contains("finalized=1", store.Reports["report.md"]);
        Assert.Contains("planned=2", store.Reports["report.json"]);
    }

    [Fact]
    public async Task ProcessAsync_ExecutionException_MarksJobFailedAndWritesFailureArtifacts()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(Plan()), new ThrowingExecutor("executor failed"));

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-execute-failed",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(Plan()),
                SubmittedAt = Now
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Failed, result.TerminalStatus);
        Assert.NotNull(result.JobFolder);
        Assert.Equal([JobStatus.Running, JobStatus.Failed], store.StatusTransitions);
        Assert.Contains(store.WrittenStates, s => s.ActionId == "act-0001" && s.State == ActionState.Failed);
        Assert.Contains("report.md", store.Reports.Keys);
        Assert.Contains("report.json", store.Reports.Keys);
        Assert.Contains(((FakeActionEventLog)store.CreatedJob!.EventLog).Events, e =>
            e.ActionId == "act-0001" &&
            e.ToState == ActionState.Failed &&
            (e.Message ?? "").Contains("executor failed"));
    }

    [Fact]
    public async Task ProcessAsync_EndpointPreconditionedExecutionException_DoesNotFailRowsWithoutEndpointResult()
    {
        var store = new FakeJobStore();
        var service = BuildService(
            store,
            new FakePlanReader(Plan()),
            new ThrowingPreconditionedExecutor("destination publish failed"));

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-endpoint-dispatch-failed",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(Plan()),
                SubmittedAt = Now
            });

        Assert.Equal(SubmissionClaimDisposition.Release, result.Disposition);
        Assert.Equal(JobStatus.Failed, result.TerminalStatus);
        Assert.NotNull(result.JobFolder);
        Assert.Equal([JobStatus.Running, JobStatus.Failed], store.StatusTransitions);
        Assert.Contains(store.WrittenStates, s => s.ActionId == "act-0001" && s.State == ActionState.Approved);
        Assert.DoesNotContain(((FakeActionEventLog)store.CreatedJob!.EventLog).Events, e =>
            e.ActionId == "act-0001" &&
            e.ToState == ActionState.Failed);
        Assert.Contains("report.md", store.Reports.Keys);
        Assert.Contains("destination publish failed", result.Message);
    }

    [Fact]
    public async Task ProcessAsync_EndpointWorkStillRunning_LeavesJobRunningAndWritesInspectionArtifacts()
    {
        var store = new FakeJobStore();
        var service = BuildService(
            store,
            new FakePlanReader(Plan()),
            new StillRunningPreconditionedExecutor());

        var result = await service.ProcessAsync(
            new OrchestratorPlanSubmissionRequest
            {
                RunId = "run-endpoint-still-running",
                PlanPath = "plan.json",
                PlanRevision = PlanRevision.Compute(Plan()),
                SubmittedAt = Now
            });

        Assert.Equal(SubmissionClaimDisposition.TrackRunning, result.Disposition);
        Assert.Null(result.TerminalStatus);
        Assert.Equal([JobStatus.Running], store.StatusTransitions);
        Assert.Contains(store.WrittenStates, s => s.ActionId == "act-0001" && s.State == ActionState.Approved);
        Assert.DoesNotContain(((FakeActionEventLog)store.CreatedJob!.EventLog).Events, e =>
            e.ActionId == "act-0001" &&
            e.ToState == ActionState.Failed);
        Assert.Contains("report.md", store.Reports.Keys);
        Assert.Contains("still running", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static OrchestratorPlanSubmissionService BuildService(
        FakeJobStore store,
        ISyncPlanReader planReader,
        IStagedPlanExecutor executor,
        DestinationSpaceScheduler? destinationSpaceScheduler = null,
        IPerformanceHistoryStore? performanceHistoryStore = null) =>
        new(
            store,
            planReader,
            executor,
            new ReportBuilder(new FakeClock(Now)),
            new FakeMarkdownReportWriter(),
            new FakeJsonReportWriter(),
            destinationSpaceScheduler ?? new DestinationSpaceScheduler(new FakeFileSystem()),
            new FakeClock(Now),
            new TestDispatchGate(),
            performanceHistoryStore: performanceHistoryStore, operations: new LocalOnlyDispatch());

    // Provides a controllable dispatch gate so the test can exercise its caller in isolation.
    private sealed class TestDispatchGate : ISetupWorkGate, IAsyncDisposable
    {
        public Task<IAsyncDisposable> EnterAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IAsyncDisposable>(this);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static SyncPlan Plan() => new()
    {
        RunIdCandidate = "run-1",
        LeftRoot = @"C:\left",
        RightRoot = @"H:\right",
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        Actions =
        [
            new SyncAction
            {
                ActionId = "act-0001",
                RelativePath = RelativeFilePath.Parse("file.txt"),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.MissingRight,
                ExpectedSizeBytes = 100,
                ExpectedLastModifiedUtc = Now
            }
        ]
    };

    private static SyncPlan TwoActionPlan() => Plan() with
    {
        Actions =
        [
            new SyncAction
            {
                ActionId = "act-0001",
                RelativePath = RelativeFilePath.Parse("done.txt"),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.MissingRight,
                ExpectedSizeBytes = 100,
                ExpectedLastModifiedUtc = Now
            },
            new SyncAction
            {
                ActionId = "act-0002",
                RelativePath = RelativeFilePath.Parse("not-started.txt"),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.MissingRight,
                ExpectedSizeBytes = 100,
                ExpectedLastModifiedUtc = Now
            }
        ]
    };

    private static SyncPlan LargePlan() => Plan() with
    {
        Actions = Enumerable.Range(1, 5).Select(i => new SyncAction
        {
            ActionId = $"act-{i:0000}",
            RelativePath = RelativeFilePath.Parse($"large-{i}.bin"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight,
            ExpectedSizeBytes = 256L * 1024 * 1024,
            ExpectedLastModifiedUtc = Now,
            ExpectedChecksumAlgorithm = "SHA-256"
        }).ToArray()
    };

    // Provides a controllable plan reader so the test can exercise its caller in isolation.
    private sealed class FakePlanReader(SyncPlan plan) : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(plan);
    }

    // Makes plan reader calls fail to detect unexpected use or exercise the failure boundary.
    private sealed class ThrowingPlanReader(string message) : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string path, CancellationToken cancellationToken = default) =>
            throw new InvalidDataException(message);
    }

    // Supplies finalizing executor state for orchestrator plan submission service.
    private sealed class FinalizingExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public string? EndpointRootArgument { get; private set; }

        public async Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken = default)
        {
            EndpointRootArgument = endpointJobsFolder;
            foreach (var action in job.Plan.Actions)
            {
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = action.ActionId,
                    Timestamp = Now,
                    FromState = ActionState.Approved,
                    ToState = ActionState.Finalized,
                    Details = FixtureDispatchReader.Finalized(job, action),
                    Message = "Done."
                }, cancellationToken);
            }
        }
    }

    // Supplies user cancel executor state for orchestrator plan submission service.
    private sealed class UserCancelExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken = default) =>
            throw new OperationCanceledException("Cancelled via control channel.");
    }

    // Supplies timed finalizing executor state for orchestrator plan submission service.
    private sealed class TimedFinalizingExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public async Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken = default)
        {
            for (var i = 0; i < job.Plan.Actions.Count; i++)
            {
                var action = job.Plan.Actions[i];
                var startedAt = Now.AddSeconds(i * 20);
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = action.ActionId,
                    Timestamp = startedAt,
                    FromState = ActionState.Approved,
                    ToState = ActionState.CopyingToStaging
                }, cancellationToken);
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = action.ActionId,
                    Timestamp = startedAt.AddSeconds(10),
                    FromState = ActionState.CopyingToStaging,
                    ToState = ActionState.CopiedToStaging,
                    Details = new Dictionary<string, string>
                    {
                        ["bytes"] = action.ExpectedSizeBytes!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    }
                }, cancellationToken);
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = action.ActionId,
                    Timestamp = startedAt.AddSeconds(11),
                    FromState = ActionState.CopiedToStaging,
                    ToState = ActionState.DestinationVerifying
                }, cancellationToken);
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = action.ActionId,
                    Timestamp = startedAt.AddSeconds(16),
                    FromState = ActionState.DestinationVerifying,
                    ToState = ActionState.Finalizing
                }, cancellationToken);
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = action.ActionId,
                    Timestamp = startedAt.AddSeconds(18),
                    FromState = ActionState.Finalizing,
                    ToState = ActionState.Finalized,
                    Details = FixtureDispatchReader.Finalized(job, action)
                }, cancellationToken);
            }
        }
    }

    // A row failed before the executor threw. Keep its failure distinct from a lost dispatch reply.
    private sealed class ThrowingExecutor(string message) : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public async Task ExecuteAsync(
            JobHandle job, string endpointJobsFolder,
            EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken = default)
        {
            foreach (var action in job.Plan.Actions)
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = action.ActionId, Timestamp = Now, FromState = ActionState.Approved,
                    ToState = ActionState.Failed, Message = message
                }, cancellationToken);
            throw new InvalidOperationException(message);
        }
    }

    // Makes preconditioned executor calls fail to detect unexpected use or exercise the failure boundary.
    private sealed class ThrowingPreconditionedExecutor(string message) : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            EndpointExecutionDispatchPreconditions dispatchPreconditions,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(message);
    }

    // Supplies still running preconditioned executor state for orchestrator plan submission service.
    private sealed class StillRunningPreconditionedExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            EndpointExecutionDispatchPreconditions dispatchPreconditions,
            CancellationToken cancellationToken = default) =>
            throw new EndpointWorkStillRunningException("source and destination buckets are still running");
    }

    // Supplies proof recording executor state for orchestrator plan submission service.
    private sealed class ProofRecordingExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        private readonly List<string>? _operations;

        public ProofRecordingExecutor(List<string>? operations = null)
        {
            _operations = operations;
        }

        public EndpointExecutionDispatchPreconditions? DispatchPreconditions { get; private set; }

        public async Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            EndpointExecutionDispatchPreconditions dispatchPreconditions,
            CancellationToken cancellationToken = default)
        {
            _operations?.Add("execute-with-proof");
            DispatchPreconditions = dispatchPreconditions;
            foreach (var action in job.Plan.Actions)
            {
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = action.ActionId,
                    Timestamp = Now,
                    FromState = ActionState.Approved,
                    ToState = ActionState.Finalized,
                    Details = FixtureDispatchReader.Finalized(job, action),
                    Message = "Endpoint proof accepted."
                }, cancellationToken);
            }
        }
    }

    // Supplies safety skipped executor state for orchestrator plan submission service.
    private sealed class SafetySkippedExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public async Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken = default)
        {
            await job.EventLog.AppendAsync(new ActionEvent
            {
                ActionId = "act-0001",
                Timestamp = Now,
                FromState = ActionState.Approved,
                ToState = ActionState.Skipped,
                Message = "Source drifted from plan."
            }, cancellationToken);
        }
    }

    // Supplies partially finalizing cancel executor state for orchestrator plan submission service.
    private sealed class PartiallyFinalizingCancelExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public async Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken = default)
        {
            await job.EventLog.AppendAsync(new ActionEvent
            {
                ActionId = "act-0001",
                Timestamp = Now,
                FromState = ActionState.Approved,
                ToState = ActionState.Finalized,
                Message = "Done."
            }, cancellationToken);

            throw new OperationCanceledException("Cancelled via control channel.");
        }
    }

    // Provides a controllable markdown report writer so the test can exercise its caller in isolation.
    private sealed class FakeMarkdownReportWriter : IMarkdownReportWriter
    {
        public string Render(RunReport report) =>
            $"planned={report.Summary.Planned}; finalized={report.Summary.Finalized}";
    }

    // Provides a controllable JSON report writer so the test can exercise its caller in isolation.
    private sealed class FakeJsonReportWriter : IJsonReportWriter
    {
        public string Render(RunReport report) =>
            $"planned={report.Summary.Planned}; finalized={report.Summary.Finalized}";
    }

    // Records performance history store interactions so the test can assert what was sent.
    private sealed class RecordingPerformanceHistoryStore(List<string>? operations = null) : IPerformanceHistoryStore
    {
        public List<PerformanceObservation> Observations { get; } = [];

        public Task<PerformanceHistoryRecord?> TryLoadAsync(
            PerformanceHistoryKey key,
            CancellationToken cancellationToken) =>
            Task.FromResult<PerformanceHistoryRecord?>(null);

        public Task SaveObservationAsync(
            PerformanceObservation observation,
            CancellationToken cancellationToken)
        {
            operations?.Add("history");
            Observations.Add(observation);
            return Task.CompletedTask;
        }
    }

    // Makes performance history store calls fail to detect unexpected use or exercise the failure boundary.
    private sealed class ThrowingPerformanceHistoryStore : IPerformanceHistoryStore
    {
        public Task<PerformanceHistoryRecord?> TryLoadAsync(
            PerformanceHistoryKey key,
            CancellationToken cancellationToken) =>
            Task.FromResult<PerformanceHistoryRecord?>(null);

        public Task SaveObservationAsync(
            PerformanceObservation observation,
            CancellationToken cancellationToken) =>
            throw new IOException("history store unavailable");
    }

    // Provides a controllable job store so the test can exercise its caller in isolation.
    private sealed class FakeJobStore : IJobSubmissionStore, IReservationInventory
    {
        public IReservationInventory ReservationProbe => this;

        public async Task<JobMetadata> ReadMetadataAsync(string runId, CancellationToken cancellationToken) =>
            (await LoadJobAsync(runId, cancellationToken)).Metadata;

        public Task<IReadOnlyList<JobSummary>> InspectActiveJobsAsync(CancellationToken cancellationToken) =>
            ListNonTerminalJobsAsync(cancellationToken);
        private readonly List<string>? _operations;

        public FakeJobStore(List<string>? operations = null)
        {
            _operations = operations;
        }

        public JobHandle? CreatedJob { get; private set; }
        public List<ActionCurrentState> WrittenStates { get; } = [];
        public Dictionary<string, string> Reports { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<JobStatus> StatusTransitions { get; } = [];
        public List<JobExecutionDispatchProof> DispatchProofs { get; } = [];

        public Task<JobHandle> CreateJobAsync(
            SyncPlan plan,
            string? profileId = null,
            string? displayName = null,
            CancellationToken cancellationToken = default,
            string? folderPairId = null,
            JobExecutionDispatchProof? dispatchProof = null,
            JobRecoveryContext? recovery = null)
        {
            _operations?.Add("create");
            if (dispatchProof is not null)
            {
                _operations?.Add("proof");
                DispatchProofs.Add(dispatchProof);
            }
            var runId = string.IsNullOrWhiteSpace(plan.RunIdCandidate) ? "generated" : plan.RunIdCandidate;
            CreatedJob = new JobHandle
            {
                RunId = runId,
                JobFolder = Path.Combine("jobs", runId),
                Metadata = new JobMetadata
                {
                    RunId = runId,
                    CreatedAt = Now,
                    RecoveryHours = recovery?.Hours ?? AutomaticRecovery.DefaultHours,
                    InterruptedAt = recovery?.InterruptedAt,
                    OrchestratorExecutionInterrupted = recovery?.InterruptedAt is not null,
                    ProfileId = profileId,
                    DisplayName = displayName,
                    FolderPairId = folderPairId,
                    ExecutionDispatchProof = dispatchProof
                },
                Plan = plan,
                EventLog = new FakeActionEventLog()
            };
            return Task.FromResult(CreatedJob);
        }

        public Task UpdateExecutionDispatchProofAsync(
            JobHandle job,
            JobExecutionDispatchProof proof,
            CancellationToken cancellationToken = default)
        {
            _operations?.Add("proof");
            DispatchProofs.Add(proof);
            return Task.CompletedTask;
        }

        public Task<JobHandle> LoadJobAsync(string runId, CancellationToken cancellationToken = default) =>
            Task.FromResult(CreatedJob ?? throw new DirectoryNotFoundException(runId));

        public Task<IAsyncDisposable?> TryAcquireRunWriterAsync(string runId, CancellationToken cancellationToken) =>
            Task.FromResult<IAsyncDisposable?>(new TestRunWriter());

        public Task WriteCompletionAsync(
            JobHandle job, JobCompletion completion, JobActionFailureSummary? publishedOutcome, CancellationToken cancellationToken)
        {
            var stored = CreatedJob!;
            var metadata = publishedOutcome is null
                ? stored.Metadata with { PendingCompletion = completion }
                : stored.Metadata with
                {
                    PendingCompletion = null,
                    CompletionRevision = completion.Revision,
                    Status = completion.Status
                };
            CreatedJob = new JobHandle
            {
                RunId = stored.RunId,
                JobFolder = stored.JobFolder,
                Plan = stored.Plan,
                EventLog = stored.EventLog,
                Metadata = metadata
            };
            return publishedOutcome is null ? Task.CompletedTask : UpdateStatusAsync(job, completion.Status, cancellationToken);
        }

        // Provides a controllable run writer so the test can exercise its caller in isolation.
        private sealed class TestRunWriter : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        public Task<IReadOnlyList<JobSummary>> InspectReservationsAsync(DateTimeOffset observedAt, CancellationToken ct) =>
            ListJobsAsync(ct);

        public Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobSummary>>(
                CreatedJob is null
                    ? []
                    : [new JobSummary(CreatedJob.RunId, CreatedJob.Metadata.CreatedAt, CreatedJob.JobFolder,
                        CreatedJob.Metadata.Status)]);

        public Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobSummary>>(
                CreatedJob is null || JobStatuses.IsTerminal(CreatedJob.Metadata.Status)
                    ? []
                    : [new JobSummary(CreatedJob.RunId, CreatedJob.Metadata.CreatedAt, CreatedJob.JobFolder,
                        CreatedJob.Metadata.Status)]);

        public Task UpdateStatusAsync(JobHandle job, JobStatus status, CancellationToken cancellationToken = default)
        {
            _operations?.Add($"status:{status}");
            StatusTransitions.Add(status);
            return Task.CompletedTask;
        }

        public Task WriteCurrentStateAsync(
            JobHandle job,
            IReadOnlyList<ActionCurrentState> states,
            Guid? revision, CancellationToken cancellationToken)
        {
            Assert.Equal(CreatedJob!.Metadata.PendingCompletion?.Revision, revision);
            WrittenStates.AddRange(states);
            return Task.CompletedTask;
        }

        public Task WriteReportAsync(
            JobHandle job,
            string reportFileName,
            string content,
            CancellationToken cancellationToken = default)
        {
            Reports[reportFileName] = content;
            return Task.CompletedTask;
        }
    }
}
