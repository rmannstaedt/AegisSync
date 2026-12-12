namespace AegisSync.Application;

// Tracks observed spool accessibility independently of whether endpoint work has completed.
public sealed class EndpointSpoolAvailability
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _ready =
        new(StringComparer.OrdinalIgnoreCase);

    public void Set(string root, bool reachable) => _ready[root] = reachable;
    public bool CanAccess(string root) => _ready.TryGetValue(root, out var ready) && ready;

    public IReadOnlyDictionary<string, string> Snapshot(EndpointJobRootMap roots) =>
        roots.RootsByEndpointId.ToDictionary(pair => pair.Key,
            pair => _ready.TryGetValue(pair.Value, out var ready)
                ? ready ? "reachable" : "unavailable"
                : "checking", StringComparer.OrdinalIgnoreCase);
}
