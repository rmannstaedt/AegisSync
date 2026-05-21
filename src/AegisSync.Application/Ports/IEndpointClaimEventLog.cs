namespace AegisSync.Application;

// Per-claim endpoint event log. One log per ready-marker; the log file lives next to its
// marker and moves with it through incoming/ → working/ → completed/ | failed/ | abandoned/.
// Schema is JSONL, append-only.
public interface IEndpointClaimEventLog
{
    Task AppendAsync(string logFilePath, EndpointClaimEvent ev, CancellationToken cancellationToken = default);

    IAsyncEnumerable<EndpointClaimEvent> ReadAllAsync(
        string logFilePath,
        CancellationToken cancellationToken = default);

    bool Exists(string logFilePath);
}
