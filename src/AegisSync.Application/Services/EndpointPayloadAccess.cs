namespace AegisSync.Application;

// Only repeatable, pre-publication payload I/O is eligible for the row attempt budget.
// Intent reads, rename, recovery and publication deliberately stay outside this boundary.
internal sealed class EndpointPayloadAccess(IFileSystem files, IHashCalculator hashes)
{
    internal FileMetadataSnapshot? Metadata(string path) => Inspect(path, () => files.TryGetMetadata(path));
    internal FileObjectIdentity? Identity(string path) => Inspect(path, () => files.TryGetFileIdentity(path));

    internal void EnsureDirectory(string path) =>
        Inspect(path, () => { files.EnsureEndpointPayloadDirectory(path); return true; });

    internal Task<CopyOutcome> StageAsync(string source, string stage, bool hash,
        CancellationToken ct, IProgress<CopyProgress> progress) =>
        TransferAsync(source, () => hash ? files.CopyWithHashAsync(source, stage, ct, progress)
            : files.CopyAsync(source, stage, ct, progress), ct);

    internal Task<HashOutcome> VerifyAsync(string stage, CancellationToken ct, IProgress<HashProgress> progress) =>
        TransferAsync(stage, () => hashes.ComputeAsync(stage, ct, progress), ct);

    internal Task<HashOutcome> VerifyDestinationAsync(string path, CancellationToken ct) =>
        TransferAsync(path, () => hashes.ComputeVerifiedPathAsync(path, ct), ct);

    internal T Inspect<T>(string path, Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (IsAccessError(ex)) { throw Classify(path, ex); }
    }

    private async Task<T> TransferAsync<T>(string path, Func<Task<T>> transfer, CancellationToken ct)
    {
        try
        {
            var result = await transfer();
            ct.ThrowIfCancellationRequested();
            if (result is HashOutcome { Status: FileStatus.Error } or CopyOutcome { Status: FileStatus.Error })
                throw new IOException("The payload stream reported an access failure.");
            return result;
        }
        catch (Exception ex) when (IsAccessError(ex))
        {
            ct.ThrowIfCancellationRequested();
            throw Classify(path, ex);
        }
    }

    private static bool IsAccessError(Exception error) =>
        error is IOException or UnauthorizedAccessException && error is not (FileBusyException or FileStorageUnavailableException);

    private Exception Classify(string path, Exception error) =>
        (files as IFileLockInspector)?.IsFileLocked(error) == true ||
        (hashes as IFileLockInspector)?.IsFileLocked(error) == true
            ? new FileBusyException(path, error) : new PayloadAttemptFailure(path, error);
}

// This signal may be converted into a failed row only before an irreversible operation.
internal sealed class PayloadAttemptFailure(string path, Exception cause)
    : IOException($"Payload access failed at '{path}'. {cause.Message}", cause);
