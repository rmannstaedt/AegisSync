namespace AegisSync.Domain;

// Names the staged payload and its intended destination in one machine's filesystem namespace.
public sealed record EndpointTransferPathView(string StagedPayloadPath, string DestinationPath);

// Describes one action in a signed source or destination batch.
public sealed record EndpointWorkItem
{
    public required string ActionId { get; init; }
    public required string RelativePath { get; init; }
    public EndpointSide? SourceSide { get; init; }
    public EndpointSide? DestinationSide { get; init; }
    public string? SourcePath { get; init; }
    public string? DestinationPath { get; init; }
    public string? StagedPayloadPath { get; init; }
    public string? SourceProofPath { get; init; }
    public EndpointTransferPathView? SourcePathView { get; init; }
    public long? ExpectedSizeBytes { get; init; }
    public DateTimeOffset? ExpectedLastModifiedUtc { get; init; }
    public string? ExpectedChecksum { get; init; }
    public string ExpectedChecksumAlgorithm { get; init; } = "SHA-256";
    public FinalizationMode? FinalizationMode { get; init; }
    public long? ExpectedDestinationSizeBytes { get; init; }
    public DateTimeOffset? ExpectedDestinationLastModifiedUtc { get; init; }
    public string? ExpectedDestinationChecksum { get; init; }
    public SyncActionType? MirrorAction { get; init; }
    public bool MetadataOnlyRemoval { get; init; }
    // Applies only to the old target. The staged replacement still requires independent verification.
    public bool MatchDestinationByMetadata { get; init; }

    public RelativeFilePath ParseMirrorPath() => RelativePath == "." &&
        MirrorAction is SyncActionType.CreateDirectory or SyncActionType.RemoveEmptyDirectory
        ? RelativeFilePath.ConfiguredRoot : RelativeFilePath.Parse(RelativePath);

    public EndpointWorkItem Validate(EndpointOperationKind operationKind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ActionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RelativePath);
        if (MatchDestinationByMetadata && (operationKind != EndpointOperationKind.DestinationVerifyFinalizeBatch ||
            FinalizationMode != Domain.FinalizationMode.Overwrite || ExpectedDestinationChecksum is not null ||
            string.IsNullOrWhiteSpace(SourceProofPath)))
            throw new ArgumentException("A metadata target check requires an overwrite with a source proof.");
        if (MetadataOnlyRemoval && (operationKind is not (EndpointOperationKind.MirrorSourceCheck or EndpointOperationKind.MirrorDestinationApply) ||
            MirrorAction != SyncActionType.Delete || ExpectedChecksum is not null || ExpectedDestinationChecksum is not null))
            throw new ArgumentException("Only a file removal without a content checksum can request metadata-only verification.");
        switch (operationKind)
        {
            case EndpointOperationKind.SourceTransferBatch:
                ValidateDirection();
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
                ValidateDirection();
                ArgumentException.ThrowIfNullOrWhiteSpace(DestinationPath);
                ArgumentException.ThrowIfNullOrWhiteSpace(StagedPayloadPath);
                if (string.IsNullOrWhiteSpace(ExpectedChecksum) && string.IsNullOrWhiteSpace(SourceProofPath))
                    throw new ArgumentException(
                        "ExpectedChecksum is required for destination finalization items unless SourceProofPath is supplied.",
                        nameof(ExpectedChecksum));
                if (ExpectedLastModifiedUtc is null)
                    throw new ArgumentException("ExpectedLastModifiedUtc is required for destination finalization items.", nameof(ExpectedLastModifiedUtc));
                if (ExpectedSizeBytes is null or < 0)
                    throw new ArgumentException("ExpectedSizeBytes is required for destination verification items.", nameof(ExpectedSizeBytes));
                if (FinalizationMode is null)
                    throw new ArgumentException("FinalizationMode is required for destination verification items.", nameof(FinalizationMode));
                EndpointWorkRequest.ValidateEnum(FinalizationMode.Value, nameof(FinalizationMode));
                EndpointWorkRequest.ValidateOverwritePreconditions(
                    FinalizationMode.Value, ExpectedDestinationSizeBytes, ExpectedDestinationLastModifiedUtc);
                break;
            case EndpointOperationKind.MirrorSourceCheck:
            case EndpointOperationKind.MirrorDestinationApply:
                ValidateDirection();
                _ = TopologyIdentifier.Normalize(ActionId, nameof(ActionId));
                _ = ParseMirrorPath();
                if (MirrorAction is not (SyncActionType.Delete or SyncActionType.CreateDirectory or SyncActionType.RemoveEmptyDirectory))
                    throw new ArgumentException("Mirror items require a valid directory or removal action.");
                if (MirrorAction == SyncActionType.Delete &&
                    (ExpectedDestinationSizeBytes is null or < 0 || ExpectedDestinationLastModifiedUtc is null ||
                     (!MetadataOnlyRemoval && string.IsNullOrWhiteSpace(ExpectedChecksum))))
                    throw new ArgumentException("File removal requires destination size, timestamp and the authorized verification method.");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operationKind), operationKind, "Endpoint operation kind does not support batch items.");
        }

        if (SourceProofPath is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(SourceProofPath);

        if (SourcePathView is not null)
        {
            if (operationKind != EndpointOperationKind.DestinationVerifyFinalizeBatch || SourceProofPath is null)
                throw new ArgumentException("Only a destination item with a source proof can name a different source path view.");
            ArgumentException.ThrowIfNullOrWhiteSpace(SourcePathView.StagedPayloadPath);
            ArgumentException.ThrowIfNullOrWhiteSpace(SourcePathView.DestinationPath);
        }

        return this;
    }

    private void ValidateDirection()
    {
        if (SourceSide is null)
            throw new ArgumentException("SourceSide is required for endpoint-work items.", nameof(SourceSide));
        if (DestinationSide is null)
            throw new ArgumentException("DestinationSide is required for endpoint-work items.", nameof(DestinationSide));
        EndpointWorkRequest.ValidateEnum(SourceSide.Value, nameof(SourceSide));
        EndpointWorkRequest.ValidateEnum(DestinationSide.Value, nameof(DestinationSide));
        if (SourceSide == DestinationSide)
            throw new ArgumentException("SourceSide and DestinationSide must be different for endpoint-work items.");
    }
}

