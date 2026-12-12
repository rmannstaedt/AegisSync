using AegisSync.Service.Roles;

namespace AegisSync.Service.Tests;

// Exercises competing hosts on a real spool through startup, cancellation, and worker drain.
public sealed class EndpointHostedServiceOwnershipTests
{
    [Fact]
    public async Task SecondHostWaitsForFirstHostsWorkersToDrain()
    {
        using var temp = new TempDirectory();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var firstWorker = new BlockingProcessor();
        var secondWorker = new BlockingProcessor();
        using var first = Host(temp.Root, firstWorker);
        using var second = Host(temp.Root, secondWorker);

        try
        {
            await first.StartAsync(deadline.Token);
            await firstWorker.Started.Task.WaitAsync(deadline.Token);
            await second.StartAsync(deadline.Token);
            var stopFirst = first.StopAsync(deadline.Token);
            await firstWorker.Stopping.Task.WaitAsync(deadline.Token);

            await Assert.ThrowsAsync<TimeoutException>(() =>
                secondWorker.Started.Task.WaitAsync(TimeSpan.FromMilliseconds(350)));
            Assert.False(stopFirst.IsCompleted);

            firstWorker.AllowDrain.TrySetResult();
            await stopFirst;
            await secondWorker.Started.Task.WaitAsync(deadline.Token);
        }
        finally
        {
            firstWorker.AllowDrain.TrySetResult();
            secondWorker.AllowDrain.TrySetResult();
            await first.StopAsync(deadline.Token);
            await second.StopAsync(deadline.Token);
        }
    }

    private static EndpointHostedService Host(string root, IEndpointWorkProcessor processor) =>
        new(new EndpointServiceOptions { JobsFolder = root, EndpointId = "aegis", AllowlistRoots = [] },
            new EndpointWorkRunner(processor, maxConcurrentWork: 1),
            new EndpointWorkRecoveryService(new SystemFileSystem(), new JsonEndpointWorkArtifactStore(), new SystemClock()));

    // Delays cleanup after observing cancellation so the host must retain the spool lease.
    private sealed class BlockingProcessor : IEndpointWorkProcessor
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Stopping { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowDrain { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ProcessOutcome?> ProcessOneAsync(
            string endpointJobsFolder, EndpointIdentity endpointId, IPathAllowlist allowlist, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            finally
            {
                Stopping.TrySetResult();
                await AllowDrain.Task;
            }

            return null;
        }
    }
}
