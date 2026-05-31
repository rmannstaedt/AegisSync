namespace AegisSync.Application;

public sealed class StagedTransferExecutorOptions
{
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan PerActionTimeout { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan CopyProgressSampleInterval { get; init; } = TimeSpan.FromSeconds(1);

    // Test hook: invoked after a marker is published but before the executor begins polling.
    // In tests this is where you can synchronously pump the endpoint and/or simulate corruption.
    // In production this is null and the endpoint runs independently.
    public Func<StageOutcome, CancellationToken, Task>? AfterStageAsync { get; init; }
}