public sealed record JobPausePeriod(DateTimeOffset Start, DateTimeOffset End);

// Defines an endpoint operation whose signed fields authorize its local work.
public sealed record EndpointWorkRequest
{
    public const string CurrentSchemaVersion = "2";
    public const string TwoWaySchemaVersion = "3";

    public string SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required EndpointOperationId OperationId { get; init; }
    public required OrchestratorIdentity OrchestratorId { get; init; }
    public required EndpointIdentity EndpointId { get; init; }
    public required EndpointOperationKind OperationKind { get; init; }
    public string? RunId { get; init; }
    public EndpointSide? Side { get; init; }
    public EndpointIdentity? SourceEndpointId { get; init; }
    public EndpointIdentity? DestinationEndpointId { get; init; }
    public EndpointSide? SourceSide { get; init; }
    public EndpointSide? DestinationSide { get; init; }
    public string? FolderPairId { get; init; }
    public string? RootPath { get; init; }
    public JobControlMode? ControlMode { get; init; }
    public long? ControlRevision { get; init; }
    public IReadOnlyList<JobPausePeriod>? Pauses { get; init; }
    public bool AllowMissingAsEmpty { get; init; }
    public bool ComputeHash { get; init; } = true;
    public bool IncludeDirectories { get; init; }
    public bool TrackSyncRoot { get; init; }
    public bool ObserveRootOnly { get; init; }
    public bool HashSelectedPathsOnly { get; init; }
    public ObservedSyncRoot? ExpectedSyncRoot { get; init; }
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
    public string? ExpectedDestinationChecksum { get; init; }
    public IReadOnlyList<EndpointWorkItem>? Items { get; init; }
    public required DateTimeOffset RequestedAt { get; init; }
    public int RecoveryHours { get; init; } = AutomaticRecovery.DefaultHours;
    public WaitLimits Waits { get; init; } = WaitLimits.Defaults;
    public EndpointWorkAuthorization? Authorization { get; init; }

