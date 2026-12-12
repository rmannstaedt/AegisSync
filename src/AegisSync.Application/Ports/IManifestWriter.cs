namespace AegisSync.Application;

// Opens a streaming manifest session for one source root.
public interface IManifestWriter
{
    IManifestWriteSession Open(string outputPath);
}

// Writes one manifest in discovery order and records completion with a footer.
public interface IManifestWriteSession : IAsyncDisposable
{
    Task WriteHeaderAsync(ManifestHeader header, CancellationToken cancellationToken = default);
    Task WriteFileEntryAsync(ManifestFileEntry entry, CancellationToken cancellationToken = default);
    Task WriteErrorEntryAsync(ManifestErrorEntry entry, CancellationToken cancellationToken = default);
    Task WriteFooterAsync(ManifestFooter footer, CancellationToken cancellationToken = default);
}
