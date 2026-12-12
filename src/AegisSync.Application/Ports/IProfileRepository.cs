namespace AegisSync.Application;

// Reads and writes saved job definitions while preserving folder-pair identities.
public interface IProfileRepository
{
    Task<SyncProfile> ReadAsync(string sourcePath, CancellationToken cancellationToken = default);
    Task WriteAsync(SyncProfile profile, string outputPath, CancellationToken cancellationToken = default);
}
