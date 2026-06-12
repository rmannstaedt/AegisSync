namespace AegisSync.Domain;

public sealed record EndpointWorkItem
{
    public required string ActionId { get; init; }
    public required string RelativePath { get; init; }
    public string? SourcePath { get; init; }
    public string? DestinationPath { get; init; }
    public string? StagedPayloadPath { get; init; }
    public long? ExpectedSizeBytes { get; init; }
    public DateTimeOffset? ExpectedLastModifiedUtc { get; init; }
    public string? ExpectedChecksum { get; init; }
    public string ExpectedChecksumAlgorithm { get; init; } = "SHA-256";
    public FinalizationMode? FinalizationMode { get; init; }
    public long? ExpectedDestinationSizeBytes { get; init; }
    public DateTimeOffset? ExpectedDestinationLastModifiedUtc { get; init; }

    public EndpointWorkItem Validate(EndpointOperationKind operationKind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ActionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RelativePath);
        switch (operationKind)
        {
            case EndpointOperationKind.SourceTransferBatch:
                ArgumentException.ThrowIfNullOrWhiteSpace(SourcePath);
                ArgumentException.ThrowIfNullOrWhiteSpace(DestinationPath);
                ArgumentException.ThrowIfNullOrWhiteSpace(StagedPayloadPath);
                if (ExpectedSizeBytes is null or < 0)
                    throw new ArgumentException("ExpectedSizeBytes is required for source transfer items.", nameof(ExpectedSizeBytes));
                if (ExpectedLastModifiedUtc is null)
                    throw new ArgumentException("ExpectedLastModifiedUtc is required for source transfer items.", nameof(ExpectedLastModifiedUtc));
                if (FinalizationMode is null)
                    throw new ArgumentException("FinalizationMode is required for source transfer items.", nameof(FinalizationMode));
                EndpointWorkRequest.ValidateEnum(FinalizationMode.Value, nameof(FinalizationMode));
                break;
            case EndpointOperationKind.DestinationVerifyFinalizeBatch:
                ArgumentException.ThrowIfNullOrWhiteSpace(DestinationPath);
                ArgumentException.ThrowIfNullOrWhiteSpace(StagedPayloadPath);
                ArgumentException.ThrowIfNullOrWhiteSpace(ExpectedChecksum);
                if (ExpectedLastModifiedUtc is null)
                    throw new ArgumentException("ExpectedLastModifiedUtc is required for destination finalization items.", nameof(ExpectedLastModifiedUtc));
                if (ExpectedSizeBytes is null or < 0)
                    throw new ArgumentException("ExpectedSizeBytes is required for destination verification items.", nameof(ExpectedSizeBytes));
                if (FinalizationMode is null)
                    throw new ArgumentException("FinalizationMode is required for destination verification items.", nameof(FinalizationMode));
                EndpointWorkRequest.ValidateEnum(FinalizationMode.Value, nameof(FinalizationMode));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operationKind), operationKind, "Endpoint operation kind does not support batch items.");
        }

        return this;
    }
}

public sealed record EndpointWorkRequest
{
    public const string CurrentSchemaVersion = "1";

    public string SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required EndpointOperationId OperationId { get; init; }
    public required OrchestratorIdentity OrchestratorId { get; init; }
    public required EndpointIdentity EndpointId { get; init; }
    public required EndpointOperationKind OperationKind { get; init; }
    public EndpointSide? Side { get; init; }
    public string? FolderPairId { get; init; }
    public string? RootPath { get; init; }
    public bool AllowMissingAsEmpty { get; init; }
    public bool ComputeHash { get; init; } = true;
    public IReadOnlyList<string>? HashRelativePaths { get; init; }
    public string? SourcePath { get; init; }
    public string? DestinationPath { get; init; }
    public string? StagedPayloadPath { get; init; }
    public long? ExpectedSizeBytes { get; init; }
    public DateTimeOffset? ExpectedLastModifiedUtc { get; init; }
    public string? ExpectedChecksum { get; init; }
    public string ExpectedChecksumAlgorithm { get; init; } = "SHA-256";
    public FinalizationMode? FinalizationMode { get; init; }
    public long? ExpectedDestinationSizeBytes { get; init; }
    public DateTimeOffset? ExpectedDestinationLastModifiedUtc { get; init; }
    public IReadOnlyList<EndpointWorkItem>? Items { get; init; }
    public required DateTimeOffset RequestedAt { get; init; }
    public EndpointWorkAuthorization? Authorization { get; init; }

