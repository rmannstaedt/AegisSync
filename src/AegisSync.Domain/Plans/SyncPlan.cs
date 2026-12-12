namespace AegisSync.Domain;

// Captures the roots, endpoint roles, and actions that an operator reviews together.
public sealed record SyncPlan
{
    public const string CurrentSchemaVersion = "2";

    public string SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string RunIdCandidate { get; init; } = string.Empty;
    public string LeftRoot { get; init; } = string.Empty;
    public string RightRoot { get; init; } = string.Empty;
    public string LeftEndpointId { get; init; } = ManagedEndpointRoles.SourceId;
    public string RightEndpointId { get; init; } = ManagedEndpointRoles.DestinationId;
    public string? EndpointPathRevision { get; init; }
    public string? JobDefinitionId { get; init; }
    public SyncMode SyncMode { get; init; } = SyncMode.VerifyOnly;
    public CompareMode CompareMode { get; init; } = CompareMode.Fast;
    public DateTimeOffset GeneratedAt { get; init; }
    public IReadOnlyList<SyncAction> Actions { get; init; } = [];
}
