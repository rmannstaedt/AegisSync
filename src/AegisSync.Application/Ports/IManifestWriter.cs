namespace AegisSync.Application;

public interface IManifestWriter
{
    IManifestWriteSession Open(string outputPath);
}

public interface IManifestWriteSession : IAsyncDisposable
{
    Task WriteHeaderAsync(ManifestHeader header, CancellationToken cancellationToken = default);
    Task WriteFileEntryAsync(ManifestFileEntry entry, CancellationToken cancellationToken = default);
    Task WriteErrorEntryAsync(ManifestErrorEntry entry, CancellationToken cancellationToken = default);
    Task WriteFooterAsync(ManifestFooter footer, CancellationToken cancellationToken = default);
}
