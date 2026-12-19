namespace AegisSync.Domain;

// Captures the roots, endpoint roles, and actions that an operator reviews together.
public sealed record SyncPlan
{
    public const string CurrentSchemaVersion = "2";
    public const string TwoWaySchemaVersion = "3";

    public string SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string RunIdCandidate { get; init; } = string.Empty;
    public string LeftRoot { get; init; } = string.Empty;
    public string RightRoot { get; init; } = string.Empty;
    public string LeftEndpointId { get; init; } = ManagedEndpointRoles.LeftId;
    public string RightEndpointId { get; init; } = ManagedEndpointRoles.RightId;
    public string? EndpointPathRevision { get; init; }
    public string? JobDefinitionId { get; init; }
    public string? ReviewedFolderPairId { get; init; }
    public DeletePolicy? ReviewedDeletePolicy { get; init; }
    // Absent on older approvals, whose removals still require the reviewed content hash.
    public bool MetadataOnlyRemovals { get; init; }
    public SyncMode SyncMode { get; init; } = SyncMode.VerifyOnly;
    public CompareMode CompareMode { get; init; } = CompareMode.Fast;
    public DateTimeOffset GeneratedAt { get; init; }
    public IReadOnlyList<SyncAction> Actions { get; init; } = [];
    public TwoWayReview? TwoWayReview { get; init; }

    public EndpointSide SourceSide => SyncMode.SourceSide();
    public EndpointSide DestinationSide => SourceSide.Opposite();
    public string SourceRoot => SourceSide == EndpointSide.Left ? LeftRoot : RightRoot;
    public string DestinationRoot => DestinationSide == EndpointSide.Right ? RightRoot : LeftRoot;
    public string SourceEndpointId => SourceSide == EndpointSide.Left ? LeftEndpointId : RightEndpointId;
    public string DestinationEndpointId => DestinationSide == EndpointSide.Right ? RightEndpointId : LeftEndpointId;
}
