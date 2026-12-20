namespace AegisSync.Application.Tests;

// Checks that interrupted rows resume without repeating settled actions.
public sealed class ResumableStagedExecutorTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ExecuteAsync_TerminalActions_AreSkipped_NoNewEvents()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.Finalized));
        await log.AppendAsync(Transition("act-0002", ActionState.Approved, ActionState.Failed));

        var inner = new RecordingExecutor();
        var executor = new ResumableStagedExecutor(inner, new FakeClock(Now));

        await executor.ExecuteAsync(BuildJob(log, "act-0001", "act-0002"), "endpoint-jobs", new(true, true, "proof"));

        Assert.Empty(inner.ReceivedActions);
        Assert.Equal(2, log.Events.Count); // no resume events for terminal actions
    }

    [Fact]
    public async Task ExecuteAsync_FreshActions_PassThroughToInnerExecutor()
    {
        var log = new FakeActionEventLog();
        var inner = new RecordingExecutor();
        var executor = new ResumableStagedExecutor(inner, new FakeClock(Now));

        await executor.ExecuteAsync(BuildJob(log, "act-0001", "act-0002"), "endpoint-jobs", new(true, true, "proof"));

        Assert.Equal(["act-0001", "act-0002"], inner.ReceivedActions);
        Assert.Empty(log.Events); // resume only emits for mid-flight actions, not for fresh Approved
    }

    [Fact]
    public async Task ExecuteAsync_MidFlightAction_EmitsResumeEvent_ThenRunsInner()
    {
        // act-0001 was mid-copy when the orchestrator died.
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.CopyingToStaging));

        var inner = new RecordingExecutor();
        var executor = new ResumableStagedExecutor(inner, new FakeClock(Now));

        await executor.ExecuteAsync(BuildJob(log, "act-0001"), "endpoint-jobs", new(true, true, "proof"));

        Assert.Equal(["act-0001"], inner.ReceivedActions);
        var resumeEvent = log.Events[^1];
        Assert.Equal(ActionState.CopyingToStaging, resumeEvent.FromState);
        Assert.Equal(ActionState.Approved, resumeEvent.ToState);
        Assert.Contains("Resumed", resumeEvent.Message);
        Assert.NotNull(resumeEvent.Details);
        Assert.Equal("CopyingToStaging", resumeEvent.Details!["resumeFromState"]);
    }

    [Fact]
    public async Task ExecuteAsync_MixedJob_SkipsTerminalRunsRemaining()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.Finalized));
        await log.AppendAsync(Transition("act-0002", ActionState.Approved, ActionState.CopiedToStaging));
        // act-0003 was never started.

        var inner = new RecordingExecutor();
        var executor = new ResumableStagedExecutor(inner, new FakeClock(Now));

        await executor.ExecuteAsync(BuildJob(log, "act-0001", "act-0002", "act-0003"), "endpoint-jobs", new(true, true, "proof"));

        Assert.Equal(["act-0002", "act-0003"], inner.ReceivedActions);
        // Only act-0002 should have a resume event appended.
        Assert.Single(log.Events, e =>
            e.ToState == ActionState.Approved && (e.Message ?? "").Contains("Resumed"));
    }

    [Fact]
    public async Task ExecuteAsync_AllTerminal_DoesNotInvokeInner()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.Skipped));
        await log.AppendAsync(Transition("act-0002", ActionState.Approved, ActionState.DestinationVerificationFailed));

        var inner = new RecordingExecutor();
        var executor = new ResumableStagedExecutor(inner, new FakeClock(Now));

        await executor.ExecuteAsync(BuildJob(log, "act-0001", "act-0002"), "endpoint-jobs", new(true, true, "proof"));

        Assert.False(inner.WasInvoked);
    }

    [Fact]
    public async Task ExecuteAsync_AppliedTwice_IsIdempotent()
    {
        var log = new FakeActionEventLog();
        var inner = new TerminatingInnerExecutor();
        var executor = new ResumableStagedExecutor(inner, new FakeClock(Now));

        var job = BuildJob(log, "act-0001", "act-0002");

        await executor.ExecuteAsync(job, "endpoint-jobs", new(true, true, "proof"));
        var eventsAfterFirst = log.Events.Count;

        await executor.ExecuteAsync(job, "endpoint-jobs", new(true, true, "proof"));

        Assert.Equal(eventsAfterFirst, log.Events.Count);
        Assert.Equal(1, inner.InvocationCount);
    }

    [Fact]
    public async Task ExecuteAsync_WithDispatchPreconditions_ForwardsProofToPreconditionedInner()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(Transition("act-0001", ActionState.Approved, ActionState.Finalized));
        await log.AppendAsync(Transition("act-0002", ActionState.Approved, ActionState.CopyingToStaging));

        var inner = new PreconditionedRecordingExecutor();
        IStagedPlanExecutor executor =
            new ResumableStagedExecutor(inner, new FakeClock(Now));
        var proof = new EndpointExecutionDispatchPreconditions(
            DestinationSpaceProofSatisfied: true,
            PlanSafetyProofSatisfied: true,
            ProofId: "proof-1");

        await executor.ExecuteAsync(BuildJob(log, "act-0001", "act-0002", "act-0003"), "endpoint-jobs", proof);

        Assert.NotNull(inner.DispatchPreconditions);
        Assert.Equal(["act-0002", "act-0003"], inner.ReceivedActions);
        Assert.Equal(proof, inner.DispatchPreconditions);
    }

    private static ActionEvent Transition(string actionId, ActionState from, ActionState to) => new()
    {
        ActionId = actionId,
        Timestamp = Now,
        FromState = from,
        ToState = to
    };

    private static JobHandle BuildJob(IActionEventLog log, params string[] actionIds)
    {
        var actions = actionIds.Select(id => new SyncAction
        {
            ActionId = id,
            RelativePath = RelativeFilePath.Parse($"{id}.bin"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight
        }).ToArray();

        return new JobHandle
        {
            RunId = "run-test",
            JobFolder = @"C:\Jobs\run-test",
            Metadata = new JobMetadata { RunId = "run-test", CreatedAt = Now, Status = JobStatus.Running },
            Plan = new SyncPlan
            {
                RunIdCandidate = "run-test",
                LeftRoot = @"C:\left",
                RightRoot = @"H:\right",
                SyncMode = SyncMode.OneWayLeftToRight,
                CompareMode = CompareMode.Checksum,
                GeneratedAt = Now,
                Actions = actions
            },
            EventLog = log
        };
    }

    // Records executor interactions so the test can assert what was sent.
    private sealed class RecordingExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public List<string> ReceivedActions { get; } = [];
        public bool WasInvoked { get; private set; }

        public Task ExecuteAsync(JobHandle job, string endpointJobsFolder, EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken = default)
        {
            WasInvoked = true;
            ReceivedActions.AddRange(job.Plan.Actions.Select(a => a.ActionId));
            return Task.CompletedTask;
        }
    }

    // Drives every received action to Finalized so subsequent passes see terminal state.
    private sealed class TerminatingInnerExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public int InvocationCount { get; private set; }

        public async Task ExecuteAsync(JobHandle job, string endpointJobsFolder, EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken = default)
        {
            InvocationCount++;
            foreach (var action in job.Plan.Actions)
            {
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = action.ActionId,
                    Timestamp = Now,
                    FromState = ActionState.Approved,
                    ToState = ActionState.Finalized,
                    Message = "inner done"
                }, cancellationToken);
            }
        }
    }

    // Supplies preconditioned recording executor state for resumable staged executor.
    private sealed class PreconditionedRecordingExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public List<string> ReceivedActions { get; } = [];
        public EndpointExecutionDispatchPreconditions? DispatchPreconditions { get; private set; }

        public Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            EndpointExecutionDispatchPreconditions dispatchPreconditions,
            CancellationToken cancellationToken = default)
        {
            DispatchPreconditions = dispatchPreconditions;
            ReceivedActions.AddRange(job.Plan.Actions.Select(a => a.ActionId));
            return Task.CompletedTask;
        }
    }
}
