namespace AegisSync.Application;

// Maps a reviewed Orchestrator path to its address under one endpoint identity.
public sealed record EndpointPathMapping(string EndpointId, string OrchestratorRoot, string EndpointRoot);

// Resolves paths deterministically and binds the deployment mapping to approval and recovery.
public sealed class EndpointPathNamespaces
{
    private readonly IReadOnlyDictionary<string, EndpointPathMapping[]> _mappings;

    public EndpointPathNamespaces(IEnumerable<EndpointPathMapping> mappings)
    {
        var normalized = mappings.Select(mapping => new EndpointPathMapping(
                EndpointIdentity.Parse(mapping.EndpointId).Value.ToLowerInvariant(),
                Normalize(mapping.OrchestratorRoot),
                Normalize(mapping.EndpointRoot)))
            .OrderBy(mapping => mapping.EndpointId, StringComparer.Ordinal)
            .ThenBy(mapping => mapping.OrchestratorRoot, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        _mappings = normalized.GroupBy(mapping => mapping.EndpointId)
            .ToDictionary(group => group.Key, group =>
            {
                var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var mapping in group)
                {
                    if (!roots.Add(mapping.OrchestratorRoot))
                        throw new ArgumentException($"Duplicate path root for endpoint '{group.Key}'.", nameof(mappings));
                }

                // A more specific mapping takes precedence over its parent.
                return group.OrderByDescending(mapping => mapping.OrchestratorRoot.Length).ToArray();
            }, StringComparer.OrdinalIgnoreCase);

        Revision = normalized.Length == 0 ? null : ArtifactRevision.Compute("aegissync/endpoint-paths/1", writer =>
        {
            foreach (var mapping in normalized)
            {
                writer.Write(mapping.EndpointId);
                writer.Write(mapping.OrchestratorRoot);
                writer.Write(mapping.EndpointRoot);
            }
        });
    }

    public static EndpointPathNamespaces Shared { get; } = new([]);

    public string? Revision { get; }

    // Only the most specific configured root applies. Unmapped UNC paths retain their shared namespace.
    public string Resolve(EndpointIdentity endpoint, string orchestratorPath)
    {
        if (!_mappings.TryGetValue(endpoint.Value, out var mappings))
            return orchestratorPath;

        var path = Normalize(orchestratorPath);
        foreach (var mapping in mappings)
        {
            if (string.Equals(path, mapping.OrchestratorRoot, StringComparison.OrdinalIgnoreCase))
                return mapping.EndpointRoot;

            var prefix = Path.EndsInDirectorySeparator(mapping.OrchestratorRoot)
                ? mapping.OrchestratorRoot
                : mapping.OrchestratorRoot + Path.DirectorySeparatorChar;
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(mapping.EndpointRoot, path[prefix.Length..]);
        }

        // UNC paths keep their meaning on another machine unless a mapping specifies an alias.
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return path;

        throw new InvalidOperationException($"Path '{orchestratorPath}' has no mapping for endpoint '{endpoint}'.");
    }

    private static string Normalize(string path)
    {
        if (!EndpointPathSafety.IsSafeAbsolutePath(path))
            throw new ArgumentException($"An absolute filesystem path is required for '{path}'.", nameof(path));

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
}
