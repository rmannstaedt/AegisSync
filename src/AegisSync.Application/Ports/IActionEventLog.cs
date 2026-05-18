namespace AegisSync.Application;

// Append-only per-job event log. SR-JOB-002.
public interface IActionEventLog
{
    Task AppendAsync(ActionEvent ev, CancellationToken cancellationToken = default);
    IAsyncEnumerable<ActionEvent> ReadAllAsync(CancellationToken cancellationToken = default);
}
