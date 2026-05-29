namespace AegisSync.Application;

public interface IPathAllowlist
{
    bool IsAllowed(string absolutePath);
    IReadOnlyList<string> AllowedRoots { get; }
    bool RestrictedModeEnabled { get; }
}

// Optional restricted-mode root policy. Phase 8.6 makes trusted endpoint pairing the default
// endpoint boundary; this class remains for deployments that want local root scoping.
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
    public bool RestrictedModeEnabled => true;

    public bool IsAllowed(string absolutePath)
    {
        if (!EndpointPathSafety.IsSafeAbsolutePath(absolutePath)) return false;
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
        var full = Path.GetFullPath(path);
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}

public sealed class UnrestrictedEndpointPathPolicy : IPathAllowlist
{
    public static UnrestrictedEndpointPathPolicy Instance { get; } = new();

    private UnrestrictedEndpointPathPolicy() { }

    public IReadOnlyList<string> AllowedRoots => [];
    public bool RestrictedModeEnabled => false;
    public bool IsAllowed(string absolutePath) => EndpointPathSafety.IsSafeAbsolutePath(absolutePath);
}

public static class EndpointPathSafety
{
    public static bool IsSafeAbsolutePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!Path.IsPathFullyQualified(path)) return false;
            var full = Path.GetFullPath(path);
            return Path.IsPathFullyQualified(full);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
