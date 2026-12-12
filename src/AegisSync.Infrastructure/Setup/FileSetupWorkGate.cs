namespace AegisSync.Infrastructure;

// Uses a work lock and durable revision to serialize setup cleanup with admission.
public sealed class FileSetupWorkGate(string submitFolder) : ISetupWorkGate
{
    internal const string StateDirectoryName = ".aegissync-maintenance";

    internal static string StateDirectory(string submitFolder) => Path.Combine(submitFolder, StateDirectoryName);

    public Task<IAsyncDisposable> EnterAsync(CancellationToken cancellationToken = default) =>
        OpenAsync(submitFolder, "work.lock", TimeSpan.FromMilliseconds(50), cancellationToken);

    private string RevisionPath => Path.Combine(StateDirectory(submitFolder), "setup-revision");

    public async Task<Guid> ReadRevisionAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(RevisionPath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 4096, useAsync: true);
            using var reader = new StreamReader(stream);
            return Guid.Parse(await reader.ReadToEndAsync(cancellationToken));
        }
        catch (FileNotFoundException) { return Guid.Empty; }
        catch (DirectoryNotFoundException) { return Guid.Empty; }
    }

    public async Task AdvanceRevisionAsync(CancellationToken cancellationToken)
    {
        var target = RevisionPath;
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, Guid.NewGuid().ToString("N"), cancellationToken);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static Task<IAsyncDisposable> OpenAsync(
        string submitFolder, string lockName, TimeSpan retryDelay, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
            submitFolder, SetupDataResetTargetKind.SubmitQueue, "Orchestrator submit queue.", DateTimeOffset.UtcNow);
        var directory = StateDirectory(submitFolder);
        Directory.CreateDirectory(directory);
        return ExclusiveFileLease.EnterAsync(Path.Combine(directory, lockName), retryDelay, cancellationToken);
    }
}
