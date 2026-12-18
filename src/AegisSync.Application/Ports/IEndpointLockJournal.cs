namespace AegisSync.Application;

// Keep endpoint-local deadlines across restart. Only the signed request can authorize a path.
public interface IEndpointLockJournal
{
    IScanLockJournal OpenScanLocks(string path, string? revision);
    Task<SingleTransferAttempts?> ReadAttemptsAsync(string path, CancellationToken ct);
    Task SaveAttemptsAsync(string path, SingleTransferAttempts attempts, CancellationToken ct);
    Task<EndpointFileLock[]> ReadLocksAsync(string path, CancellationToken ct);
    Task SaveLocksAsync(string path, EndpointFileLock[] locks, CancellationToken ct);
}

// One session belongs to one signed scan. Append only transitions, never retry polls.
public interface IScanLockJournal
{
    Task<EndpointFileLock[]> ReadAsync(CancellationToken ct);
    Task AppendAsync(ScanLockChange change, CancellationToken ct);
}

public sealed record ScanLockChange(string RelativePath, DateTimeOffset? Since = null, string? Detail = null);

public sealed record SingleTransferAttempts(string Operation, string? Signature, int Count, string Message);

public sealed record EndpointFileLock(string RelativePath, DateTimeOffset Since, string Detail)
{
    public TransferRecordWait? RecordWait { get; init; }
}
