namespace AegisSync.Application;

// Each process configures the receiving volume's staging directory in its own path namespace.
public sealed class DestinationStagingRoots
{
    private readonly Dictionary<string, string> _roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _fallback;

    public DestinationStagingRoots(string? fallback = null, IReadOnlyDictionary<string, string>? byEndpoint = null)
    {
        _fallback = string.IsNullOrWhiteSpace(fallback) ? null : DirectoryPathInput.Normalize(fallback);
        if (byEndpoint is null)
            return;
        foreach (var (endpointId, path) in byEndpoint)
        {
            var id = EndpointIdentity.Parse(endpointId).Value;
            if (!_roots.TryAdd(id, DirectoryPathInput.Normalize(path)))
                throw new ArgumentException($"More than one staging root was supplied for endpoint '{id}'.", nameof(byEndpoint));
        }
    }

    public static DestinationStagingRoots Default { get; } = new();

    public string? GetConfiguredRoot(string? destinationEndpointId) =>
        destinationEndpointId is not null && _roots.TryGetValue(destinationEndpointId, out var root) ? root : _fallback;
}