    public EndpointWorkRequest Validate()
    {
        AutomaticRecovery.ValidateHours(RecoveryHours);
        ArgumentNullException.ThrowIfNull(Waits);
        Waits.Validate();
        ValidateSchema(SchemaVersion, nameof(SchemaVersion));
        ArgumentNullException.ThrowIfNull(OperationId);
        ArgumentNullException.ThrowIfNull(OrchestratorId);
        ArgumentNullException.ThrowIfNull(EndpointId);
        if (ControlMode is not null || ControlRevision is not null || Pauses is not null)
        {
            if (OperationKind != EndpointOperationKind.CancelOperation || ControlMode is null ||
                ControlRevision is null or <= 0 || !Enum.IsDefined(ControlMode.Value))
                throw new ArgumentException("An endpoint control requires a valid mode and positive revision.");
            ArgumentException.ThrowIfNullOrWhiteSpace(RunId);
            ArgumentException.ThrowIfNullOrWhiteSpace(RootPath);
            var previous = DateTimeOffset.MinValue;
            foreach (var pause in Pauses ?? [])
            {
                if (pause is null || pause.Start == default || pause.Start < previous ||
                    pause.End < pause.Start || pause.End > RequestedAt)
                    throw new ArgumentException("Control pause intervals must be ordered and complete.");
                previous = pause.End;
            }
        }
        ValidateEnum(OperationKind, nameof(OperationKind));
        if (ExpectedDestinationChecksum is not null)
            throw new ArgumentException("A previous destination checksum belongs to a signed batch item.");
        if (TrackSyncRoot && (SchemaVersion != TwoWaySchemaVersion ||
                             OperationKind != EndpointOperationKind.EnumerateAndHash || !IncludeDirectories ||
                             !AllowMissingAsEmpty || Side is null || EndpointId != ManagedEndpointRoles.ForSide(Side.Value)))
            throw new ArgumentException("Verified root tracking requires a two-way inventory on its assigned endpoint.");
        if (ObserveRootOnly && (!TrackSyncRoot || ComputeHash || HashRelativePaths is { Count: > 0 }))
            throw new ArgumentException("A root observation does not include file content.");
        if (HashSelectedPathsOnly &&
            (!TrackSyncRoot || ObserveRootOnly || ComputeHash || HashRelativePaths is not { Count: > 0 } ||
             HashRelativePaths.Any(path => RelativeFilePath.Parse(path).Value != path ||
                 path.Split('/').Any(segment => segment.EndsWith('.') || segment.EndsWith(' '))) ||
             HashRelativePaths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != HashRelativePaths.Count))
            throw new ArgumentException("Selected checksum proofs require unique, safe paths inside a verified root.");
        if (SchemaVersion == TwoWaySchemaVersion && !TrackSyncRoot)
            ValidateTwoWayWrite();
        else if (ExpectedSyncRoot is not null || Items?.Any(item =>
                     item.ExpectedDestinationChecksum is not null || item.MatchDestinationByMetadata || item.RelativePath == ".") == true)
            throw new ArgumentException("Two-way write evidence requires the two-way endpoint schema.");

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
                ValidateTransferEndpointIds();
                ArgumentException.ThrowIfNullOrWhiteSpace(RunId);
                ValidateDirection();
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
                ValidateTransferEndpointIds();
                ArgumentException.ThrowIfNullOrWhiteSpace(RunId);
                if (Items is not { Count: > 0 })
                    throw new ArgumentException("At least one endpoint-work item is required for batch work.", nameof(Items));
                foreach (var item in Items)
                    item.Validate(OperationKind);
                break;
            case EndpointOperationKind.DestinationVerifyFinalize:
                ValidateTransferEndpointIds();
                ArgumentException.ThrowIfNullOrWhiteSpace(RunId);
                ValidateDirection();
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
                ValidateOverwritePreconditions(
                    FinalizationMode.Value, ExpectedDestinationSizeBytes, ExpectedDestinationLastModifiedUtc);
                break;
            case EndpointOperationKind.MirrorSourceCheck:
            case EndpointOperationKind.MirrorDestinationApply:
                ValidateTransferEndpointIds();
                if (EndpointId != (OperationKind == EndpointOperationKind.MirrorSourceCheck ? SourceEndpointId : DestinationEndpointId))
                    throw new ArgumentException("Mirror work must use the managed source and destination roles.");
                ArgumentException.ThrowIfNullOrWhiteSpace(RunId);
                _ = TopologyIdentifier.Normalize(RunId, nameof(RunId));
                ArgumentException.ThrowIfNullOrWhiteSpace(RootPath);
                if (Items is not { Count: > 0 } ||
                    Items.Select(item => item.ActionId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Items.Count ||
                    Items.Select(item => item.ParseMirrorPath()).Distinct().Count() != Items.Count)
                    throw new ArgumentException("Mirror work requires distinct action IDs and relative paths.");
                foreach (var item in Items)
                {
                    item.Validate(OperationKind);
                    if (SourceEndpointId != ManagedEndpointRoles.ForSide(item.SourceSide!.Value) ||
                        DestinationEndpointId != ManagedEndpointRoles.ForSide(item.DestinationSide!.Value))
                        throw new ArgumentException("Mirror items must agree with the managed endpoints and requested direction.");
                }
                break;
            case EndpointOperationKind.CancelOperation:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(OperationKind), OperationKind, "Endpoint operation kind is not supported.");
        }

