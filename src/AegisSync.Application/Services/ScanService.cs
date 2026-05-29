namespace AegisSync.Application;

public sealed class ScanService
{
    private readonly IFileSystemReader _reader;
    private readonly IHashCalculator _hashCalculator;
    private readonly IManifestWriter _writer;
    private readonly IClock _clock;

    public ScanService(
        IFileSystemReader reader,
        IHashCalculator hashCalculator,
        IManifestWriter writer,
        IClock clock)
    {
        _reader = reader;
        _hashCalculator = hashCalculator;
        _writer = writer;
        _clock = clock;
    }

    public async Task<ScanSummary> ScanAsync(
        ScanRequest request,
        CancellationToken cancellationToken = default,
        IProgress<ScanProgress>? progress = null)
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
        var errorCount = 0;
        var totalBytes = 0L;

        await using var session = _writer.Open(request.OutputPath);
        await session.WriteHeaderAsync(header, cancellationToken);

        await foreach (var entry in _reader.EnumerateAsync(request.RootPath, cancellationToken))
        {
            if (entry.IsError)
            {
                await session.WriteErrorEntryAsync(new ManifestErrorEntry
                {
                    RelativePath = entry.RelativePath,
                    Error = entry.Error!
                }, cancellationToken);
                errorCount++;
                progress?.Report(new ScanProgress(fileCount, errorCount, totalBytes, entry.RelativePath.Value));
                continue;
            }

            string? hash = null;
            string? algorithm = null;
            var status = FileStatus.Ok;

            if (request.ComputeHash)
            {
                try
                {
                    var outcome = await _hashCalculator.ComputeAsync(entry.AbsolutePath, cancellationToken);
                    hash = outcome.Hash;
                    algorithm = outcome.AlgorithmName;
                    status = outcome.Status;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    await session.WriteErrorEntryAsync(new ManifestErrorEntry
                    {
                        RelativePath = entry.RelativePath,
                        Error = ex.Message
                    }, cancellationToken);
                    errorCount++;
                    totalBytes += entry.SizeBytes;
                    progress?.Report(new ScanProgress(fileCount, errorCount, totalBytes, entry.RelativePath.Value));
                    continue;
                }
            }

            await session.WriteFileEntryAsync(new ManifestFileEntry
            {
                RelativePath = entry.RelativePath,
                SizeBytes = entry.SizeBytes,
                LastModifiedUtc = entry.LastModifiedUtc,
                Checksum = hash,
                ChecksumAlgorithm = algorithm,
                Status = status
            }, cancellationToken);
            fileCount++;
            totalBytes += entry.SizeBytes;
            progress?.Report(new ScanProgress(fileCount, errorCount, totalBytes, entry.RelativePath.Value));
        }

        await session.WriteFooterAsync(new ManifestFooter
        {
            TotalFiles = fileCount,
            TotalErrors = errorCount,
            CompletedAt = _clock.UtcNow
        }, cancellationToken);

        return new ScanSummary(fileCount, errorCount, totalBytes);
    }
}
