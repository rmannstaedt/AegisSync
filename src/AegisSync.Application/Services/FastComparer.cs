namespace AegisSync.Application;

// BR-COMPARE-001: Fast compare uses relative path + size + modified timestamp.
// BR-COMPARE-002: There is no filesize-only mode; this class never decides on size alone.
public sealed class FastComparer
{
    public DiffResult Compare(
        IEnumerable<ManifestFileEntry> left,
        IEnumerable<ManifestFileEntry> right) =>
        ManifestComparison.CompareEntries(left, right, CompareMode.Fast, ClassifyPair);

    private static DiffKind ClassifyPair(ManifestFileEntry l, ManifestFileEntry r)
    {
        var match = ManifestComparison.MatchContentProof(l, r) ??
            (l.SizeBytes == r.SizeBytes && l.LastModifiedUtc == r.LastModifiedUtc);
        return match ? DiffKind.Same : DiffKind.Different;
    }
}