        return this;
    }

    private void ValidateTwoWayWrite()
    {
        ValidateDirection();
        ValidateTransferEndpointIds();
        ArgumentException.ThrowIfNullOrWhiteSpace(RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RootPath);
        var source = OperationKind is EndpointOperationKind.SourceTransferBatch or EndpointOperationKind.MirrorSourceCheck;
        if (OperationKind is not (EndpointOperationKind.SourceTransferBatch or EndpointOperationKind.DestinationVerifyFinalizeBatch or
                EndpointOperationKind.MirrorSourceCheck or EndpointOperationKind.MirrorDestinationApply) ||
            ExpectedSyncRoot is not { } root ||
            string.IsNullOrWhiteSpace(root.PhysicalPath) || string.IsNullOrWhiteSpace(root.VolumeIdentity) ||
            root.Present != !string.IsNullOrWhiteSpace(root.DirectoryIdentity) ||
            SourceEndpointId != ManagedEndpointRoles.ForSide(SourceSide!.Value) ||
            DestinationEndpointId != ManagedEndpointRoles.ForSide(DestinationSide!.Value) ||
            EndpointId != (source ? SourceEndpointId : DestinationEndpointId) ||
            Items is not { Count: > 0 } || Items.Any(item => item.SourceSide != SourceSide || item.DestinationSide != DestinationSide))
            throw new ArgumentException("Two-way work requires an authorized root and matching per-item endpoint roles.");
        // Equal-size overwrites require the reviewed digest unless the signed request explicitly
        // selects the Fast metadata precondition. Older approvals retain their original contract.
        // Verification of the incoming payload always requires its own checksum or source proof.
        if (OperationKind == EndpointOperationKind.DestinationVerifyFinalizeBatch &&
            Items.Any(item => item.FinalizationMode == Domain.FinalizationMode.Overwrite &&
                (item.ExpectedDestinationChecksum is { } digest
                    ? digest.Length != 64 || !digest.All(Uri.IsHexDigit)
                    : !item.MatchDestinationByMetadata && item.ExpectedSizeBytes == item.ExpectedDestinationSizeBytes)))
            throw new ArgumentException("Two-way replacement lacks a valid reviewed destination SHA-256.");
    }

    private void ValidateTransferEndpointIds()
    {
        ArgumentNullException.ThrowIfNull(SourceEndpointId);
        ArgumentNullException.ThrowIfNull(DestinationEndpointId);
    }

    private void ValidateDirection()
    {
        if (SourceSide is null)
            throw new ArgumentException("SourceSide is required for endpoint transfer work.", nameof(SourceSide));
        if (DestinationSide is null)
            throw new ArgumentException("DestinationSide is required for endpoint transfer work.", nameof(DestinationSide));
        ValidateEnum(SourceSide.Value, nameof(SourceSide));
        ValidateEnum(DestinationSide.Value, nameof(DestinationSide));
        if (SourceSide == DestinationSide)
            throw new ArgumentException("SourceSide and DestinationSide must be different for endpoint transfer work.");
    }

    internal static void ValidateOverwritePreconditions(
        FinalizationMode mode, long? expectedDestinationSizeBytes, DateTimeOffset? expectedDestinationLastModifiedUtc)
    {
        if (mode == Domain.FinalizationMode.Overwrite &&
            (expectedDestinationSizeBytes is null or < 0 || expectedDestinationLastModifiedUtc is null))
            throw new ArgumentException("Destination size and timestamp are required for an overwrite.");
    }

    internal static void ValidateSchema(string schemaVersion, string parameterName)
    {
        if (schemaVersion is not (CurrentSchemaVersion or TwoWaySchemaVersion))
            throw new NotSupportedException($"Endpoint work schemaVersion '{schemaVersion}' not supported.");
    }

    internal static void ValidateEnum<T>(T value, string parameterName)
        where T : struct, Enum
    {
        if (!Enum.IsDefined(value))
            throw new ArgumentOutOfRangeException(parameterName, value, $"{typeof(T).Name} value is not supported.");
    }
}

