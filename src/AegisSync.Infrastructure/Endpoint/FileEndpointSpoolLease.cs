namespace AegisSync.Infrastructure;

// Serializes recovery and execution for a spool, even when two hosts reach it through different paths.
public static class FileEndpointSpoolLease
{
    public static Task<IAsyncDisposable> EnterAsync(string spoolRoot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = FileSetupWorkGate.StateDirectory(spoolRoot);
        Directory.CreateDirectory(state);
        return ExclusiveFileLease.EnterAsync(Path.Combine(state, "endpoint-worker.lock"),
            TimeSpan.FromMilliseconds(100), cancellationToken);
    }
}
