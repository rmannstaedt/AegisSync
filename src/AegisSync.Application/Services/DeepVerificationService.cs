namespace AegisSync.Application;

// Compares local trees and hashes decision-relevant counterparts while preserving scan and read errors.
public sealed class DeepVerificationService
{
    private readonly IFileSystemReader _reader;
    private readonly IHashCalculator _hashCalculator;
    private readonly IClock _clock;

    public DeepVerificationService(
        IFileSystemReader reader,
        IHashCalculator hashCalculator,
        IClock clock)
    {
        _reader = reader;
        _hashCalculator = hashCalculator;
        _clock = clock;
    }

    public async Task<DeepVerificationReport> VerifyAsync(
        SyncProfile profile,
        string? runId = null,
        CancellationToken cancellationToken = default,
        IProgress<DeepVerificationProgress>? progress = null)
    {
        var pairs = new List<DeepVerificationPairReport>();
        var effectiveRunId = string.IsNullOrWhiteSpace(runId)
            ? Guid.NewGuid().ToString("N")
            : runId;

        foreach (var pair in profile.FolderPairs.Where(p => p.IsEnabled))
        {
            cancellationToken.ThrowIfCancellationRequested();
            pairs.Add(await VerifyPairAsync(pair, cancellationToken, progress));
        }

        return new DeepVerificationReport
        {
            RunId = effectiveRunId,
            GeneratedAt = _clock.UtcNow,
            ProfileId = string.IsNullOrWhiteSpace(profile.Id) ? null : profile.Id,
            ProfileName = string.IsNullOrWhiteSpace(profile.Name) ? null : profile.Name,
            Summary = DeepVerificationReportBuilder.BuildSummary(pairs),
            Pairs = pairs
        };
    }

    private async Task<DeepVerificationPairReport> VerifyPairAsync(
        FolderPair pair,
        CancellationToken cancellationToken,
        IProgress<DeepVerificationProgress>? progress)
    {
        var leftMetadata = await ScanSideAsync(pair.Id, pair.LeftPath, DeepVerificationSide.Left, null, cancellationToken, progress);
        var rightMetadata = await ScanSideAsync(pair.Id, pair.RightPath, DeepVerificationSide.Right, null, cancellationToken, progress);
        var hashRelativePaths = SelectEqualSizeCounterpartPaths(leftMetadata, rightMetadata);
        var left = hashRelativePaths.Count == 0
            ? leftMetadata
            : await ScanSideAsync(pair.Id, pair.LeftPath, DeepVerificationSide.Left, hashRelativePaths, cancellationToken, progress);
        var right = hashRelativePaths.Count == 0
            ? rightMetadata
            : await ScanSideAsync(pair.Id, pair.RightPath, DeepVerificationSide.Right, hashRelativePaths, cancellationToken, progress);

        return DeepVerificationReportBuilder.BuildPair(pair, left.Files, right.Files, left.Errors.Concat(right.Errors));
    }

    private async Task<SideScan> ScanSideAsync(
        string pairId,
        string rootPath,
        DeepVerificationSide side,
        IReadOnlySet<RelativeFilePath>? hashRelativePaths,
        CancellationToken cancellationToken,
        IProgress<DeepVerificationProgress>? progress)
    {
        var files = new Dictionary<RelativeFilePath, ManifestFileEntry>();
        var errors = new List<DeepVerificationEntry>();
        var processed = 0;
        var errorCount = 0;
        var bytes = 0L;

        await foreach (var entry in _reader.EnumerateAsync(rootPath, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (entry.IsError)
            {
                errors.Add(DeepVerificationReportBuilder.ErrorEntry(entry.RelativePath, side, entry.Error));
                errorCount++;
                progress?.Report(new DeepVerificationProgress(
                    pairId, side, processed, errorCount, bytes, entry.RelativePath.Value));
                continue;
            }

            var shouldHash = hashRelativePaths?.Contains(entry.RelativePath) == true;
            if (shouldHash)
            {
                try
                {
                    var outcome = await _hashCalculator.ComputeAsync(entry.AbsolutePath, cancellationToken);
                    files[entry.RelativePath] = new ManifestFileEntry
                    {
                        RelativePath = entry.RelativePath,
                        SizeBytes = entry.SizeBytes,
                        LastModifiedUtc = entry.LastModifiedUtc,
                        ChecksumAlgorithm = outcome.AlgorithmName,
                        Checksum = outcome.Hash,
                        Status = outcome.Status
                    };
                    processed++;
                    bytes += entry.SizeBytes;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add(DeepVerificationReportBuilder.ErrorEntry(entry.RelativePath, side, ex.Message));
                    errorCount++;
                    bytes += entry.SizeBytes;
                }
            }
            else
            {
                files[entry.RelativePath] = new ManifestFileEntry
                {
                    RelativePath = entry.RelativePath,
                    SizeBytes = entry.SizeBytes,
                    LastModifiedUtc = entry.LastModifiedUtc,
                    Status = FileStatus.Ok
                };
                processed++;
                bytes += entry.SizeBytes;
            }

            progress?.Report(new DeepVerificationProgress(
                pairId, side, processed, errorCount, bytes, entry.RelativePath.Value));
        }

        return new SideScan(files, errors);
    }

    private static IReadOnlySet<RelativeFilePath> SelectEqualSizeCounterpartPaths(
        SideScan left,
        SideScan right)
    {
        var paths = new HashSet<RelativeFilePath>();
        foreach (var (path, leftFile) in left.Files)
        {
            if (right.Files.TryGetValue(path, out var rightFile) &&
                leftFile.SizeBytes == rightFile.SizeBytes)
            {
                paths.Add(path);
            }
        }

        return paths;
    }

    // Keeps a verification scan's files and discovery errors distinct.
    private sealed record SideScan(
        Dictionary<RelativeFilePath, ManifestFileEntry> Files,
        IReadOnlyList<DeepVerificationEntry> Errors);
}
