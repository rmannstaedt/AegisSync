namespace AegisSync.Application;

public interface IManifestReader
{
    Task<ManifestDocument> ReadAsync(string sourcePath, CancellationToken cancellationToken = default);
}