// Binds a request to the configured orchestrator identity and pairing proof.
public sealed record EndpointWorkAuthorization
{
    public required string OrchestratorId { get; init; }
    public required string EndpointId { get; init; }
    public required string KeyId { get; init; }
    public string Algorithm { get; init; } = "HMAC-SHA256";
    public required string Signature { get; init; }
}

// Carries replaceable progress evidence for an endpoint operation.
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
    public string? FileWait { get; init; }
    public string? Message { get; init; }
    public IReadOnlyList<EndpointWorkResultItem>? Items { get; init; }
    public required DateTimeOffset UpdatedAt { get; init; }
    public EndpointWorkerTiming? WorkerTiming { get; init; }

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

// Records an inspectable endpoint activity event for paged observation.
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

// Defines the lifecycle states for endpoint work item.
public enum EndpointWorkItemStatus
{
    Queued,
    SourceProving,
    StagingPayload,
    PayloadStaged,
    WaitingForSourceProof,
    DestinationVerifying,
    DestinationVerificationFailed,
    DestinationFinalizing,
    Succeeded,
    Failed,
    Cancelled,
    Rejected,
    WaitingForStorage
}

// Identifies the endpoint item states that have settled and can be consumed by recovery.
public static class EndpointWorkItemStatusRules
{
    public static bool IsTerminal(EndpointWorkItemStatus status) =>
        status is EndpointWorkItemStatus.Succeeded
            or EndpointWorkItemStatus.Failed
            or EndpointWorkItemStatus.Cancelled
            or EndpointWorkItemStatus.Rejected
            or EndpointWorkItemStatus.DestinationVerificationFailed;
}

// Persists one row's phase, retry state and proof references for recovery.
public sealed record EndpointWorkItemState
{
    public DateTimeOffset? PerformedAt { get; init; }
    public string SchemaVersion { get; init; } = EndpointWorkRequest.CurrentSchemaVersion;
    public required EndpointOperationId OperationId { get; init; }
    public required EndpointIdentity EndpointId { get; init; }
    public required string RunId { get; init; }
    public required string ActionId { get; init; }
    public required string RelativePath { get; init; }
    public required EndpointSide SourceSide { get; init; }
    public required EndpointSide DestinationSide { get; init; }
    public required EndpointWorkItemStatus Status { get; init; }
    public int AttemptCount { get; init; }
    public int StorageRetryCount { get; init; }
    public DateTimeOffset? RetryAfterUtc { get; init; }
    public DateTimeOffset? LockedSinceUtc { get; init; }
    public TransferRecordWait? RecordWait { get; init; }
    public EndpointFailureKind? LastFailureKind { get; init; }
    public string? LastFailureMessage { get; init; }
    public string? CompletionMessage { get; init; }
    public string? SourceProofPath { get; init; }
    public string? StagedPayloadPath { get; init; }
    public string? FailedPayloadPath { get; init; }
    // A verification failure is durable before preservation. Only the endpoint can settle its location.
    public bool FailedPayloadSettled { get; init; }
    public string? FinalDestinationPath { get; init; }
    public string? ExpectedChecksum { get; init; }
    public string? ActualChecksum { get; init; }
    public string? ChecksumAlgorithm { get; init; }
    public long? FinalSizeBytes { get; init; }
    public VerifiedCopyRoots? VerifiedCopyRoots { get; init; }
    public required DateTimeOffset UpdatedAt { get; init; }

