namespace AegisSync.Application;

public sealed record EndpointPreparationRequest(
    EndpointOperationId OperationId,
    EndpointIdentity EndpointId,
    EndpointSide Side,
    string FolderPairId,
    string RootPath,
    bool Hash,
    bool AllowMissingAsEmpty)
{
    public EndpointOperationKind OperationKind => EndpointOperationKind.EnumerateAndHash;

    public EndpointPreparationRequest Validate()
    {
        ArgumentNullException.ThrowIfNull(OperationId);
        ArgumentNullException.ThrowIfNull(EndpointId);
        ArgumentException.ThrowIfNullOrWhiteSpace(FolderPairId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RootPath);

        return this;
    }
}

public sealed record EndpointPreparationRoot(
    string FolderPairId,
    string RootPath,
    string ManifestPath,
    bool AllowMissingAsEmpty)
{
    public EndpointPreparationRoot Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(FolderPairId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RootPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(ManifestPath);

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
    EndpointFailureClassification? Failure = null);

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
    DateTimeOffset CompletedAt);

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

public sealed record EndpointOperationStatusSnapshot(
    EndpointOperationId OperationId,
    EndpointIdentity EndpointId,
    EndpointOperationKind OperationKind,
    EndpointOperationStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    EndpointFailureClassification? Failure = null)
{
    public static EndpointOperationStatusSnapshot Queued(
        EndpointOperationId operationId,
        EndpointIdentity endpointId,
        EndpointOperationKind operationKind,
        DateTimeOffset createdAt) =>
        new(
            operationId,
            endpointId,
            operationKind,
            EndpointOperationStatus.Queued,
            createdAt,
            createdAt);

    public EndpointOperationStatusSnapshot TransitionTo(
        EndpointOperationStatus nextStatus,
        DateTimeOffset updatedAt,
        EndpointFailureClassification? failure = null)
    {
        if (!EndpointOperationStatusRules.CanTransition(Status, nextStatus))
        {
            throw new InvalidOperationException(
                $"Endpoint operation cannot transition from '{Status}' to '{nextStatus}'.");
        }

        return this with
        {
            Status = nextStatus,
            UpdatedAt = updatedAt,
            Failure = failure
        };
    }
}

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
    string? JobDefinitionName = null);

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
    RunPreparationSnapshotDto Snapshot);

public sealed record RunPreparationSnapshotDto(
    string RunId,
    string Status,
    int TotalPairs,
    int PlansPrepared,
    long FilesHashed,
    long BytesHashed,
    IReadOnlyList<RunPreparationEndpointSnapshotDto> Endpoints,
    string? ErrorMessage = null);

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
    string? FailureMessage = null);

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
