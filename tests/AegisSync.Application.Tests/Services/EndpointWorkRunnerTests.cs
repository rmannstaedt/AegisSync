namespace AegisSync.Application.Tests;

// Checks concurrent endpoint claims and the delay used when no work is available.
public sealed class EndpointWorkRunnerTests
{
    [Fact]
    public async Task RunAsync_ProcessesEndpointWorkConcurrently()
    {
        var processor = new BlockingEndpointWorkProcessor(workItemCount: 2);
        var runner = new EndpointWorkRunner(
            processor,
            idlePollInterval: TimeSpan.FromMilliseconds(5),
            maxConcurrentWork: 2);
        using var cts = new CancellationTokenSource();

        var run = runner.RunAsync(
            @"H:\EndpointJobs",
            EndpointIdentity.Parse("aegis"),
            UnrestrictedEndpointPathPolicy.Instance,
            cts.Token);

        await processor.TwoWorkItemsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, processor.MaxActiveCount);

        processor.AllowCompletion.SetResult();
        await WaitUntilAsync(() => processor.CompletedCount == 2);
        await cts.CancelAsync();
        await run;
    }

    [Fact]
    public async Task RunAsync_WhenNoWork_UsesIdleDelayBeforePollingAgain()
    {
        var processor = new EmptyEndpointWorkProcessor();
        var runner = new EndpointWorkRunner(
            processor,
            idlePollInterval: TimeSpan.FromSeconds(5),
            maxConcurrentWork: 2);
        using var cts = new CancellationTokenSource();

        var run = runner.RunAsync(
            @"H:\EndpointJobs",
            EndpointIdentity.Parse("aegis"),
            UnrestrictedEndpointPathPolicy.Instance,
            cts.Token);

        await WaitUntilAsync(() => processor.CallCount >= 2);
        await Task.Delay(50);

        Assert.Equal(2, processor.CallCount);

        await cts.CancelAsync();
        await run;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Delay(10, timeout.Token);
        }
    }

    // Holds endpoint work processor work at a controlled boundary so the test can observe the in-flight state.
    private sealed class BlockingEndpointWorkProcessor(int workItemCount) : IEndpointWorkProcessor
    {
        private int _remaining = workItemCount;
        private int _active;
        private int _started;
        private int _completed;

        public TaskCompletionSource TwoWorkItemsStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource AllowCompletion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int MaxActiveCount { get; private set; }
        public int CompletedCount => _completed;

        public async Task<ProcessOutcome?> ProcessOneAsync(
            string endpointJobsFolder,
            EndpointIdentity endpointId,
            IPathAllowlist allowlist,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Decrement(ref _remaining) < 0)
                return null;

            var active = Interlocked.Increment(ref _active);
            MaxActiveCount = Math.Max(MaxActiveCount, active);
            if (Interlocked.Increment(ref _started) == 2)
                TwoWorkItemsStarted.TrySetResult();

            await AllowCompletion.Task.WaitAsync(cancellationToken);

            Interlocked.Decrement(ref _active);
            Interlocked.Increment(ref _completed);
            return new ProcessOutcome(EndpointOperationStatus.Succeeded, null, $"op-{CompletedCount}", "done");
        }
    }

    // Supplies empty endpoint work processor state for endpoint work runner.
    private sealed class EmptyEndpointWorkProcessor : IEndpointWorkProcessor
    {
        private int _callCount;

        public int CallCount => _callCount;

        public Task<ProcessOutcome?> ProcessOneAsync(
            string endpointJobsFolder,
            EndpointIdentity endpointId,
            IPathAllowlist allowlist,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _callCount);
            return Task.FromResult<ProcessOutcome?>(null);
        }
    }
}
