namespace AegisSync.Application;

public sealed record EndpointPreparationRoot(
    string FolderPairId,
    string RootPath,
    string ManifestPath,
    bool AllowMissingAsEmpty,
    IReadOnlyList<string>? HashRelativePaths = null)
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

public sealed record EndpointRunPreparationRequest(
    EndpointOperationId OperationId,
    EndpointIdentity EndpointId,
    EndpointSide Side,
    IReadOnlyList<EndpointPreparationRoot> Roots,
    bool Hash)
{
    public string? WizardTaskId { get; init; }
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
    IReadOnlyList<EndpointWorkActivity>? Activities = null);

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

public sealed record EndpointPreparationResult(
    EndpointOperationId OperationId,
    EndpointIdentity EndpointId,
    EndpointSide Side,
    EndpointOperationStatus Status,
    IReadOnlyList<EndpointManifestResult> Manifests,
    EndpointFailureClassification? Failure = null);

public sealed record EndpointOperationSubmission(
    EndpointOperationId OperationId,
    EndpointIdentity EndpointId,
    EndpointOperationKind OperationKind,
    EndpointOperationStatus Status,
    DateTimeOffset SubmittedAt);

public sealed record EndpointManifestImportResult(
    EndpointOperationId OperationId,
    EndpointIdentity EndpointId,
    EndpointSide Side,
    string FolderPairId,
    string EndpointManifestPath,
    string ImportedManifestPath,
    int FileCount,
    int ErrorCount,
    long TotalBytes);

public sealed record RunPreparationRequestDto(
    string? JobName,
    IReadOnlyList<RunPreparationFolderPairDto> FolderPairs,
    string? JobDefinitionName = null,
    string? JobDefinitionId = null);

public sealed record RunPreparationFolderPairDto(
    string Id,
    string DisplayName,
    bool IsEnabled,
    string LeftPath,
    string RightPath,
    string? LeftEndpointId,
    string? RightEndpointId,
    string SyncMode,
    string CompareMode);

public sealed record RunPreparationResultDto(
    IReadOnlyList<PlanResultDto> Plans,
    PreflightResultDto Preflight,
    RunPreparationSnapshotDto Snapshot,
    IReadOnlyList<RunPreparationPairResultDto> PairResults);

public sealed record RunPreparationPairResultDto(
    string FolderPairId,
    string DisplayName,
    string LeftRoot,
    string RightRoot,
    string Status,
    PlanResultDto? Plan,
    string? FailureKind = null,
    string? FailureMessage = null);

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
    long? ContentBytesExpected = null);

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
