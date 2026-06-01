namespace AegisSync.Application;

public sealed record EndpointOperationInfo(
    string RunId,
    string ActionId,
    string MarkerPath,
    DateTimeOffset StartedAt);

// Runtime "this claim is actively being processed" registry. Holds at most one item today;
// the same contract supports concurrency later. See docs/AegisSync-ResumeRecoveryDesign.md §3.
//
// IMPORTANT: the registry is runtime truth — a registry entry vanishing because the process
// died is exactly what makes a claim look orphaned to recovery. Durable truth lives in the
// per-claim event log + folder placement.
public interface IEndpointOperationRegistry
{
    bool IsActive(string runId, string actionId);
    IDisposable Register(EndpointOperationInfo info);
    IReadOnlyList<EndpointOperationInfo> Snapshot();
}

public sealed class InMemoryEndpointOperationRegistry : IEndpointOperationRegistry
{
    private readonly object _lock = new();
    private readonly Dictionary<string, EndpointOperationInfo> _byKey =
        new(StringComparer.Ordinal);

    public bool IsActive(string runId, string actionId)
    {
        lock (_lock) return _byKey.ContainsKey(Key(runId, actionId));
    }

    public IDisposable Register(EndpointOperationInfo info)
    {
        var key = Key(info.RunId, info.ActionId);
        lock (_lock)
        {
            if (_byKey.ContainsKey(key))
                throw new InvalidOperationException(
                    $"Operation already registered for runId={info.RunId} actionId={info.ActionId}.");
            _byKey[key] = info;
        }
        return new Releaser(this, key);
    }

    public IReadOnlyList<EndpointOperationInfo> Snapshot()
    {
        lock (_lock) return [.. _byKey.Values];
    }

    private static string Key(string runId, string actionId) => runId + "\0" + actionId;

    private sealed class Releaser : IDisposable
    {
        private readonly InMemoryEndpointOperationRegistry _owner;
        private readonly string _key;
        private bool _disposed;

        public Releaser(InMemoryEndpointOperationRegistry owner, string key)
        {
            _owner = owner;
            _key = key;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_owner._lock) _owner._byKey.Remove(_key);
        }
    }
}
