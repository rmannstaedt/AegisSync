namespace AegisSync.Domain;

// Stores a named job definition and its folder pairs and endpoint bindings.
public sealed class SyncProfile
{
    public string SchemaVersion { get; init; } = "1";
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public IReadOnlyList<FolderPair> FolderPairs { get; init; } = [];
    public IReadOnlyList<EndpointDefinition> Endpoints { get; init; } = [];
}