    public EndpointWorkItemState Validate()
    {
        EndpointWorkRequest.ValidateSchema(SchemaVersion, nameof(SchemaVersion));
        ArgumentNullException.ThrowIfNull(OperationId);
        ArgumentNullException.ThrowIfNull(EndpointId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ActionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RelativePath);
        ValidateDirection(SourceSide, DestinationSide);
        EndpointWorkRequest.ValidateEnum(Status, nameof(Status));
        if (AttemptCount < 0)
            throw new ArgumentOutOfRangeException(nameof(AttemptCount), AttemptCount, "Attempt count cannot be negative.");
        if (StorageRetryCount < 0 || (Status == EndpointWorkItemStatus.WaitingForStorage && RetryAfterUtc is null))
            throw new InvalidDataException("A storage wait requires a valid retry schedule.");
        if (RecordWait is { } wait && (LockedSinceUtc is null || wait.SinceUtc == default ||
            LockedSinceUtc != (wait.PayloadSinceUtc ?? wait.SinceUtc) || wait.PayloadSinceUtc > wait.SinceUtc))
            throw new InvalidDataException("Invalid transfer record wait.");
        if (Status == EndpointWorkItemStatus.WaitingForStorage && LastFailureKind == EndpointFailureKind.FileLocked &&
            LockedSinceUtc is null)
            throw new InvalidDataException("A locked file requires the original observation time.");
        if (LastFailureKind is not null)
            EndpointWorkRequest.ValidateEnum(LastFailureKind.Value, nameof(LastFailureKind));
        ValidateOptionalText(LastFailureMessage, nameof(LastFailureMessage));
        ValidateOptionalText(SourceProofPath, nameof(SourceProofPath));
        ValidateOptionalText(StagedPayloadPath, nameof(StagedPayloadPath));
        ValidateOptionalText(FinalDestinationPath, nameof(FinalDestinationPath));
        ValidateOptionalText(ExpectedChecksum, nameof(ExpectedChecksum));
        ValidateOptionalText(ActualChecksum, nameof(ActualChecksum));
        ValidateOptionalText(ChecksumAlgorithm, nameof(ChecksumAlgorithm));
        if (FinalSizeBytes is < 0)
            throw new ArgumentOutOfRangeException(nameof(FinalSizeBytes), FinalSizeBytes, "Final size cannot be negative.");

        var hasChecksum = !string.IsNullOrWhiteSpace(ExpectedChecksum)
            || !string.IsNullOrWhiteSpace(ActualChecksum);
        var hasAlgorithm = !string.IsNullOrWhiteSpace(ChecksumAlgorithm);
        if (hasChecksum != hasAlgorithm)
            throw new ArgumentException("Checksum values and checksum algorithm must be supplied together.");

        if (UpdatedAt == default)
            throw new ArgumentException("UpdatedAt is required.", nameof(UpdatedAt));
        return this;
    }

