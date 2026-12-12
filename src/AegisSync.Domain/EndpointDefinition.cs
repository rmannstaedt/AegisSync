namespace AegisSync.Domain;

// Identifies a configured endpoint independently of a path or folder pair.
public sealed class EndpointDefinition
{
    public string Id { get; init; } = string.Empty;
    public string MachineName { get; init; } = string.Empty;
}
