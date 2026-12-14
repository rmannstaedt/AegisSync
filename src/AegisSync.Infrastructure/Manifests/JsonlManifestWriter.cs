namespace AegisSync.Infrastructure;

// Creates the stream used to record discovery and write a completion footer.
public sealed class JsonlManifestWriter : IManifestWriter
{
    // Records are visible during discovery. The footer is the producer's completion record.
    public IManifestWriteSession Open(string outputPath)
    {
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var stream = new FileStream(
            outputPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);

        return new JsonlWriteSession(stream, new StreamWriter(stream, Encodings.Utf8NoBom, leaveOpen: false));
    }
}

// Keeps the manifest stream open across the header, file and error records and footer.
internal sealed class JsonlWriteSession : IManifestWriteSession
{
    private readonly FileStream _stream;
    private readonly StreamWriter _writer;

    internal JsonlWriteSession(FileStream stream, StreamWriter writer)
    {
        _stream = stream;
        _writer = writer;
    }

    public async Task WriteHeaderAsync(ManifestHeader header, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(new
        {
            type = "header",
            schemaVersion = header.SchemaVersion,
            runId = header.RunId,
            folderPairId = header.FolderPairId,
            rootPath = header.RootPath,
            observedRoot = header.ObservedRoot,
            rootObservationOnly = header.RootObservationOnly,
            scannedAt = header.ScannedAt
        });
        await _writer.WriteLineAsync(json.AsMemory(), cancellationToken);
        await FlushAsync(cancellationToken);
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
        await FlushAsync(cancellationToken);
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
        await FlushAsync(cancellationToken);
    }

    public async Task WriteDirectoryEntryAsync(RelativeFilePath path, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(new { type = "directory", relativePath = path.Value });
        await _writer.WriteLineAsync(json.AsMemory(), cancellationToken);
        await FlushAsync(cancellationToken);
    }

    public async Task WriteFooterAsync(ManifestFooter footer, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(new
        {
            type = "footer",
            totalFiles = footer.TotalFiles,
            totalErrors = footer.TotalErrors,
            totalDirectories = footer.TotalDirectories,
            completedAt = footer.CompletedAt
        });
        await _writer.WriteLineAsync(json.AsMemory(), cancellationToken);
        await FlushAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _writer.FlushAsync();
        await _stream.FlushAsync();
        await _writer.DisposeAsync();
    }

    private async Task FlushAsync(CancellationToken cancellationToken)
    {
        await _writer.FlushAsync(cancellationToken);
        await _stream.FlushAsync(cancellationToken);
    }
}
