using System.Collections.Concurrent;

namespace AegisSync.Service.Roles;

// Schedules bounded reconciliation attempts without waiting for a stalled run to finish its pass.
internal static class DeferredRunObserver
{
    public static async Task RunAsync(
        ConcurrentDictionary<string, byte> pending, TimeSpan interval, int capacity,
        Func<string, CancellationToken, Task<bool>> observe, CancellationToken cancellationToken,
        Action<int, int>? reportPoll = null)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var ct = lifetime.Token;
        using var timer = new PeriodicTimer(interval);
        var active = new Dictionary<string, Task<bool>>(StringComparer.Ordinal);
        var waiting = new FairWorkQueue(StringComparer.Ordinal);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                foreach (var (runId, attempt) in active.Where(pair => pair.Value.IsCompleted).ToArray())
                {
                    if (await attempt)
                        pending.TryRemove(runId, out _);
                    active.Remove(runId);
                }

                var candidates = pending.Keys.ToArray();
                foreach (var runId in waiting.Take(candidates, active, capacity))
                {
                    // A synchronous filesystem probe must occupy only its own observer slot.
                    active.Add(runId, Task.Run(() => observe(runId, ct), ct));
                }
                reportPoll?.Invoke(active.Count, candidates.Length);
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
