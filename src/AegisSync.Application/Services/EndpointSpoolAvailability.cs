namespace AegisSync.Application;

// Tracks observed spool accessibility independently of whether endpoint work has completed.
public sealed class EndpointSpoolAvailability(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool Reachable, long Checked)> _ready =
        new(StringComparer.OrdinalIgnoreCase);

    public void Set(string root, bool reachable) => _ready[root] = (reachable, _clock.GetTimestamp());
    public bool CanAccess(string root) => _ready.TryGetValue(root, out var ready) && ready.Reachable;

    public void RequireAccess(string root)
    {
        if (!CanAccess(root))
            throw new IOException("Endpoint storage is unavailable or awaiting writer approval.");
    }

    public IReadOnlyDictionary<string, string> Snapshot(EndpointJobRootMap roots) =>
        roots.RootsByEndpointId.ToDictionary(pair => pair.Key,
            pair => _ready.TryGetValue(pair.Value, out var ready)
                ? !ready.Reachable ? "unavailable"
                    : _clock.GetElapsedTime(ready.Checked) > TimeSpan.FromSeconds(30) ? "stale" : "reachable"
                : "checking", StringComparer.OrdinalIgnoreCase);
}
