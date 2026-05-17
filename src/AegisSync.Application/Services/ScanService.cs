namespace AegisSync.Application;

public sealed class ScanService
{
    private readonly IFileSystemReader _reader;
    private readonly IManifestWriter _writer;
    private readonly IClock _clock;

    public ScanService(IFileSystemReader reader, IManifestWriter writer, IClock clock)
    {
        _reader = reader;
        _writer = writer;
        _clock = clock;
    }

    public async Task ScanAsync(ScanRequest request, CancellationToken cancellationToken = default)
    {
        var runId = string.IsNullOrWhiteSpace(request.RunId)
            ? Guid.NewGuid().ToString("N")
            : request.RunId;

        var header = new ManifestHeader
        {
            RunId = runId,
            FolderPairId = request.FolderPairId,
            RootPath = request.RootPath,
            ScannedAt = _clock.UtcNow
        };

        var fileCount = 0;

        await using var session = _writer.Open(request.OutputPath);
        await session.WriteHeaderAsync(header, cancellationToken);

        await foreach (var entry in _reader.EnumerateAsync(request.RootPath, cancellationToken))
        {
            await session.WriteFileEntryAsync(new ManifestFileEntry
            {
                RelativePath = entry.RelativePath,
                SizeBytes = entry.SizeBytes,
                LastModifiedUtc = entry.LastModifiedUtc
            }, cancellationToken);
            fileCount++;
        }

        await session.WriteFooterAsync(new ManifestFooter
        {
            TotalFiles = fileCount,
            CompletedAt = _clock.UtcNow
        }, cancellationToken);
    }
}
