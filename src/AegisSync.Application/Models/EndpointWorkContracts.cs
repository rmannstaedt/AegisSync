namespace AegisSync.Application;

// Names one side of a folder pair and its endpoint-local discovery work.
public sealed record EndpointPreparationRoot(
    string FolderPairId,
    string RootPath,
    string ManifestPath,
    bool AllowMissingAsEmpty,
    IReadOnlyList<string>? HashRelativePaths = null,
    bool IncludeDirectories = false,
    bool TrackSyncRoot = false,
    bool ObserveRootOnly = false,
    bool HashSelectedPathsOnly = false)
{
    public EndpointPreparationRoot Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(FolderPairId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RootPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(ManifestPath);
        if (HashRelativePaths is not null)
        {
            foreach (var path in HashRelativePaths)
                ArgumentException.ThrowIfNullOrWhiteSpace(path);
        }

        return this;
    }
}

// Requests endpoint-local metadata or checksum preparation for a set of roots.
public sealed record EndpointRunPreparationRequest(
    EndpointOperationId OperationId,
    EndpointIdentity EndpointId,
    EndpointSide Side,
    IReadOnlyList<EndpointPreparationRoot> Roots,
    bool Hash)
{
    public string? WizardTaskId { get; init; }
    public string? ExecutionRunId { get; init; }
    public EndpointPublicationGuard? Publication { get; internal init; }
    public EndpointOperationKind OperationKind => EndpointOperationKind.EnumerateAndHash;

    public EndpointRunPreparationRequest Validate()
    {
        ArgumentNullException.ThrowIfNull(OperationId);
        ArgumentNullException.ThrowIfNull(EndpointId);
        if (Roots.Count == 0)
            throw new ArgumentException("At least one root is required.", nameof(Roots));

        foreach (var root in Roots)
            root.Validate();

        return this;
    }
}

// Reports endpoint scan and checksum work without implying the manifest is complete.
public sealed record EndpointPreparationProgress(
    EndpointOperationId OperationId,
    EndpointIdentity EndpointId,
    EndpointSide Side,
    EndpointOperationStatus Status,
    long FilesDiscovered,
    long FilesHashed,
    long BytesHashed,
    DateTimeOffset StartedAt,
    DateTimeOffset UpdatedAt,
    EndpointFailureClassification? Failure = null,
    long? BytesDiscovered = null,
    string? CurrentPath = null,
    IReadOnlyList<EndpointWorkActivity>? Activities = null,
    string? FileWait = null);

// Identifies a published endpoint manifest and the counts used to corroborate it.
public sealed record EndpointManifestResult(
    EndpointOperationId OperationId,
    EndpointIdentity EndpointId,
    EndpointSide Side,
    string FolderPairId,
    string RootPath,
    string ManifestPath,
    int FileCount,
    int ErrorCount,
    long TotalBytes,
    DateTimeOffset CompletedAt,
    string? ReviewedRootPath = null);

// Reports manifest publication and endpoint preparation failures for one operation.
public sealed record EndpointPreparationResult(
    EndpointOperationId OperationId,
    EndpointIdentity EndpointId,
    EndpointSide Side,
    EndpointOperationStatus Status,
    IReadOnlyList<EndpointManifestResult> Manifests,
    EndpointFailureClassification? Failure = null);

// Identifies an accepted endpoint operation and where its progress can be observed.
public sealed record EndpointOperationSubmission(
    EndpointOperationId OperationId,
    EndpointIdentity EndpointId,
    EndpointOperationKind OperationKind,
    EndpointOperationStatus Status,
    DateTimeOffset SubmittedAt);

// Links a local comparison input to the endpoint artifact from which it was imported.
public sealed record EndpointManifestImportResult(
    EndpointOperationId OperationId,
    EndpointIdentity EndpointId,
    EndpointSide Side,
    string FolderPairId,
    string EndpointManifestPath,
    string ImportedManifestPath,
    int FileCount,
    int ErrorCount,
    long TotalBytes)
{
    // In-process accounting from validated manifest entries. The spool result keeps inventory totals.
    [System.Text.Json.Serialization.JsonIgnore]
    public long ProvenFiles { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public long ProvenBytes { get; init; }
}

// Identifies the saved job and folder pairs requested for preparation.
public sealed record RunPreparationRequestDto(
    string? JobName,
    IReadOnlyList<RunPreparationFolderPairDto> FolderPairs,
    string? JobDefinitionName = null,
    string? JobDefinitionId = null,
    IReadOnlyDictionary<string, PlanApprovalRequestDto>? PreviousTwoWayReviews = null);

// Carries the paths, role bindings and policies for one requested pair.
public sealed record RunPreparationFolderPairDto(
    string Id,
    string DisplayName,
    bool IsEnabled,
    string LeftPath,
    string RightPath,
    string? LeftEndpointId,
    string? RightEndpointId,
    string SyncMode,
    string CompareMode,
    string DeletePolicy = "Ignore",
    IReadOnlyList<TwoWayChoiceDto>? DirectionChoices = null);

// Returns the reviewable plans and individual preparation outcomes.
public sealed record RunPreparationResultDto(
    IReadOnlyList<PlanResultDto> Plans,
    PreflightResultDto Preflight,
    RunPreparationSnapshotDto Snapshot,
    IReadOnlyList<RunPreparationPairResultDto> PairResults);

// Explains whether a pair produced a plan or needs attention before another run.
public sealed record RunPreparationPairResultDto(
    string FolderPairId,
    string DisplayName,
    string LeftRoot,
    string RightRoot,
    string Status,
    PlanResultDto? Plan,
    string? FailureKind = null,
    string? FailureMessage = null);

// Aggregates preparation progress across pairs for the wizard.
public sealed record RunPreparationSnapshotDto(
    string RunId,
    string Status,
    int TotalPairs,
    int PlansPrepared,
    long FilesHashed,
    long BytesHashed,
    IReadOnlyList<RunPreparationEndpointSnapshotDto> Endpoints,
    string? ErrorMessage = null,
    long MetadataFilesScanned = 0,
    long MetadataBytesScanned = 0,
    long? MetadataFilesExpected = null,
    long? MetadataBytesExpected = null,
    long ContentFilesHashed = 0,
    long ContentBytesHashed = 0,
    long? ContentBytesExpected = null,
    string? FileWait = null);

// Projects preparation phases and workload for one endpoint.
public sealed record RunPreparationEndpointSnapshotDto(
    string EndpointId,
    string Side,
    string Status,
    int RootCount,
    int ManifestCount,
    long FilesDiscovered,
    long FilesHashed,
    long BytesHashed,
    string? FailureKind = null,
    string? FailureMessage = null,
    long? BytesDiscovered = null,
    long MetadataFilesScanned = 0,
    long MetadataBytesScanned = 0,
    long? MetadataFilesExpected = null,
    long? MetadataBytesExpected = null,
    long ContentFilesHashed = 0,
    long ContentBytesHashed = 0,
    long? ContentBytesExpected = null);

// Carries run preparation details across the call boundary so callers can report the failure.
public sealed class RunPreparationException : Exception
{
    public RunPreparationException(
        EndpointFailureClassification failure,
        Exception? innerException = null)
        : base(failure.Message, innerException)
    {
        Failure = failure;
    }

    public EndpointFailureClassification Failure { get; }
}
