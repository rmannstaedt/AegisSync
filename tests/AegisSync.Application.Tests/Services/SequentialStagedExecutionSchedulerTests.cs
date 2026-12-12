namespace AegisSync.Application.Tests;

// Checks action order and operator control before another action starts.
public sealed class SequentialStagedExecutionSchedulerTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ExecuteAsync_InvokesActionsInOrder()
    {
        var scheduler = new SequentialStagedExecutionScheduler();
        var seen = new List<string>();

        await scheduler.ExecuteAsync(
            JobWith("act-0001", "act-0002", "act-0003"),
            Actions("act-0001", "act-0002", "act-0003"),
            (action, _) =>
            {
                seen.Add(action.ActionId);
                return Task.CompletedTask;
            });

        Assert.Equal(["act-0001", "act-0002", "act-0003"], seen);
    }

    [Fact]
    public async Task ExecuteAsync_PauseControllerBlocksBeforeNextAction()
    {
        var pause = new BlockingSecondWaitPauseController();
        var scheduler = new SequentialStagedExecutionScheduler(pause);
        var seen = new List<string>();

        var executeTask = scheduler.ExecuteAsync(
            JobWith("act-0001", "act-0002"),
            Actions("act-0001", "act-0002"),
            (action, _) =>
            {
                seen.Add(action.ActionId);
                return Task.CompletedTask;
            });

        await pause.SecondWaitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["act-0001"], seen);

        pause.ReleaseSecondWait();
        await executeTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["act-0001", "act-0002"], seen);
    }

    [Fact]
    public async Task ExecuteAsync_CancelRequestedBetweenActionsStopsBeforeNextAction()
    {
        var cancel = new CancelOnSecondActionGateController();
        var scheduler = new SequentialStagedExecutionScheduler(cancel);
        var seen = new List<string>();

        var ex = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            scheduler.ExecuteAsync(
                JobWith("act-0001", "act-0002"),
                Actions("act-0001", "act-0002"),
                (action, _) =>
                {
                    seen.Add(action.ActionId);
                    return Task.CompletedTask;
                }));

        Assert.Contains("Cancelled via control channel", ex.Message);
        Assert.Equal(["act-0001"], seen);
    }

    private static JobHandle JobWith(params string[] actionIds)
    {
        var actions = Actions(actionIds);
        return new JobHandle
        {
            RunId = "run-test",
            JobFolder = @"C:\Jobs\run-test",
            Metadata = new JobMetadata { RunId = "run-test", CreatedAt = Now },
            Plan = new SyncPlan
            {
                RunIdCandidate = "run-test",
                LeftRoot = @"C:\Left",
                RightRoot = @"C:\Right",
                SyncMode = SyncMode.OneWayLeftToRight,
                CompareMode = CompareMode.Checksum,
                GeneratedAt = Now,
                Actions = actions
            },
            EventLog = new FakeActionEventLog()
        };
    }

    private static SyncAction[] Actions(params string[] actionIds) =>
        actionIds.Select(id => new SyncAction
        {
            ActionId = id,
            RelativePath = RelativeFilePath.Parse($"{id}.bin"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight
        }).ToArray();

    // Holds second wait pause controller work at a controlled boundary so the test can observe the in-flight state.
    private sealed class BlockingSecondWaitPauseController : IJobPauseController
    {
        private readonly TaskCompletionSource _secondWaitEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseSecondWait =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _waitCalls;

        public TaskCompletionSource SecondWaitEntered => _secondWaitEntered;

        public bool IsPaused(string runId) => !_releaseSecondWait.Task.IsCompleted &&
            _secondWaitEntered.Task.IsCompleted;

        public bool IsCancelRequested(string runId) => false;
        public void Pause(string runId) { }
        public void Resume(string runId) => ReleaseSecondWait();
        public void RequestCancel(string runId) => ReleaseSecondWait();

        public async Task WaitWhilePausedAsync(string runId, CancellationToken ct)
        {
            var call = Interlocked.Increment(ref _waitCalls);
            if (call != 2)
                return;

            _secondWaitEntered.TrySetResult();
            await _releaseSecondWait.Task.WaitAsync(ct);
        }

        public void ReleaseSecondWait() => _releaseSecondWait.TrySetResult();
    }

    // Supplies cancel on second action gate controller state for sequential staged execution scheduler.
    private sealed class CancelOnSecondActionGateController : IJobPauseController
    {
        private int _cancelChecks;
        private bool _explicitCancelRequested;

        public bool IsPaused(string runId) => false;

        public bool IsCancelRequested(string runId) =>
            _explicitCancelRequested || Interlocked.Increment(ref _cancelChecks) >= 3;

        public void Pause(string runId) { }
        public void Resume(string runId) { }
        public void RequestCancel(string runId) => _explicitCancelRequested = true;
        public Task WaitWhilePausedAsync(string runId, CancellationToken ct) => Task.CompletedTask;
    }
}
