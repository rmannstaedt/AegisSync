namespace AegisSync.Application;

// Keep endpoint-local deadlines across restart. Only the signed request can authorize a path.
public interface IEndpointLockJournal
{
    /// <summary>Bind the journal to the signed revision. Reject damage before accessing any payload.</summary>
    IScanLockJournal OpenScanLocks(string path, string? revision);
    Task<SingleTransferAttempts?> ReadAttemptsAsync(string path, CancellationToken ct);
    Task SaveAttemptsAsync(string path, SingleTransferAttempts attempts, CancellationToken ct);
    /// <summary>Read the original wait times. After expiry consult evidence only, never reopen the locked path.</summary>
    Task<EndpointFileLock[]> ReadLocksAsync(string path, CancellationToken ct);
    Task SaveLocksAsync(string path, EndpointFileLock[] locks, CancellationToken ct);
}

// One session belongs to one signed scan. Append only transitions, never retry polls.
public interface IScanLockJournal
{
    Task<EndpointFileLock[]> ReadAsync(CancellationToken ct);
    /// <summary>Return only after the new wait or release can be recovered after restart.</summary>
    Task AppendAsync(ScanLockChange change, CancellationToken ct);
}

// A null start removes the wait for this relative path.
public sealed record ScanLockChange(string RelativePath, DateTimeOffset? Since = null, string? Detail = null);

// Binds the pre-intent attempt budget to the original operation and signature.
public sealed record SingleTransferAttempts(string Operation, string? Signature, int Count, string Message);

// Preserves the first payload wait and any earlier deadline for its internal evidence.
public sealed record EndpointFileLock(string RelativePath, DateTimeOffset Since, string Detail)
{
    public TransferRecordWait? RecordWait { get; init; }
}
