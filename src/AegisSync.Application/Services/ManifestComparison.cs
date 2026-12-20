namespace AegisSync.Application;

// Compares finished discovery inputs after checking that neither side lost file evidence.
public static class ManifestComparison
{
    // A scan error is an unknown observation. Treating it as a missing file can approve an unsafe plan.
    public static DiffResult Compare(ManifestDocument left, ManifestDocument right, CompareMode mode)
    {
        RequireSuccessfulScan(left, "Source");
        RequireSuccessfulScan(right, "Destination");
        return mode switch
        {
            CompareMode.Fast => new FastComparer().Compare(left.Entries, right.Entries),
            CompareMode.Checksum => new ChecksumComparer().Compare(left.Entries, right.Entries),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    internal static DiffResult CompareEntries(
        IEnumerable<ManifestFileEntry> left, IEnumerable<ManifestFileEntry> right, CompareMode mode,
        Func<ManifestFileEntry, ManifestFileEntry, DiffKind> classifyPair)
    {
        var safety = ManifestNameConflictClassifier.Classify(left, right);
        var leftByPath = safety.SafeLeft.ToDictionary(entry => entry.RelativePath);
        var rightByPath = safety.SafeRight.ToDictionary(entry => entry.RelativePath);
        var entries = new List<DiffEntry>(safety.ConflictEntries);

        foreach (var (path, l) in leftByPath)
        {
            rightByPath.TryGetValue(path, out var r);
            var kind = l.Status == FileStatus.Unstable || r?.Status == FileStatus.Unstable
                ? DiffKind.Unstable
                : r is null ? DiffKind.OnlyInLeft : classifyPair(l, r);
            entries.Add(new(path, kind, l, r));
        }

        foreach (var (path, r) in rightByPath)
        {
            if (!leftByPath.ContainsKey(path))
                entries.Add(new(path, r.Status == FileStatus.Unstable ? DiffKind.Unstable : DiffKind.OnlyInRight, null, r));
        }

        return new DiffResult(mode, entries);
    }

    // Used by Deep comparison and replay of older approvals that explicitly compared content.
    internal static bool? MatchContentProof(ManifestFileEntry? left, ManifestFileEntry? right)
    {
        if (left?.Status != FileStatus.Ok || right?.Status != FileStatus.Ok ||
            !MirrorActions.IsSha256(left.Checksum, left.ChecksumAlgorithm) ||
            !MirrorActions.IsSha256(right.Checksum, right.ChecksumAlgorithm))
            return null;

        var sameHash = string.Equals(left.Checksum, right.Checksum, StringComparison.OrdinalIgnoreCase);
        if (sameHash && left.SizeBytes != right.SizeBytes)
            throw new InvalidDataException($"'{left.RelativePath}' has matching SHA-256 hashes but different sizes. Prepare the pair again.");
        return sameHash;
    }

    private static void RequireSuccessfulScan(ManifestDocument manifest, string side)
    {
        if (manifest.Errors.Count == 0)
            return;

        var first = manifest.Errors[0];
        throw new InvalidDataException(
            $"{side} scan of '{manifest.Header.RootPath}' recorded {manifest.Errors.Count} error(s). " +
            $"First error at '{first.RelativePath.Value}': {first.Error}");
    }
}
