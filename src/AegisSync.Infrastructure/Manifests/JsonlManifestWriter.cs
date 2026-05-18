namespace AegisSync.Infrastructure;

public sealed class JsonlManifestWriter : IManifestWriter
{
    public IManifestWriteSession Open(string outputPath)
    {
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var stream = new FileStream(
            outputPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            useAsync: true);

        return new JsonlWriteSession(new StreamWriter(stream, Encodings.Utf8NoBom, leaveOpen: false));
    }
}

internal sealed class JsonlWriteSession : IManifestWriteSession
{
    private readonly StreamWriter _writer;

    internal JsonlWriteSession(StreamWriter writer) => _writer = writer;

    public async Task WriteHeaderAsync(ManifestHeader header, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(new
        {
            type = "header",
            schemaVersion = header.SchemaVersion,
            runId = header.RunId,
            folderPairId = header.FolderPairId,
            rootPath = header.RootPath,
            scannedAt = header.ScannedAt
        });
        await _writer.WriteLineAsync(json.AsMemory(), cancellationToken);
        await _writer.FlushAsync(cancellationToken);
    }

    public async Task WriteFileEntryAsync(ManifestFileEntry entry, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(new
        {
            type = "file",
            relativePath = entry.RelativePath.Value,
            sizeBytes = entry.SizeBytes,
            lastModifiedUtc = entry.LastModifiedUtc,
            checksum = entry.Checksum,
            checksumAlgorithm = entry.ChecksumAlgorithm,
            status = entry.Status.ToString()
        });
        await _writer.WriteLineAsync(json.AsMemory(), cancellationToken);
        await _writer.FlushAsync(cancellationToken);
    }

    public async Task WriteErrorEntryAsync(ManifestErrorEntry entry, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(new
        {
            type = "error",
            relativePath = entry.RelativePath.Value,
            error = entry.Error
        });
        await _writer.WriteLineAsync(json.AsMemory(), cancellationToken);
        await _writer.FlushAsync(cancellationToken);
    }

    public async Task WriteFooterAsync(ManifestFooter footer, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(new
        {
            type = "footer",
            totalFiles = footer.TotalFiles,
            totalErrors = footer.TotalErrors,
            completedAt = footer.CompletedAt
        });
        await _writer.WriteLineAsync(json.AsMemory(), cancellationToken);
        await _writer.FlushAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _writer.FlushAsync();
        await _writer.DisposeAsync();
    }
}
