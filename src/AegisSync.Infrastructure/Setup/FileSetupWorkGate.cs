namespace AegisSync.Infrastructure;

public sealed class FileSetupWorkGate(string submitFolder) : ISetupWorkGate
{
    internal const string StateDirectoryName = ".aegissync-maintenance";

    internal static string StateDirectory(string submitFolder) => Path.Combine(submitFolder, StateDirectoryName);

    public Task<IAsyncDisposable> EnterAsync(CancellationToken cancellationToken = default) =>
        OpenAsync(submitFolder, "work.lock", TimeSpan.FromMilliseconds(50), cancellationToken);

    internal static async Task<IAsyncDisposable> OpenAsync(
        string submitFolder, string lockName, TimeSpan retryDelay, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
            submitFolder, SetupDataResetTargetKind.SubmitQueue, "Orchestrator submit queue.", DateTimeOffset.UtcNow);
        var directory = StateDirectory(submitFolder);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, lockName);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
            {
                await Task.Delay(retryDelay, cancellationToken);
            }
        }
    }
}
