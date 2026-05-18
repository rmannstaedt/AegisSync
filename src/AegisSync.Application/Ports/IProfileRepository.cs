namespace AegisSync.Application;

public interface IProfileRepository
{
    Task<SyncProfile> ReadAsync(string sourcePath, CancellationToken cancellationToken = default);
    Task WriteAsync(SyncProfile profile, string outputPath, CancellationToken cancellationToken = default);
}