    public EndpointWorkRequest Validate()
    {
        ValidateSchema(SchemaVersion, nameof(SchemaVersion));
        ArgumentNullException.ThrowIfNull(OperationId);
        ArgumentNullException.ThrowIfNull(OrchestratorId);
        ArgumentNullException.ThrowIfNull(EndpointId);
        ValidateEnum(OperationKind, nameof(OperationKind));

        switch (OperationKind)
        {
            case EndpointOperationKind.FileStats:
            case EndpointOperationKind.EnumerateAndHash:
                if (Side is null)
                    throw new ArgumentException("Side is required for endpoint preparation work.", nameof(Side));
                ValidateEnum(Side.Value, nameof(Side));
                ArgumentException.ThrowIfNullOrWhiteSpace(FolderPairId);
                ArgumentException.ThrowIfNullOrWhiteSpace(RootPath);
                if (HashRelativePaths is not null)
                {
                    foreach (var path in HashRelativePaths)
                        ArgumentException.ThrowIfNullOrWhiteSpace(path);
                }
                break;
            case EndpointOperationKind.SourceTransfer:
                ArgumentException.ThrowIfNullOrWhiteSpace(SourcePath);
                ArgumentException.ThrowIfNullOrWhiteSpace(DestinationPath);
                ArgumentException.ThrowIfNullOrWhiteSpace(StagedPayloadPath);
                if (ExpectedSizeBytes is null or < 0)
                    throw new ArgumentException("ExpectedSizeBytes is required for source transfer.", nameof(ExpectedSizeBytes));
                if (ExpectedLastModifiedUtc is null)
                    throw new ArgumentException("ExpectedLastModifiedUtc is required for source transfer.", nameof(ExpectedLastModifiedUtc));
                break;
            case EndpointOperationKind.SourceTransferBatch:
            case EndpointOperationKind.DestinationVerifyFinalizeBatch:
                if (Items is not { Count: > 0 })
                    throw new ArgumentException("At least one endpoint-work item is required for batch work.", nameof(Items));
                foreach (var item in Items)
                    item.Validate(OperationKind);
                break;
            case EndpointOperationKind.DestinationVerifyFinalize:
                ArgumentException.ThrowIfNullOrWhiteSpace(DestinationPath);
                ArgumentException.ThrowIfNullOrWhiteSpace(StagedPayloadPath);
                ArgumentException.ThrowIfNullOrWhiteSpace(ExpectedChecksum);
                if (ExpectedLastModifiedUtc is null)
                    throw new ArgumentException("ExpectedLastModifiedUtc is required for destination finalization.", nameof(ExpectedLastModifiedUtc));
                if (ExpectedSizeBytes is null or < 0)
                    throw new ArgumentException("ExpectedSizeBytes is required for destination verification.", nameof(ExpectedSizeBytes));
                if (FinalizationMode is null)
                    throw new ArgumentException("FinalizationMode is required for destination verification.", nameof(FinalizationMode));
                ValidateEnum(FinalizationMode.Value, nameof(FinalizationMode));
                break;
            case EndpointOperationKind.CancelOperation:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(OperationKind), OperationKind, "Endpoint operation kind is not supported.");
        }

        return this;
    }

    internal static void ValidateSchema(string schemaVersion, string parameterName)
    {
        if (!string.Equals(schemaVersion, CurrentSchemaVersion, StringComparison.Ordinal))
            throw new NotSupportedException($"Endpoint work schemaVersion '{schemaVersion}' not supported.");
    }

    internal static void ValidateEnum<T>(T value, string parameterName)
        where T : struct, Enum
    {
        if (!Enum.IsDefined(value))
            throw new ArgumentOutOfRangeException(parameterName, value, $"{typeof(T).Name} value is not supported.");
    }
}

public sealed record EndpointWorkAuthorization
{
    public required string OrchestratorId { get; init; }
    public required string EndpointId { get; init; }
    public required string KeyId { get; init; }
    public string Algorithm { get; init; } = "HMAC-SHA256";
    public required string Signature { get; init; }
}

public sealed record EndpointWorkProgress
{
    public string SchemaVersion { get; init; } = EndpointWorkRequest.CurrentSchemaVersion;
    public required EndpointOperationId OperationId { get; init; }
    public required EndpointIdentity EndpointId { get; init; }
    public required EndpointOperationStatus Status { get; init; }
    public required long SequenceNumber { get; init; }
    public long FilesDiscovered { get; init; }
    public long FilesProcessed { get; init; }
    public long BytesProcessed { get; init; }
    public long? TotalBytesExpected { get; init; }
    public string? CurrentActionId { get; init; }
    public string? CurrentPath { get; init; }
    public string? Message { get; init; }
    public IReadOnlyList<EndpointWorkResultItem>? Items { get; init; }
    public required DateTimeOffset UpdatedAt { get; init; }

    public EndpointWorkProgress Validate()
    {
        EndpointWorkRequest.ValidateSchema(SchemaVersion, nameof(SchemaVersion));
        ArgumentNullException.ThrowIfNull(OperationId);
        ArgumentNullException.ThrowIfNull(EndpointId);
        EndpointWorkRequest.ValidateEnum(Status, nameof(Status));
        if (SequenceNumber < 0)
            throw new ArgumentOutOfRangeException(nameof(SequenceNumber), SequenceNumber, "Progress sequence cannot be negative.");
        if (FilesDiscovered < 0 || FilesProcessed < 0 || BytesProcessed < 0 || TotalBytesExpected is < 0)
            throw new ArgumentOutOfRangeException(nameof(BytesProcessed), "Progress counters cannot be negative.");
        if (CurrentActionId is not null && string.IsNullOrWhiteSpace(CurrentActionId))
            throw new ArgumentException("Current action id cannot be blank when present.", nameof(CurrentActionId));
        if (Items is not null)
        {
            foreach (var item in Items)
                item.Validate();
        }
        return this;
    }
}

