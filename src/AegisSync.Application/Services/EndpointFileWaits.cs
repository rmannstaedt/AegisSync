using System.Collections.Concurrent;

namespace AegisSync.Application;

// Observational only. The endpoint's durable row is the sole authority for expiry and resumption.
public sealed class EndpointFileWaits
{
    private readonly ConcurrentDictionary<(string Run, EndpointOperationId Operation), string> _active = new();

    internal void Update(string run, EndpointOperationId operation, string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            _active.TryRemove((run, operation), out _);
        else
            _active[(run, operation)] = message;
    }

    internal void Clear(string run)
    {
        foreach (var key in _active.Keys.Where(key => key.Run == run))
            _active.TryRemove(key, out _);
    }

    internal string? For(JobMetadata metadata)
    {
        if (_active.IsEmpty || JobStatuses.IsTerminal(metadata.Status) || metadata.PendingCompletion is not null)
            return null;
        return Combine(_active.Where(entry => entry.Key.Run == metadata.RunId).Select(entry => entry.Value));
    }

    public static string? Combine(IEnumerable<string?> messages)
    {
        var visible = messages.Where(text => !string.IsNullOrWhiteSpace(text)).Distinct().Take(8).ToArray();
        return visible.Length == 0 ? null : string.Join(Environment.NewLine, visible);
    }
}
