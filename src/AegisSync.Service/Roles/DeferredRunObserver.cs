using System.Collections.Concurrent;

namespace AegisSync.Service.Roles;

// Schedules bounded reconciliation attempts without waiting for a stalled run to finish its pass.
internal static class DeferredRunObserver
{
    public static async Task RunAsync(
        ConcurrentDictionary<string, byte> pending, TimeSpan interval, int capacity,
        Func<string, CancellationToken, Task<bool>> observe, CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var ct = lifetime.Token;
        using var timer = new PeriodicTimer(interval);
        var active = new Dictionary<string, Task<bool>>(StringComparer.Ordinal);
        var lastStarted = new Dictionary<string, long>(StringComparer.Ordinal);
        var sequence = 0L;
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                foreach (var (runId, attempt) in active.Where(pair => pair.Value.IsCompleted).ToArray())
                {
                    if (await attempt)
                    {
                        pending.TryRemove(runId, out _);
                        lastStarted.Remove(runId);
                    }
                    active.Remove(runId);
                }

                foreach (var runId in pending.Keys.Where(id => !active.ContainsKey(id))
                             .OrderBy(id => lastStarted.GetValueOrDefault(id)).Take(capacity - active.Count))
                {
                    lastStarted[runId] = ++sequence;
                    // A synchronous filesystem probe must occupy only its own observer slot.
                    active.Add(runId, Task.Run(() => observe(runId, ct), ct));
                }
            }
        }
        finally
        {
            await lifetime.CancelAsync();
            try { await Task.WhenAll(active.Values); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
