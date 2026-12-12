namespace AegisSync.Application;

// Reads the manifest document consumed by planning after file discovery.
public interface IManifestReader
{
    Task<ManifestDocument> ReadAsync(string sourcePath, CancellationToken cancellationToken = default);
}
