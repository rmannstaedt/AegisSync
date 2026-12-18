using System.Collections.Concurrent;

namespace AegisSync.Application;

// A hint for the next local pass only. Store indexes into the signed request, never
// payload paths or proof. Every terminal outcome is read from evidence before publication.
internal sealed class EndpointTransferRetries
{
    internal sealed record Pending(string Revision, int Count, int[] Indexes, EndpointBatchTally Work)
    {
        public int Settled => Count - Indexes.Length;
        public IEnumerable<EndpointWorkItem> Rows(EndpointWorkRequest request) =>
            Indexes.Select(i => request.Items![i]);
    }

    private readonly ConcurrentDictionary<EndpointOperationId, Pending> _pending = new();

    internal Pending? Take(EndpointWorkRequest request)
    {
        if (!_pending.TryRemove(request.OperationId, out var saved) ||
            saved.Revision != request.Authorization?.Signature || saved.Count != request.Items!.Count)
            return null;
        return saved;
    }

    internal void Remember(EndpointWorkRequest request, Pending? previous,
        IEnumerable<string> locked, int settled, EndpointBatchTally work)
    {
        if (request.Authorization?.Signature is not { Length: > 0 } revision)
            return;
        var ids = locked.ToHashSet(StringComparer.Ordinal);
        var all = request.Items!;
        if (ids.Count == 0 || ids.Count + settled != all.Count)
            return;
        var range = previous?.Indexes ?? Enumerable.Range(0, all.Count);
        var indexes = range.Where(index => ids.Contains(all[index].ActionId)).ToArray();
        if (indexes.Length != ids.Count)
            return;
        if (_pending.Count >= 16)
            _pending.Clear();
        _pending[request.OperationId] = new(revision, all.Count, indexes, work);
    }

    internal void Clear(EndpointOperationId id) => _pending.TryRemove(id, out _);
}
