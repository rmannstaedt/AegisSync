namespace AegisSync.Application;

// BR-COMPARE-001: Fast compare uses relative path + size + modified timestamp.
// BR-COMPARE-002: There is no filesize-only mode; this class never decides on size alone.
public sealed class FastComparer
{
    public DiffResult Compare(
        IEnumerable<ManifestFileEntry> left,
        IEnumerable<ManifestFileEntry> right) =>
        ManifestComparison.CompareEntries(left, right, CompareMode.Fast, ClassifyPair);

    // The caller has already paired the paths. Even a verified transfer digest is irrelevant here.
    internal static bool MatchesMetadata(ManifestFileEntry left, ManifestFileEntry right) =>
        left.SizeBytes == right.SizeBytes && left.LastModifiedUtc == right.LastModifiedUtc;

    private static DiffKind ClassifyPair(ManifestFileEntry left, ManifestFileEntry right) =>
        MatchesMetadata(left, right) ? DiffKind.Same : DiffKind.Different;
}
