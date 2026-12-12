using System.Collections.Concurrent;
using AegisSync.Service.Roles;

namespace AegisSync.Service.Tests;

// Exercises a blocked deferred attempt alongside a run that needs another observation pass.
public sealed class DeferredRunObserverTests
{
    [Fact]
    public async Task RunAsync_OtherRunsGetAnotherPassWhileOneIsStalled()
    {
        var pending = new ConcurrentDictionary<string, byte>();
        pending.TryAdd("blocked", 0);
        pending.TryAdd("healthy", 0);
        var blockedStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthyCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var healthyPasses = 0;
        var observing = DeferredRunObserver.RunAsync(pending, TimeSpan.FromMilliseconds(20), capacity: 2,
            async (runId, ct) =>
            {
                if (runId == "blocked")
                {
                    blockedStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    return false;
                }

                if (Interlocked.Increment(ref healthyPasses) != 2)
                    return false;
                healthyCompleted.TrySetResult();
                return true;
            }, stop.Token);

        try
        {
            await blockedStarted.Task.WaitAsync(stop.Token);
            await healthyCompleted.Task.WaitAsync(stop.Token);
            Assert.True(pending.ContainsKey("blocked"));
        }
        finally
        {
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => observing);
        }
    }
}
