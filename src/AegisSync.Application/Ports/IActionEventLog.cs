namespace AegisSync.Application;

// Append-only per-job event log. SR-JOB-002.
public interface IActionEventLog
{
    Task AppendAsync(ActionEvent ev, CancellationToken cancellationToken = default);
    IAsyncEnumerable<ActionEvent> ReadAllAsync(CancellationToken cancellationToken = default);
    Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    void InvalidateProgressCheckpoint() { }

    async Task<ActionEventPage> ReadPageAsync(long position, int limit, CancellationToken cancellationToken = default)
    {
        var index = 0L;
        var events = new List<ActionEvent>();
        await foreach (var ev in ReadAllAsync(cancellationToken))
        {
            if (index++ < position)
                continue;
            if (events.Count == limit)
                return new(events, position + events.Count, HasMore: true);
            events.Add(ev);
        }
        return new(events, position + events.Count, HasMore: false, ResetRequired: index < position);
    }

    async Task<long> AppendWithPositionAsync(ActionEvent ev, CancellationToken cancellationToken = default)
    {
        await AppendAsync(ev, cancellationToken);
        return -1;
    }
}

// Returns a bounded journal slice with the position for the next read.
public sealed record ActionEventPage(
    IReadOnlyList<ActionEvent> Events, long NextPosition, bool HasMore, bool ResetRequired = false);
