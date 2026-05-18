namespace AegisSync.Application;

public interface IPathAllowlist
{
    bool IsAllowed(string absolutePath);
    IReadOnlyList<string> AllowedRoots { get; }
}

// SR-ENDPOINT-002: endpoint services must reject jobs outside configured allowed roots
// before any local file operation. This is a pure path-prefix check; no I/O.
public sealed class PathAllowlist : IPathAllowlist
{
    private readonly string[] _roots;

    public PathAllowlist(IEnumerable<string> allowedRoots)
    {
        _roots = allowedRoots
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(Normalize)
            .ToArray();
    }

    public IReadOnlyList<string> AllowedRoots => _roots;

    public bool IsAllowed(string absolutePath)
    {
        if (string.IsNullOrWhiteSpace(absolutePath)) return false;
        if (_roots.Length == 0) return false;

        var normalized = Normalize(absolutePath);
        foreach (var root in _roots)
        {
            if (string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase))
                return true;
            if (normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                normalized.Length > root.Length &&
                (normalized[root.Length] == Path.DirectorySeparatorChar ||
                 normalized[root.Length] == Path.AltDirectorySeparatorChar))
            {
                return true;
            }
        }
        return false;
    }

    private static string Normalize(string path)
    {
        var full = Path.IsPathRooted(path) ? path : Path.GetFullPath(path);
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
