namespace AegisSync.Domain;

// Captures the configured root's endpoint-local identity even when the directory is absent.
public sealed record ObservedSyncRoot(string PhysicalPath, string VolumeIdentity, bool Present, string? DirectoryIdentity);

// Identifies both configured folders where a copy was staged and finalized.
public sealed record VerifiedCopyRoots(ObservedSyncRoot Left, ObservedSyncRoot Right);

// Binds a baseline to a saved pair and the physical storage observed on both endpoints.
public sealed record TwoWayPairBinding(
    string JobDefinitionId,
    string FolderPairId,
    string EndpointPathRevision,
    string LeftPath,
    string RightPath,
    string LeftPhysicalPath,
    string RightPhysicalPath,
    string LeftVolumeIdentity,
    string RightVolumeIdentity,
    string LeftEndpointId = ManagedEndpointRoles.LeftId,
    string RightEndpointId = ManagedEndpointRoles.RightId,
    string TrackedScope = TwoWayPairBinding.FullTree)
{
    public const string FullTree = "files-and-directories";
}

public sealed record DirectionalReviewDefaults(SyncMode Mode, DeletePolicy DeletePolicy);

// Saved reviews must replay the comparison that produced their approved actions.
public enum ReviewComparisonRules
{
    Legacy,
    ModeSpecific
}

// Describes an immutable pair inventory, either reviewed or settled by a verified run.
public sealed record TwoWaySnapshotMetadata(
    int Version,
    string Id,
    string? PreviousGeneration,
    string? SettlementRunId,
    TwoWayPairBinding Binding,
    CompareMode CompareMode,
    DateTimeOffset CapturedAt,
    DirectionalReviewDefaults? Defaults = null,
    DateTimeOffset? SelectionStartedAt = null)
{
    public const int CurrentVersion = 1;
    // Older snapshots used full checksum inventories and content-bound file removals.
    public bool SelectiveComparison { get; init; }
    public ReviewComparisonRules ComparisonRules { get; init; }
    public bool RequiresFreshChoices { get; init; }
    public string? SnapshotRevision { get; init; }
    public string? SettlementEvidence { get; init; }
    public Guid? CompletionRevision { get; init; }
    public RunReportSummary? CompletionSummary { get; init; }
}

// The operator's resolution of a difference in the two-way inventory.
public enum TwoWayChoice
{
    LeftToRight,
    RightToLeft,
    KeepLastModified,
    TwoWay,
    Skip
}

// Applies a choice to one file or to a folder and its descendants. A file choice takes precedence.
public sealed record TwoWayResolution(string Path, bool IsFolder, TwoWayChoice Choice, TwoWayChoice? RetainedChoice = null);

// Identifies the immutable comparison material and choices used to derive the reviewed effects.
public sealed record TwoWayReview(
    string SnapshotId,
    string? ExpectedGeneration,
    bool IsInitialComparison,
    string RootRevision,
    IReadOnlyList<TwoWayResolution> Resolutions);

// Binds a review row to its applicable direction and the observations that produced it.
public sealed record TwoWayActionReview(
    EndpointSide? SourceSide,
    bool NeedsResolution,
    bool IsDirectory,
    TwoWayChoice? Choice,
    string ObservationRevision);
