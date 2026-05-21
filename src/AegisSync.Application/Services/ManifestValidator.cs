namespace AegisSync.Application;

public sealed record PathCollision(IReadOnlyList<RelativeFilePath> CollidingPaths);

public static class ManifestValidator
{
    /// <summary>
    /// Finds pairs of paths that differ only in case. Writing these to NTFS would cause a collision.
    /// </summary>
    public static IReadOnlyList<PathCollision> FindCaseOnlyCollisions(IEnumerable<ManifestFileEntry> entries)
    {
        var collisions = new List<PathCollision>();

        foreach (var group in entries.GroupBy(e => e.RelativePath.Value.ToUpperInvariant()))
        {
            var distinctCaseSensitive = group
                .Select(e => e.RelativePath.Value)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (distinctCaseSensitive.Count > 1)
                collisions.Add(new PathCollision(distinctCaseSensitive.Select(RelativeFilePath.Parse).ToList()));
        }

        return collisions;
    }
}
