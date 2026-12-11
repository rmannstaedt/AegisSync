namespace AegisSync.Application;

// BR-COMPARE-003: Checksum compare uses relative path + size + content checksum.
// Identical checksum with different size is a safety error — either a hash collision,
// a manifest corruption, or tampering. Treat it as a hard failure (SR-FILE).
public sealed class ChecksumComparer
{
    public DiffResult Compare(
        IEnumerable<ManifestFileEntry> left,
        IEnumerable<ManifestFileEntry> right)
    {
        var safety = ManifestNameConflictClassifier.Classify(left, right);
        var leftByPath = safety.SafeLeft.ToDictionary(e => e.RelativePath);
        var rightByPath = safety.SafeRight.ToDictionary(e => e.RelativePath);

        var entries = new List<DiffEntry>(safety.ConflictEntries);

        foreach (var (path, l) in leftByPath)
        {
            if (rightByPath.TryGetValue(path, out var r))
            {
                entries.Add(new DiffEntry(path, ClassifyPair(path, l, r), l, r));
            }
            else
            {
                entries.Add(new DiffEntry(path, KindForSide(l, DiffKind.OnlyInLeft), l, null));
            }
        }

        foreach (var (path, r) in rightByPath)
        {
            if (!leftByPath.ContainsKey(path))
            {
                entries.Add(new DiffEntry(path, KindForSide(r, DiffKind.OnlyInRight), null, r));
            }
        }

        return new DiffResult(CompareMode.Checksum, entries);
    }

    private static DiffKind ClassifyPair(RelativeFilePath path, ManifestFileEntry l, ManifestFileEntry r)
    {
        if (l.Status == FileStatus.Unstable || r.Status == FileStatus.Unstable)
            return DiffKind.Unstable;

        var sameSize = l.SizeBytes == r.SizeBytes;
        var sameModified = l.LastModifiedUtc == r.LastModifiedUtc;
        var sameChecksum = !string.IsNullOrEmpty(l.Checksum) &&
            !string.IsNullOrEmpty(r.Checksum) &&
            string.Equals(l.Checksum, r.Checksum, StringComparison.OrdinalIgnoreCase);

        if (sameChecksum && !sameSize)
        {
            throw new InvalidOperationException(
                $"Safety error: '{path.Value}' has identical checksums but different sizes " +
                $"(left={l.SizeBytes}, right={r.SizeBytes}). Possible collision, manifest corruption, or tampering.");
        }

        if (!sameSize || !sameModified)
            return DiffKind.Different;

        // Checksum compare only needs both checksums once metadata says the two
        // candidates are otherwise equivalent. Missing checksum here means the
        // selective endpoint hash pass did not provide required evidence.
        if (string.IsNullOrEmpty(l.Checksum) || string.IsNullOrEmpty(r.Checksum))
        {
            throw new InvalidOperationException(
                $"Checksum compare requires both sides to have checksums; '{path.Value}' is missing one. " +
                $"Re-scan with --hash.");
        }

        if (sameChecksum && sameSize)
            return DiffKind.Same;

        return DiffKind.Different;
    }

    private static DiffKind KindForSide(ManifestFileEntry entry, DiffKind soleSideKind) =>
        entry.Status == FileStatus.Unstable ? DiffKind.Unstable : soleSideKind;
}