public sealed record EndpointWorkActivity
{
    public string SchemaVersion { get; init; } = EndpointWorkRequest.CurrentSchemaVersion;
    public required EndpointOperationId OperationId { get; init; }
    public required EndpointIdentity EndpointId { get; init; }
    public required long SequenceNumber { get; init; }
    public required string RelativePath { get; init; }
    public required string State { get; init; }
    public string? Message { get; init; }
    public required DateTimeOffset Timestamp { get; init; }

    public EndpointWorkActivity Validate()
    {
        EndpointWorkRequest.ValidateSchema(SchemaVersion, nameof(SchemaVersion));
        ArgumentNullException.ThrowIfNull(OperationId);
        ArgumentNullException.ThrowIfNull(EndpointId);
        if (SequenceNumber < 0)
            throw new ArgumentOutOfRangeException(nameof(SequenceNumber), SequenceNumber, "Activity sequence cannot be negative.");
        ArgumentException.ThrowIfNullOrWhiteSpace(RelativePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(State);
        return this;
    }
}

public sealed record EndpointWorkResultItem
{
    public required string ActionId { get; init; }
    public required string RelativePath { get; init; }
    public required EndpointOperationStatus Status { get; init; }
    public EndpointFailureKind? FailureKind { get; init; }
    public string? Message { get; init; }
    public string? StagedPayloadPath { get; init; }
    public string? DestinationPath { get; init; }
    public string? ExpectedChecksum { get; init; }
    public string? ActualChecksum { get; init; }
    public string? ChecksumAlgorithm { get; init; }
    public long? FinalSizeBytes { get; init; }

    public EndpointWorkResultItem Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ActionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RelativePath);
        EndpointWorkRequest.ValidateEnum(Status, nameof(Status));
        if (!EndpointOperationStatusRules.IsTerminal(Status))
            throw new InvalidOperationException("Endpoint work result items must be terminal.");
        if (FailureKind is not null)
            EndpointWorkRequest.ValidateEnum(FailureKind.Value, nameof(FailureKind));
        return this;
    }
}

public sealed record EndpointWorkResult
{
    public string SchemaVersion { get; init; } = EndpointWorkRequest.CurrentSchemaVersion;
    public required EndpointOperationId OperationId { get; init; }
    public required EndpointIdentity EndpointId { get; init; }
    public required EndpointOperationStatus Status { get; init; }
    public required DateTimeOffset CompletedAt { get; init; }
    public EndpointFailureKind? FailureKind { get; init; }
    public string? Message { get; init; }
    public string? ManifestPath { get; init; }
    public int? FileCount { get; init; }
    public int? ErrorCount { get; init; }
    public long? TotalBytes { get; init; }
    public string? ExpectedChecksum { get; init; }
    public string? ActualChecksum { get; init; }
    public string? ChecksumAlgorithm { get; init; }
    public long? FinalSizeBytes { get; init; }
    public IReadOnlyList<EndpointWorkResultItem>? Items { get; init; }

    public EndpointWorkResult Validate()
    {
        EndpointWorkRequest.ValidateSchema(SchemaVersion, nameof(SchemaVersion));
        ArgumentNullException.ThrowIfNull(OperationId);
        ArgumentNullException.ThrowIfNull(EndpointId);
        EndpointWorkRequest.ValidateEnum(Status, nameof(Status));
        if (!EndpointOperationStatusRules.IsTerminal(Status))
            throw new InvalidOperationException("Endpoint work results must be terminal.");
        if (FailureKind is not null)
            EndpointWorkRequest.ValidateEnum(FailureKind.Value, nameof(FailureKind));
        if (Items is not null)
        {
            foreach (var item in Items)
                item.Validate();
        }
        return this;
    }
}

public enum EndpointWorkArtifactOwner
{
    Orchestrator,
    Endpoint
}

public sealed record EndpointWorkOwnershipMarker
{
    public string SchemaVersion { get; init; } = EndpointWorkRequest.CurrentSchemaVersion;
    public required EndpointWorkArtifactOwner Owner { get; init; }
    public required string OwnerId { get; init; }
    public required string Purpose { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }

    public EndpointWorkOwnershipMarker Validate()
    {
        EndpointWorkRequest.ValidateSchema(SchemaVersion, nameof(SchemaVersion));
        EndpointWorkRequest.ValidateEnum(Owner, nameof(Owner));
        ArgumentException.ThrowIfNullOrWhiteSpace(OwnerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(Purpose);
        return this;
    }
}