    private static void ValidateOptionalText(string? value, string parameterName)
    {
        if (value is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
    }

    private static void ValidateDirection(EndpointSide sourceSide, EndpointSide destinationSide)
    {
        EndpointWorkRequest.ValidateEnum(sourceSide, nameof(SourceSide));
        EndpointWorkRequest.ValidateEnum(destinationSide, nameof(DestinationSide));
        if (sourceSide == destinationSide)
            throw new ArgumentException("SourceSide and DestinationSide must be different.");
    }
}

// Records closed staged bytes, source identity references and the checksum expected by the destination.
public sealed record EndpointSourceProof
{
    public string SchemaVersion { get; init; } = EndpointWorkRequest.CurrentSchemaVersion;
    public required EndpointOperationId OperationId { get; init; }
    public required string RunId { get; init; }
    public required string ActionId { get; init; }
    public required string RelativePath { get; init; }
    public required EndpointSide SourceSide { get; init; }
    public required EndpointSide DestinationSide { get; init; }
    public required EndpointIdentity SourceEndpointId { get; init; }
    public required EndpointIdentity DestinationEndpointId { get; init; }
    public required string StagedPayloadPath { get; init; }
    public required string FinalDestinationPath { get; init; }
    public required long FinalSizeBytes { get; init; }
    public required string Checksum { get; init; }
    public required string ChecksumAlgorithm { get; init; }
    public required long ExpectedSourceSizeBytes { get; init; }
    public required DateTimeOffset ExpectedSourceLastModifiedUtc { get; init; }
    public required FinalizationMode FinalizationMode { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public ObservedSyncRoot? SourceRootObservation { get; init; }

    public EndpointSourceProof Validate()
    {
        EndpointWorkRequest.ValidateSchema(SchemaVersion, nameof(SchemaVersion));
        ArgumentNullException.ThrowIfNull(OperationId);
        ArgumentNullException.ThrowIfNull(SourceEndpointId);
        ArgumentNullException.ThrowIfNull(DestinationEndpointId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ActionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RelativePath);
        EndpointWorkRequest.ValidateEnum(SourceSide, nameof(SourceSide));
        EndpointWorkRequest.ValidateEnum(DestinationSide, nameof(DestinationSide));
        if (SourceSide == DestinationSide)
            throw new ArgumentException("SourceSide and DestinationSide must be different.");
        ArgumentException.ThrowIfNullOrWhiteSpace(StagedPayloadPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(FinalDestinationPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(Checksum);
        ArgumentException.ThrowIfNullOrWhiteSpace(ChecksumAlgorithm);
        if (FinalSizeBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(FinalSizeBytes), FinalSizeBytes, "Final size cannot be negative.");
        if (ExpectedSourceSizeBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(ExpectedSourceSizeBytes), ExpectedSourceSizeBytes, "Expected source size cannot be negative.");
        if (ExpectedSourceLastModifiedUtc == default)
            throw new ArgumentException("Expected source modified timestamp is required.", nameof(ExpectedSourceLastModifiedUtc));
        EndpointWorkRequest.ValidateEnum(FinalizationMode, nameof(FinalizationMode));
        if (CreatedAt == default)
            throw new ArgumentException("CreatedAt is required.", nameof(CreatedAt));
        return this;
    }
}

// Records terminal proof or failure for an identified action in a batch.
public sealed record EndpointWorkResultItem
{
    // Set only by the operation that performed the work. Publishing evidence can happen much later.
    public DateTimeOffset? PerformedAt { get; init; }
    public required string ActionId { get; init; }
    public required string RelativePath { get; init; }
    public required EndpointOperationStatus Status { get; init; }
    public int? AttemptCount { get; init; }
    public EndpointFailureKind? FailureKind { get; init; }
    public string? Message { get; init; }
    public string? StagedPayloadPath { get; init; }
    public string? FailedPayloadPath { get; init; }
    public string? DestinationPath { get; init; }
    public string? ExpectedChecksum { get; init; }
    public string? ActualChecksum { get; init; }
    public string? ChecksumAlgorithm { get; init; }
    public long? FinalSizeBytes { get; init; }
    public ObservedSyncRoot? SourceRootObservation { get; init; }
    public VerifiedCopyRoots? VerifiedCopyRoots { get; init; }

    public EndpointWorkResultItem Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ActionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RelativePath);
        EndpointWorkRequest.ValidateEnum(Status, nameof(Status));
        if (!EndpointOperationStatusRules.IsTerminal(Status))
            throw new InvalidOperationException("Endpoint work result items must be terminal.");
        if (AttemptCount is < 0)
            throw new ArgumentOutOfRangeException(nameof(AttemptCount));
        if (FailureKind is not null)
            EndpointWorkRequest.ValidateEnum(FailureKind.Value, nameof(FailureKind));
        return this;
    }
}

// Publishes terminal endpoint evidence used by reconciliation and inspection.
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

// Identifies the endpoint and orchestrator associated with an owned work spool.
public enum EndpointWorkArtifactOwner
{
    Orchestrator,
    Endpoint
}

// Identifies a work root that belongs to a configured endpoint protocol.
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
