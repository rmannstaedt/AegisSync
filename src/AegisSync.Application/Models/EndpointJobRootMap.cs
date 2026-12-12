namespace AegisSync.Application;

// Maps endpoint identities to their distinct work spools, independent of the payload roots.
public sealed class EndpointJobRootMap
{
    private readonly IReadOnlyDictionary<string, string> _rootsByEndpointId;

    private EndpointJobRootMap(IReadOnlyDictionary<string, string> rootsByEndpointId) =>
        _rootsByEndpointId = rootsByEndpointId;

    public static EndpointJobRootMap Empty { get; } =
        new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    public IReadOnlyDictionary<string, string> RootsByEndpointId => _rootsByEndpointId;

    public bool IsEmpty => _rootsByEndpointId.Count == 0;

    public static EndpointJobRootMap FromAssignments(IEnumerable<string>? assignments)
    {
        if (assignments is null)
            return Empty;

        var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assignment in assignments)
        {
            if (string.IsNullOrWhiteSpace(assignment))
                continue;

            var separator = assignment.IndexOf('=');
            if (separator <= 0 || separator == assignment.Length - 1)
                throw new ArgumentException(
                    "Each --endpoint-job-root value must use endpointId=path syntax.",
                    nameof(assignments));

            AddRoot(
                roots,
                assignment[..separator],
                assignment[(separator + 1)..],
                "--endpoint-job-root");
        }

        return roots.Count == 0 ? Empty : new EndpointJobRootMap(roots);
    }

    public static EndpointJobRootMap FromDictionary(IReadOnlyDictionary<string, string>? rootsByEndpointId)
    {
        if (rootsByEndpointId is null || rootsByEndpointId.Count == 0)
            return Empty;

        var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in rootsByEndpointId)
            AddRoot(roots, root.Key, root.Value, "endpointJobRoots");

        return new EndpointJobRootMap(roots);
    }

    public EndpointJobRootMap NormalizePaths(Func<string, string> normalizePath)
    {
        ArgumentNullException.ThrowIfNull(normalizePath);
        if (IsEmpty)
            return this;

        var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in _rootsByEndpointId)
            normalized[root.Key] = normalizePath(root.Value);

        return new EndpointJobRootMap(normalized);
    }

    public string GetRequired(EndpointIdentity endpointId)
    {
        ArgumentNullException.ThrowIfNull(endpointId);
        if (_rootsByEndpointId.TryGetValue(endpointId.Value, out var root))
            return root;

        throw new KeyNotFoundException($"No endpoint job root is configured for endpoint '{endpointId.Value}'.");
    }

    private static void AddRoot(
        Dictionary<string, string> roots,
        string endpointId,
        string path,
        string sourceName)
    {
        EndpointIdentity identity;
        try
        {
            identity = EndpointIdentity.Parse(endpointId);
        }
        catch (Exception ex)
        {
            throw new ArgumentException(
                $"{sourceName} contains an invalid endpoint id: {ex.Message}",
                sourceName,
                ex);
        }

        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException(
                $"{sourceName} contains an empty endpoint job root for endpoint '{identity.Value}'.",
                sourceName);

        roots[identity.Value] = path.Trim();
    }
}
