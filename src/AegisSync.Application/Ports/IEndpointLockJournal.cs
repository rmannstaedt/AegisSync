namespace AegisSync.Application;

// Keep endpoint-local deadlines across restart. Only the signed request can authorize a path.
public interface IEndpointLockJournal
{
    Task<SingleTransferAttempts?> ReadAttemptsAsync(string path, CancellationToken ct);
    Task SaveAttemptsAsync(string path, SingleTransferAttempts attempts, CancellationToken ct);
    Task<EndpointFileLock[]> ReadLocksAsync(string path, CancellationToken ct);
    Task SaveLocksAsync(string path, EndpointFileLock[] locks, CancellationToken ct);
}

public sealed record SingleTransferAttempts(string Operation, string? Signature, int Count, string Message);

public sealed record EndpointFileLock(string RelativePath, DateTimeOffset Since, string Detail)
{
    public TransferRecordWait? RecordWait { get; init; }
}
