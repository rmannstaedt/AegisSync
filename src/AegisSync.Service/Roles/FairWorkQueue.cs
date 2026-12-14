namespace AegisSync.Service.Roles;

// Each polling loop owns its own waiting order. The current snapshot alone determines eligibility.
internal sealed class FairWorkQueue(StringComparer comparer)
{
    private readonly List<string> _waiting = [];

    public IReadOnlyList<string> Take<T>(
        IReadOnlyCollection<string> candidates, IReadOnlyDictionary<string, T> active, int capacity)
    {
        // Keep those still waiting ahead of retries and new arrivals, even under continuous load.
        var available = new HashSet<string>(candidates, comparer);
        available.ExceptWith(active.Keys);
        _waiting.RemoveAll(id => !available.Remove(id));
        foreach (var id in candidates)
            if (available.Remove(id))
                _waiting.Add(id);

        var count = Math.Min(capacity - active.Count, _waiting.Count);
        var next = _waiting.GetRange(0, count);
        _waiting.RemoveRange(0, count);
        return next;
    }
}
