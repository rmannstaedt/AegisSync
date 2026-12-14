namespace AegisSync.Application;

// Builds verification reports from observations collected by the local or endpoint workflow.
internal static class DeepVerificationReportBuilder
{
    public static DeepVerificationPairReport BuildPair(
        FolderPair pair,
        IReadOnlyDictionary<RelativeFilePath, ManifestFileEntry> leftFiles,
        IReadOnlyDictionary<RelativeFilePath, ManifestFileEntry> rightFiles,
        IEnumerable<DeepVerificationEntry> errors)
    {
        var entries = errors.ToList();
        var errorPaths = entries
            .Where(entry => entry.Status == DeepVerificationStatus.Error)
            .Select(entry => RelativeFilePath.Parse(entry.RelativePath))
            .ToHashSet();

        var paths = leftFiles.Keys
            .Concat(rightFiles.Keys)
            .Distinct()
            .Where(path => !errorPaths.Contains(path))
            .OrderBy(path => path.Value, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var path in paths)
        {
            var hasLeft = leftFiles.TryGetValue(path, out var l);
            var hasRight = rightFiles.TryGetValue(path, out var r);
            entries.Add((hasLeft, hasRight) switch
            {
                (true, true) => ComparePair(path, l!, r!),
                (true, false) => OnlyIn(path, l!, DeepVerificationStatus.OnlyInLeft),
                (false, true) => OnlyIn(path, r!, DeepVerificationStatus.OnlyInRight),
                _ => throw new InvalidOperationException("Deep verification path set contained no side.")
            });
        }

        entries = entries.OrderBy(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Status)
            .ThenBy(entry => entry.Side)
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

    private static DeepVerificationEntry ComparePair(
        RelativeFilePath path,
        ManifestFileEntry left,
        ManifestFileEntry right)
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
        ManifestFileEntry file,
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
            ChecksumAlgorithm = file.ChecksumAlgorithm,
            Message = side == DeepVerificationSide.Left
                ? "File exists only on the left side."
                : "File exists only on the right side."
        };
    }

    private static DeepVerificationEntry Entry(
        RelativeFilePath path,
        DeepVerificationStatus status,
        ManifestFileEntry left,
        ManifestFileEntry right,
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
            ChecksumAlgorithm = left.ChecksumAlgorithm == right.ChecksumAlgorithm
                ? left.ChecksumAlgorithm
                : $"{left.ChecksumAlgorithm}/{right.ChecksumAlgorithm}",
            Message = message
        };

    public static DeepVerificationEntry ErrorEntry(
        RelativeFilePath path,
        DeepVerificationSide side,
        string? message) => new()
        {
            RelativePath = path.Value,
            Status = DeepVerificationStatus.Error,
            Side = side,
            Message = string.IsNullOrWhiteSpace(message) ? "Unable to read or hash file." : message
        };

    public static DeepVerificationSummary BuildSummary(IReadOnlyCollection<DeepVerificationPairReport> pairs)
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
}
