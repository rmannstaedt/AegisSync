namespace AegisSync.Application;

// Streams metadata and optional hashes into a manifest with explicit error records.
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

    public Task<ScanSummary> EstimateWorkAsync(
        string rootPath,
        CancellationToken cancellationToken = default) =>
        EstimateWorkAsync(rootPath, null, cancellationToken);

    private async Task<ScanSummary> EstimateWorkAsync(
        string rootPath,
        HashSet<string>? paths,
        CancellationToken cancellationToken)
    {
        var fileCount = 0;
        var errorCount = 0;
        var totalBytes = 0L;

        await foreach (var entry in _reader.EnumerateAsync(rootPath, cancellationToken))
        {
            if (entry.IsError)
            {
                errorCount++;
                continue;
            }

            if (paths is null || paths.Contains(entry.RelativePath.Value))
            {
                fileCount++;
                totalBytes += entry.SizeBytes;
            }
        }

        return new ScanSummary(fileCount, errorCount, totalBytes);
    }

    public Task<ScanSummary> ScanAsync(
        ScanRequest request,
        CancellationToken cancellationToken = default,
        IProgress<ScanProgress>? progress = null) =>
        ScanAsync(request, cancellationToken, progress, estimateHashWork: true);

    internal Task<ScanSummary> ScanForPreparationAsync(ScanRequest request, CancellationToken ct, IProgress<ScanProgress> progress) =>
        ScanAsync(request, ct, progress, estimateHashWork: false);

    private async Task<ScanSummary> ScanAsync(
        ScanRequest request,
        CancellationToken cancellationToken,
        IProgress<ScanProgress>? progress,
        bool estimateHashWork)
    {
        var runId = string.IsNullOrWhiteSpace(request.RunId)
            ? Guid.NewGuid().ToString("N")
            : request.RunId;

        var header = new ManifestHeader
        {
            RunId = runId,
            FolderPairId = request.FolderPairId,
            RootPath = request.RootPath,
            ObservedRoot = request.ObservedRoot,
            RootObservationOnly = request.RootObservationOnly,
            ScannedAt = _clock.UtcNow
        };

        var fileCount = 0;
        var errorCount = 0;
        var totalBytes = 0L;
        var filesHashed = 0;
        var bytesHashed = 0L;
        var progressState = new ScanProgressState(progress);
        var directoryCount = 0;
        Task<ScanSummary>? estimateTask = null;
        var hashRelativePaths = request.HashRelativePaths is null
            ? null
            : new HashSet<string>(request.HashRelativePaths, StringComparer.OrdinalIgnoreCase);
        var isHashScan = request.ComputeHash || hashRelativePaths is { Count: > 0 };
        // A second traversal could visit an expired path before journal replay, or
        // outlive a failed scan. Journalled scans count selected metadata in the same pass.
        var selectedFiles = 0;
        var selectedBytes = 0L;
        if (request.LockJournal is null && estimateHashWork && isHashScan && progress is not null)
        {
            estimateTask = EstimateWorkAsync(request.RootPath, request.ComputeHash ? null : hashRelativePaths, cancellationToken);
            _ = estimateTask.ContinueWith(
                task =>
                {
                    if (task.Status == TaskStatus.RanToCompletion)
                        progressState.ReportEstimate(task.Result.FileCount, task.Result.TotalBytes);
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        await using var session = _writer.Open(request.OutputPath);
        await session.WriteHeaderAsync(header, cancellationToken);

        var inventory = request.IncludeDirectories
            ? _reader.EnumerateTreeAsync(request.RootPath, cancellationToken)
            : _reader.EnumerateAsync(request.RootPath, cancellationToken);
        var waits = new ScanFileWaits(request, _clock, _hashCalculator, _reader, progressState.ReportWait);
        await foreach (var entry in waits.ReadAsync(inventory, cancellationToken))
        {
            if (entry.IsError)
            {
                await session.WriteErrorEntryAsync(new ManifestErrorEntry
                {
                    RelativePath = entry.RelativePath,
                    Error = entry.Error!
                }, cancellationToken);
                errorCount++;
                ReportEntry(entry.RelativePath.Value);
                continue;
            }

            if (entry.IsDirectory)
            {
                await session.WriteDirectoryEntryAsync(entry.RelativePath, cancellationToken);
                directoryCount++;
                continue;
            }

            string? hash = null;
            string? algorithm = null;
            var status = FileStatus.Ok;

            if (request.ComputeHash || hashRelativePaths?.Contains(entry.RelativePath.Value) == true)
            {
                selectedFiles++;
                selectedBytes += entry.SizeBytes;
                var currentBytes = 0L;
                try
                {
                    var hashProgress = progress is null
                        ? null
                        : new ActionProgress<HashProgress>(p =>
                        {
                            currentBytes = Math.Max(currentBytes, p.BytesHashed);
                            progressState.ReportActual(
                                filesHashed,
                                errorCount,
                                bytesHashed + currentBytes,
                                entry.RelativePath.Value,
                                currentBytes,
                                p.TotalBytes ?? entry.SizeBytes);
                        });

                    var outcome = request.ObservedRoot is null
                        ? await _hashCalculator.ComputeAsync(entry.AbsolutePath, cancellationToken, hashProgress)
                        : await _hashCalculator.ComputeVerifiedPathAsync(entry.AbsolutePath, cancellationToken, hashProgress);
                    hash = outcome.Hash;
                    algorithm = outcome.AlgorithmName;
                    status = outcome.Status;
                    if (request.ObservedRoot is not null &&
                        outcome.ObservedMetadata != new FileMetadataSnapshot(entry.SizeBytes, entry.LastModifiedUtc))
                    {
                        hash = null;
                        status = FileStatus.Unstable;
                    }
                    if (status == FileStatus.Ok && !string.IsNullOrEmpty(hash))
                    {
                        filesHashed++;
                        currentBytes = Math.Max(currentBytes, outcome.ObservedMetadata?.SizeBytes ?? entry.SizeBytes);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (waits.IsLocked(ex))
                {
                    selectedFiles--;
                    selectedBytes -= entry.SizeBytes;
                    await waits.ParkAsync(entry, ex, cancellationToken);
                    continue;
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
                    bytesHashed += currentBytes;
                    ReportEntry(entry.RelativePath.Value);
                    continue;
                }
                bytesHashed += currentBytes;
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
            ReportEntry(entry.RelativePath.Value);
        }

        await session.WriteFooterAsync(new ManifestFooter
        {
            TotalFiles = fileCount,
            TotalErrors = errorCount,
            TotalDirectories = request.IncludeDirectories ? directoryCount : null,
            CompletedAt = _clock.UtcNow
        }, cancellationToken);
        if (estimateTask is not null)
        {
            var estimate = await estimateTask;
            progressState.ReportEstimate(estimate.FileCount, estimate.TotalBytes);
        }

        if (!isHashScan)
            progressState.ReportEstimate(fileCount, totalBytes);
        else if (estimateHashWork && request.LockJournal is not null)
            progressState.ReportEstimate(selectedFiles, selectedBytes);

        return new ScanSummary(fileCount, errorCount, totalBytes);

        void ReportEntry(string path) => progressState.ReportActual(
            isHashScan ? filesHashed : fileCount, errorCount, isHashScan ? bytesHashed : totalBytes, path);
    }

    internal async Task<ScanSummary> ScanSelectedProofsAsync(
        ScanRequest request, CancellationToken ct, IProgress<ScanProgress>? progress)
    {
        await using var session = _writer.Open(request.OutputPath);
        await session.WriteHeaderAsync(new ManifestHeader
        {
            RunId = request.RunId!,
            FolderPairId = request.FolderPairId,
            RootPath = request.RootPath,
            ObservedRoot = request.ObservedRoot,
            ScannedAt = _clock.UtcNow
        }, ct);

        var files = 0;
        var bytes = 0L;
        var state = new ScanProgressState(progress);
        var waits = new ScanFileWaits(request, _clock, _hashCalculator, _reader, state.ReportWait);
        await foreach (var entry in waits.ReadAsync(SelectedEntriesAsync(request), ct))
        {
            var path = entry.RelativePath;
            HashOutcome hash;
            try
            {
                hash = await _hashCalculator.ComputeVerifiedPathAsync(entry.AbsolutePath, ct);
            }
            catch (Exception ex) when (waits.IsLocked(ex))
            {
                await waits.ParkAsync(entry, ex, ct);
                continue;
            }
            if (hash.Status != FileStatus.Ok || hash.ObservedMetadata is not { } metadata ||
                !MirrorActions.IsSha256(hash.Hash, hash.AlgorithmName))
                throw new InvalidDataException($"The endpoint could not prove a stable file at '{path}'.");

            await session.WriteFileEntryAsync(new ManifestFileEntry
            {
                RelativePath = path,
                SizeBytes = metadata.SizeBytes,
                LastModifiedUtc = metadata.LastModifiedUtc,
                Checksum = hash.Hash,
                ChecksumAlgorithm = hash.AlgorithmName,
                Status = FileStatus.Ok
            }, ct);
            files++;
            bytes += metadata.SizeBytes;
            state.ReportActual(files, 0, bytes, path.Value);
        }

        await session.WriteFooterAsync(new ManifestFooter
        {
            TotalFiles = files,
            TotalErrors = 0,
            CompletedAt = _clock.UtcNow
        }, ct);
        return new ScanSummary(files, 0, bytes);
    }

    private static async IAsyncEnumerable<FileSystemEntry> SelectedEntriesAsync(ScanRequest request)
    {
        await Task.CompletedTask;
        foreach (var value in request.HashRelativePaths!)
        {
            var path = RelativeFilePath.Parse(value);
            if (path.Value.Split('/').Any(segment => !EndpointJobLayout.IsSafeSegment(segment)))
                throw new InvalidDataException($"Invalid Review proof path '{path}'.");
            yield return new FileSystemEntry(path, Path.Combine(request.RootPath, path.Value), 0, default);
        }
    }

    public async Task<ScanSummary> WriteEmptyManifestAsync(
        ScanRequest request,
        CancellationToken cancellationToken = default)
    {
        var runId = string.IsNullOrWhiteSpace(request.RunId)
            ? Guid.NewGuid().ToString("N")
            : request.RunId;

        await using var session = _writer.Open(request.OutputPath);
        await session.WriteHeaderAsync(new ManifestHeader
        {
            RunId = runId,
            FolderPairId = request.FolderPairId,
            RootPath = request.RootPath,
            ObservedRoot = request.ObservedRoot,
            RootObservationOnly = request.RootObservationOnly,
            ScannedAt = _clock.UtcNow
        }, cancellationToken);
        await session.WriteFooterAsync(new ManifestFooter
        {
            TotalFiles = 0,
            TotalErrors = 0,
            TotalDirectories = request.IncludeDirectories ? 0 : null,
            CompletedAt = _clock.UtcNow
        }, cancellationToken);

        return new ScanSummary(FileCount: 0, ErrorCount: 0, TotalBytes: 0);
    }

    // Invokes the workflow's progress callback inline so observations stay ordered with the work.
    private sealed class ActionProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    // Tracks scan progress between workflow transitions.
    private sealed class ScanProgressState(IProgress<ScanProgress>? progress)
    {
        private readonly object _gate = new();
        private int _filesProcessed;
        private int _errorCount;
        private long _bytesProcessed;
        private string? _currentPath;
        private long _currentItemBytesProcessed;
        private long? _currentItemTotalBytes;
        private long? _totalBytesExpected;
        private int? _totalFilesExpected;

        public void ReportActual(
            int filesProcessed,
            int errorCount,
            long bytesProcessed,
            string? currentPath,
            long currentItemBytesProcessed = 0,
            long? currentItemTotalBytes = null)
        {
            if (progress is null)
                return;

            lock (_gate)
            {
                _filesProcessed = filesProcessed;
                _errorCount = errorCount;
                _bytesProcessed = bytesProcessed;
                _currentPath = currentPath;
                _currentItemBytesProcessed = currentItemBytesProcessed;
                _currentItemTotalBytes = currentItemTotalBytes;
                progress.Report(BuildSnapshot());
            }
        }

        private string? _fileWait;

        public void ReportWait(string path, string? message)
        {
            lock (_gate)
            {
                _fileWait = message;
                if (message is not null)
                    progress?.Report(BuildSnapshot() with
                    {
                        CurrentPath = path, Stage = message, CurrentItemBytesProcessed = 0, CurrentItemTotalBytes = null
                    });
                else
                    progress?.Report(BuildSnapshot());
            }
        }

        public void ReportEstimate(int totalFilesExpected, long totalBytesExpected)
        {
            if (progress is null)
                return;

            lock (_gate)
            {
                _totalFilesExpected = totalFilesExpected;
                _totalBytesExpected = totalBytesExpected;
                progress.Report(BuildSnapshot());
            }
        }

        private ScanProgress BuildSnapshot() =>
            new(
                _filesProcessed,
                _errorCount,
                _bytesProcessed,
                _currentPath,
                _currentItemBytesProcessed,
                _currentItemTotalBytes,
                _totalBytesExpected,
                _totalFilesExpected,
                "Scanning...") { FileWait = _fileWait };
    }
}
