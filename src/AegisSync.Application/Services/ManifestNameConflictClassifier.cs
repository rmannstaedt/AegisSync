namespace AegisSync.Application;

// Separates comparison-safe entries from rows that require explicit conflict reporting.
public sealed record ManifestNameConflictClassification(
    IReadOnlyList<DiffEntry> ConflictEntries,
    IReadOnlyList<ManifestFileEntry> SafeLeft,
    IReadOnlyList<ManifestFileEntry> SafeRight);

// Isolates path-name collisions before comparison would merge distinct files.
public static class ManifestNameConflictClassifier
{
    public const string BaseMessage =
        "Name conflict: this path differs only by letter case from another path on the same side. " +
        "AegisSync cannot safely match or copy it on Windows-style destinations.";

    public static ManifestNameConflictClassification Classify(
        IEnumerable<ManifestFileEntry> left,
        IEnumerable<ManifestFileEntry> right)
    {
        var leftList = left.ToList();
        var rightList = right.ToList();
        var leftConflicts = ConflictPathValues(leftList);
        var rightConflicts = ConflictPathValues(rightList);

        var entries = new List<DiffEntry>();
        entries.AddRange(leftList
            .Where(e => leftConflicts.Contains(e.RelativePath.Value))
            .Select(e => new DiffEntry(e.RelativePath, DiffKind.NameConflict, e, null)));
        entries.AddRange(rightList
            .Where(e => rightConflicts.Contains(e.RelativePath.Value))
            .Select(e => new DiffEntry(e.RelativePath, DiffKind.NameConflict, null, e)));

        return new ManifestNameConflictClassification(
            entries,
            leftList.Where(e => !leftConflicts.Contains(e.RelativePath.Value)).ToArray(),
            rightList.Where(e => !rightConflicts.Contains(e.RelativePath.Value)).ToArray());
    }

    public static string MessageForSide(string side) =>
        BaseMessage.Replace("same side", $"{side} side", StringComparison.Ordinal);

    private static HashSet<string> ConflictPathValues(IReadOnlyList<ManifestFileEntry> entries)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var collision in ManifestValidator.FindCaseOnlyCollisions(entries))
        {
            foreach (var path in collision.CollidingPaths)
                result.Add(path.Value);
        }

        return result;
    }
}
