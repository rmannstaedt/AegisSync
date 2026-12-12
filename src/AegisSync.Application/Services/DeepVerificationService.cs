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
            Summary = BuildSummary(pairs),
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

        var entries = new List<DeepVerificationEntry>(left.Errors.Count + right.Errors.Count);
        entries.AddRange(left.Errors);
        entries.AddRange(right.Errors);
        var errorPaths = entries
            .Where(entry => entry.Status == DeepVerificationStatus.Error)
            .Select(entry => RelativeFilePath.Parse(entry.RelativePath))
            .ToHashSet(StringComparerAdapter.Instance);

        var paths = left.Files.Keys
            .Concat(right.Files.Keys)
            .Distinct()
            .Where(path => !errorPaths.Contains(path))
            .OrderBy(p => p)
            .ToArray();

        foreach (var path in paths)
        {
            var hasLeft = left.Files.TryGetValue(path, out var l);
            var hasRight = right.Files.TryGetValue(path, out var r);

            entries.Add((hasLeft, hasRight) switch
            {
                (true, true) => ComparePair(path, l!, r!),
                (true, false) => OnlyIn(path, l!, DeepVerificationStatus.OnlyInLeft),
                (false, true) => OnlyIn(path, r!, DeepVerificationStatus.OnlyInRight),
                _ => throw new InvalidOperationException("Deep verification path set contained no side.")
            });
        }

        entries = entries.OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Status)
            .ThenBy(e => e.Side)
            .ToList();

        return new DeepVerificationPairReport
        {
            PairId = pair.Id,
            DisplayName = pair.DisplayName,
            LeftRoot = pair.LeftPath,
            RightRoot = pair.RightPath,
            Summary = BuildSummary(entries),
            Entries = entries
        };
    }

    private async Task<SideScan> ScanSideAsync(
        string pairId,
        string rootPath,
        DeepVerificationSide side,
        IReadOnlySet<RelativeFilePath>? hashRelativePaths,
        CancellationToken cancellationToken,
        IProgress<DeepVerificationProgress>? progress)
    {
        var files = new Dictionary<RelativeFilePath, SideFile>(StringComparerAdapter.Instance);
        var errors = new List<DeepVerificationEntry>();
        var processed = 0;
        var errorCount = 0;
        var bytes = 0L;

        await foreach (var entry in _reader.EnumerateAsync(rootPath, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (entry.IsError)
            {
                errors.Add(ErrorEntry(entry.RelativePath, side, entry.Error));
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
                    files[entry.RelativePath] = new SideFile(
                        entry.SizeBytes,
                        entry.LastModifiedUtc,
                        outcome.AlgorithmName,
                        outcome.Hash,
                        outcome.Status);
                    processed++;
                    bytes += entry.SizeBytes;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add(ErrorEntry(entry.RelativePath, side, ex.Message));
                    errorCount++;
                    bytes += entry.SizeBytes;
                }
            }
            else
            {
                files[entry.RelativePath] = new SideFile(
                    entry.SizeBytes,
                    entry.LastModifiedUtc,
                    null,
                    null,
                    FileStatus.Ok);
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
        var paths = new HashSet<RelativeFilePath>(StringComparerAdapter.Instance);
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

    private static DeepVerificationEntry ComparePair(RelativeFilePath path, SideFile left, SideFile right)
    {
        if (left.Status == FileStatus.Unstable || right.Status == FileStatus.Unstable)
        {
            return Entry(path, DeepVerificationStatus.Unstable, left, right,
                "At least one side changed while it was being hashed.");
        }

        var sameSize = left.SizeBytes == right.SizeBytes;
        if (!sameSize)
            return Entry(path, DeepVerificationStatus.Mismatched, left, right, "File sizes differ.");

        var sameChecksum = !string.IsNullOrEmpty(left.Checksum)
            && !string.IsNullOrEmpty(right.Checksum)
            && string.Equals(left.Checksum, right.Checksum, StringComparison.OrdinalIgnoreCase);

        if (sameChecksum)
            return Entry(path, DeepVerificationStatus.Matched, left, right, "Checksums match.");

        return Entry(path, DeepVerificationStatus.Mismatched, left, right, "Checksums differ.");
    }

    private static DeepVerificationEntry OnlyIn(
        RelativeFilePath path,
        SideFile file,
        DeepVerificationStatus status)
    {
        var side = status == DeepVerificationStatus.OnlyInLeft
            ? DeepVerificationSide.Left
            : DeepVerificationSide.Right;

        return new DeepVerificationEntry
        {
            RelativePath = path.Value,
            Status = status,
            Side = side,
            LeftSizeBytes = side == DeepVerificationSide.Left ? file.SizeBytes : null,
            RightSizeBytes = side == DeepVerificationSide.Right ? file.SizeBytes : null,
            LeftLastModifiedUtc = side == DeepVerificationSide.Left ? file.LastModifiedUtc : null,
            RightLastModifiedUtc = side == DeepVerificationSide.Right ? file.LastModifiedUtc : null,
            LeftChecksum = side == DeepVerificationSide.Left ? file.Checksum : null,
            RightChecksum = side == DeepVerificationSide.Right ? file.Checksum : null,
            ChecksumAlgorithm = file.AlgorithmName,
            Message = side == DeepVerificationSide.Left
                ? "File exists only on the left side."
                : "File exists only on the right side."
        };
    }

    private static DeepVerificationEntry Entry(
        RelativeFilePath path,
        DeepVerificationStatus status,
        SideFile left,
        SideFile right,
        string message) => new()
        {
            RelativePath = path.Value,
            Status = status,
            Side = DeepVerificationSide.Both,
            LeftSizeBytes = left.SizeBytes,
            RightSizeBytes = right.SizeBytes,
            LeftLastModifiedUtc = left.LastModifiedUtc,
            RightLastModifiedUtc = right.LastModifiedUtc,
            LeftChecksum = left.Checksum,
            RightChecksum = right.Checksum,
            ChecksumAlgorithm = left.AlgorithmName == right.AlgorithmName
                ? left.AlgorithmName
                : $"{left.AlgorithmName}/{right.AlgorithmName}",
            Message = message
        };

    private static DeepVerificationEntry ErrorEntry(
        RelativeFilePath path,
        DeepVerificationSide side,
        string? message) => new()
        {
            RelativePath = path.Value,
            Status = DeepVerificationStatus.Error,
            Side = side,
            Message = string.IsNullOrWhiteSpace(message) ? "Unable to read or hash file." : message
        };

    private static DeepVerificationSummary BuildSummary(IReadOnlyCollection<DeepVerificationPairReport> pairs)
    {
        var summaries = pairs.Select(p => p.Summary).ToArray();
        return new DeepVerificationSummary
        {
            PairCount = pairs.Count,
            Matched = summaries.Sum(s => s.Matched),
            Mismatched = summaries.Sum(s => s.Mismatched),
            OnlyInLeft = summaries.Sum(s => s.OnlyInLeft),
            OnlyInRight = summaries.Sum(s => s.OnlyInRight),
            Unstable = summaries.Sum(s => s.Unstable),
            Errors = summaries.Sum(s => s.Errors)
        };
    }

    private static DeepVerificationSummary BuildSummary(IReadOnlyCollection<DeepVerificationEntry> entries) => new()
    {
        PairCount = 1,
        Matched = entries.Count(e => e.Status == DeepVerificationStatus.Matched),
        Mismatched = entries.Count(e => e.Status == DeepVerificationStatus.Mismatched),
        OnlyInLeft = entries.Count(e => e.Status == DeepVerificationStatus.OnlyInLeft),
        OnlyInRight = entries.Count(e => e.Status == DeepVerificationStatus.OnlyInRight),
        Unstable = entries.Count(e => e.Status == DeepVerificationStatus.Unstable),
        Errors = entries.Count(e => e.Status == DeepVerificationStatus.Error)
    };

    // Keeps discovered metadata and optional hash together for one side of verification.
    private sealed record SideFile(
        long SizeBytes,
        DateTimeOffset LastModifiedUtc,
        string? AlgorithmName,
        string? Checksum,
        FileStatus Status);

    // Keeps a verification scan's files and discovery errors distinct.
    private sealed record SideScan(
        Dictionary<RelativeFilePath, SideFile> Files,
        IReadOnlyList<DeepVerificationEntry> Errors);

    // Compares path keys using the case-insensitive semantics expected by verification.
    private sealed class StringComparerAdapter : IEqualityComparer<RelativeFilePath>
    {
        public static StringComparerAdapter Instance { get; } = new();

        public bool Equals(RelativeFilePath? x, RelativeFilePath? y) => x?.Equals(y) ?? y is null;
        public int GetHashCode(RelativeFilePath obj) => obj.GetHashCode();
    }
}
