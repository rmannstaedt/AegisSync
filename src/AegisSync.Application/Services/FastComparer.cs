namespace AegisSync.Application;

// BR-COMPARE-001: Fast compare uses relative path + size + modified timestamp.
// BR-COMPARE-002: There is no filesize-only mode; this class never decides on size alone.
public sealed class FastComparer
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
                entries.Add(new DiffEntry(path, ClassifyPair(l, r), l, r));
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

        return new DiffResult(CompareMode.Fast, entries);
    }

    private static DiffKind ClassifyPair(ManifestFileEntry l, ManifestFileEntry r)
    {
        if (l.Status == FileStatus.Unstable || r.Status == FileStatus.Unstable)
            return DiffKind.Unstable;

        // Size + modified timestamp.
        if (l.SizeBytes == r.SizeBytes && l.LastModifiedUtc == r.LastModifiedUtc)
            return DiffKind.Same;

        return DiffKind.Different;
    }

    private static DiffKind KindForSide(ManifestFileEntry entry, DiffKind soleSideKind) =>
        entry.Status == FileStatus.Unstable ? DiffKind.Unstable : soleSideKind;
}
