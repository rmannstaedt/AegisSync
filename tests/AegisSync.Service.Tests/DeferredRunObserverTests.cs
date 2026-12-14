using System.Collections.Concurrent;
using AegisSync.Service.Roles;

namespace AegisSync.Service.Tests;

// Exercises a blocked deferred attempt alongside a run that needs another observation pass.
public sealed class DeferredRunObserverTests
{
    [Fact]
    public void WaitingWorkPrecedesRetriesAndNewArrivalsWithoutReschedulingActiveOrRemovedWork()
    {
        var waiting = new FairWorkQueue(StringComparer.OrdinalIgnoreCase);
        var active = new Dictionary<string, Task>(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(["a", "b"], waiting.Take(["a", "b", "c", "d"], active, 2));
        active.Add("A", Task.CompletedTask);
        Assert.Equal(["d"], waiting.Take(["0", "a", "b", "d"], active, 2));
        active.Clear();
        Assert.Equal(["0", "b"], waiting.Take(["00", "0", "a", "b", "d"], active, 2));
        Assert.Empty(waiting.Take([], active, 2));
    }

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
