namespace AegisSync.Application;

// Defines the path allowlist boundary that callers can use through an abstraction.
public interface IPathAllowlist
{
    bool IsAllowed(string absolutePath);
    IReadOnlyList<string> AllowedRoots { get; }
    bool RestrictedModeEnabled { get; }
}

// Optional restricted-mode root policy. Trusted endpoint pairing is the default endpoint
// boundary; this class remains for deployments that want local root scoping.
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
            if (Contains(root, normalized))
                return true;
        }
        return false;
    }

    internal static bool Contains(string normalizedRoot, string normalizedPath) =>
        string.Equals(normalizedPath, normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
        (normalizedPath.Length > normalizedRoot.Length &&
         normalizedPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase) &&
         (normalizedPath[normalizedRoot.Length] == Path.DirectorySeparatorChar ||
          normalizedPath[normalizedRoot.Length] == Path.AltDirectorySeparatorChar));

    internal static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}

// Represents a deployment that relies on pairing without a configured root allowlist.
public sealed class UnrestrictedEndpointPathPolicy : IPathAllowlist
{
    public static UnrestrictedEndpointPathPolicy Instance { get; } = new();

    private UnrestrictedEndpointPathPolicy() { }

    public IReadOnlyList<string> AllowedRoots => [];
    public bool RestrictedModeEnabled => false;
    public bool IsAllowed(string absolutePath) => EndpointPathSafety.IsSafeAbsolutePath(absolutePath);
}

// Checks absolute path syntax before endpoint policy or physical filesystem checks run.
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
