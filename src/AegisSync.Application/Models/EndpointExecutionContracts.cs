namespace AegisSync.Application;

// Describes the reviewed mirror rows for one endpoint in that endpoint's local namespace.
public sealed record EndpointMirrorBatchRequest(
    EndpointOperationId OperationId, string RunId, EndpointSide Side, EndpointSide SourceSide, string RootPath,
    IReadOnlyList<EndpointWorkItem> Items, ObservedSyncRoot? ExpectedSyncRoot = null)
{
    public EndpointPublicationGuard? Publication { get; internal init; }
}

// Carries the admission proof required before publishing endpoint work.
public sealed record EndpointExecutionDispatchPreconditions(
    bool DestinationSpaceProofSatisfied,
    bool PlanSafetyProofSatisfied,
    string? ProofId = null)
{
    public EndpointPublicationGuard? Publication { get; internal init; }

    public EndpointExecutionDispatchPreconditions Validate()
    {
        if (!DestinationSpaceProofSatisfied)
            throw new InvalidOperationException("Destination-space proof is required before endpoint execution dispatch.");
        if (!PlanSafetyProofSatisfied)
            throw new InvalidOperationException("Plan safety proof is required before endpoint execution dispatch.");

        return this;
    }
}

// Binds source size, time and any existing checksum to the approved action.
public sealed record EndpointSourcePlanProof(
    long ExpectedSizeBytes,
    DateTimeOffset ExpectedLastModifiedUtc,
    string? ExpectedChecksum,
    string? ExpectedChecksumAlgorithm)
{
    public EndpointSourcePlanProof Validate()
    {
        if (ExpectedSizeBytes < 0)
            throw new ArgumentOutOfRangeException(
                nameof(ExpectedSizeBytes),
                ExpectedSizeBytes,
                "Expected source size cannot be negative.");
        if (ExpectedLastModifiedUtc == default)
            throw new ArgumentException(
                "Expected source modified timestamp is required.",
                nameof(ExpectedLastModifiedUtc));
        if (string.IsNullOrWhiteSpace(ExpectedChecksum) != string.IsNullOrWhiteSpace(ExpectedChecksumAlgorithm))
        {
            throw new ArgumentException(
                "Expected source checksum and checksum algorithm must be supplied together.");
        }

        return this;
    }
}

// Describes one approved source copy to the shared staging location.
public sealed record EndpointSourcePushRequest(
    EndpointOperationId OperationId,
    EndpointIdentity SourceEndpointId,
    EndpointIdentity DestinationEndpointId,
    string RunId,
    string ActionId,
    RelativeFilePath RelativePath,
    EndpointSide SourceSide,
    EndpointSide DestinationSide,
    string SourcePath,
    string DestinationStagedPayloadPath,
    string FinalDestinationPath,
    FinalizationMode FinalizationMode,
    EndpointSourcePlanProof PlanProof,
    EndpointExecutionDispatchPreconditions DispatchPreconditions)
{
    public EndpointOperationKind OperationKind => EndpointOperationKind.SourceTransfer;

    public EndpointSourcePushRequest Validate()
    {
        ArgumentNullException.ThrowIfNull(OperationId);
        ArgumentNullException.ThrowIfNull(SourceEndpointId);
        ArgumentNullException.ThrowIfNull(DestinationEndpointId);
        ArgumentNullException.ThrowIfNull(RelativePath);
        ArgumentNullException.ThrowIfNull(PlanProof);
        ArgumentNullException.ThrowIfNull(DispatchPreconditions);
        ArgumentException.ThrowIfNullOrWhiteSpace(RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ActionId);
        EndpointExecutionValidation.ValidateDirection(SourceSide, DestinationSide);
        ArgumentException.ThrowIfNullOrWhiteSpace(SourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(DestinationStagedPayloadPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(FinalDestinationPath);
        EndpointExecutionValidation.ValidateEnum(FinalizationMode, nameof(FinalizationMode));

        PlanProof.Validate();
        DispatchPreconditions.Validate();
        return this;
    }
}

// Defines one staged copy and the source evidence needed by the destination.
public sealed record EndpointSourceTransferItem(
    string ActionId,
    RelativeFilePath RelativePath,
    EndpointSide SourceSide,
    EndpointSide DestinationSide,
    string SourcePath,
    string DestinationStagedPayloadPath,
    string FinalDestinationPath,
    FinalizationMode FinalizationMode,
    EndpointSourcePlanProof PlanProof)
{
    public EndpointSourceTransferItem Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ActionId);
        ArgumentNullException.ThrowIfNull(RelativePath);
        EndpointExecutionValidation.ValidateDirection(SourceSide, DestinationSide);
        ArgumentException.ThrowIfNullOrWhiteSpace(SourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(DestinationStagedPayloadPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(FinalDestinationPath);
        EndpointExecutionValidation.ValidateEnum(FinalizationMode, nameof(FinalizationMode));
        PlanProof.Validate();
        return this;
    }
}

// Groups approved source copies under a single endpoint operation.
public sealed record EndpointSourceTransferBatchRequest(
    EndpointOperationId OperationId,
    EndpointIdentity SourceEndpointId,
    EndpointIdentity DestinationEndpointId,
    string RunId,
    IReadOnlyList<EndpointSourceTransferItem> Items,
    EndpointExecutionDispatchPreconditions DispatchPreconditions)
{
    public EndpointOperationKind OperationKind => EndpointOperationKind.SourceTransferBatch;
    public string? SourceRoot { get; init; }
    public ObservedSyncRoot? ExpectedSyncRoot { get; init; }

    public EndpointSourceTransferBatchRequest Validate()
    {
        ArgumentNullException.ThrowIfNull(OperationId);
        ArgumentNullException.ThrowIfNull(SourceEndpointId);
        ArgumentNullException.ThrowIfNull(DestinationEndpointId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RunId);
        ArgumentNullException.ThrowIfNull(Items);
        if (Items.Count == 0)
            throw new ArgumentException("At least one source transfer item is required.", nameof(Items));
        ArgumentNullException.ThrowIfNull(DispatchPreconditions);
        foreach (var item in Items)
            item.Validate();
        DispatchPreconditions.Validate();
        return this;
    }
}

// Authorizes verification and finalization of one staged payload.
public sealed record EndpointDestinationVerifyFinalizeRequest(
    EndpointOperationId OperationId,
    EndpointIdentity SourceEndpointId,
    EndpointIdentity DestinationEndpointId,
    string RunId,
    string ActionId,
    RelativeFilePath RelativePath,
    EndpointSide SourceSide,
    EndpointSide DestinationSide,
    string StagedPayloadPath,
    string FinalDestinationPath,
    long ExpectedSizeBytes,
    string? ExpectedChecksum,
    string ExpectedChecksumAlgorithm,
    FinalizationMode FinalizationMode,
    long? ExpectedDestinationSizeBytes = null,
    DateTimeOffset? ExpectedDestinationLastModifiedUtc = null,
    DateTimeOffset? ExpectedLastModifiedUtc = null)
{
    public EndpointOperationKind OperationKind => EndpointOperationKind.DestinationVerifyFinalize;

    public EndpointDestinationVerifyFinalizeRequest Validate()
    {
        ArgumentNullException.ThrowIfNull(OperationId);
        ArgumentNullException.ThrowIfNull(SourceEndpointId);
        ArgumentNullException.ThrowIfNull(DestinationEndpointId);
        ArgumentNullException.ThrowIfNull(RelativePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ActionId);
        EndpointExecutionValidation.ValidateDirection(SourceSide, DestinationSide);
        ArgumentException.ThrowIfNullOrWhiteSpace(StagedPayloadPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(FinalDestinationPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(ExpectedChecksum);
        ArgumentException.ThrowIfNullOrWhiteSpace(ExpectedChecksumAlgorithm);
        EndpointExecutionValidation.ValidateEnum(FinalizationMode, nameof(FinalizationMode));
        if (ExpectedSizeBytes < 0)
            throw new ArgumentOutOfRangeException(
                nameof(ExpectedSizeBytes),
                ExpectedSizeBytes,
                "Expected staged payload size cannot be negative.");
        if (ExpectedLastModifiedUtc is null)
            throw new ArgumentException(
                "Expected source modified timestamp is required for destination finalization.",
                nameof(ExpectedLastModifiedUtc));

        return this;
    }
}

// Associates a destination path and overwrite preconditions with a staged payload and its proof.
public sealed record EndpointDestinationVerifyFinalizeItem(
    string ActionId,
    RelativeFilePath RelativePath,
    EndpointSide SourceSide,
    EndpointSide DestinationSide,
    string StagedPayloadPath,
    string FinalDestinationPath,
    long ExpectedSizeBytes,
    string? ExpectedChecksum,
    string ExpectedChecksumAlgorithm,
    FinalizationMode FinalizationMode,
    long? ExpectedDestinationSizeBytes = null,
    DateTimeOffset? ExpectedDestinationLastModifiedUtc = null,
    DateTimeOffset? ExpectedLastModifiedUtc = null,
    string? SourceProofPath = null,
    EndpointTransferPathView? SourcePathView = null,
    string? ExpectedDestinationChecksum = null,
    bool MatchDestinationByMetadata = false)
{
    public EndpointDestinationVerifyFinalizeItem Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ActionId);
        ArgumentNullException.ThrowIfNull(RelativePath);
        EndpointExecutionValidation.ValidateDirection(SourceSide, DestinationSide);
        ArgumentException.ThrowIfNullOrWhiteSpace(StagedPayloadPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(FinalDestinationPath);
        if (string.IsNullOrWhiteSpace(ExpectedChecksum) && string.IsNullOrWhiteSpace(SourceProofPath))
            throw new ArgumentException(
                "Expected checksum is required unless a source proof locator is supplied.",
                nameof(ExpectedChecksum));
        ArgumentException.ThrowIfNullOrWhiteSpace(ExpectedChecksumAlgorithm);
        if (SourceProofPath is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(SourceProofPath);
        EndpointExecutionValidation.ValidateEnum(FinalizationMode, nameof(FinalizationMode));
        if (ExpectedSizeBytes < 0)
            throw new ArgumentOutOfRangeException(
                nameof(ExpectedSizeBytes),
                ExpectedSizeBytes,
                "Expected staged payload size cannot be negative.");
        if (ExpectedLastModifiedUtc is null)
            throw new ArgumentException(
                "Expected source modified timestamp is required for destination finalization.",
                nameof(ExpectedLastModifiedUtc));

        return this;
    }
}

// Groups authorized verification and finalization work for the destination endpoint.
public sealed record EndpointDestinationVerifyFinalizeBatchRequest(
    EndpointOperationId OperationId,
    EndpointIdentity SourceEndpointId,
    EndpointIdentity DestinationEndpointId,
    string RunId,
    IReadOnlyList<EndpointDestinationVerifyFinalizeItem> Items)
{
    public EndpointOperationKind OperationKind => EndpointOperationKind.DestinationVerifyFinalizeBatch;
    public EndpointPublicationGuard? Publication { get; internal init; }
    public string? DestinationRoot { get; init; }
    public ObservedSyncRoot? ExpectedSyncRoot { get; init; }

    public EndpointDestinationVerifyFinalizeBatchRequest Validate()
    {
        ArgumentNullException.ThrowIfNull(OperationId);
        ArgumentNullException.ThrowIfNull(SourceEndpointId);
        ArgumentNullException.ThrowIfNull(DestinationEndpointId);
        ArgumentException.ThrowIfNullOrWhiteSpace(RunId);
        ArgumentNullException.ThrowIfNull(Items);
        if (Items.Count == 0)
            throw new ArgumentException("At least one destination finalize item is required.", nameof(Items));
        foreach (var item in Items)
            item.Validate();
        return this;
    }
}

// Defines the lifecycle states for endpoint execution.
public enum EndpointExecutionStatus
{
    Queued,
    SourceProving,
    StagingPayload,
    PayloadStaged,
    DestinationVerifying,
    DestinationVerificationFailed,
    DestinationFinalizing,
    Succeeded,
    Failed,
    Cancelled,
    Rejected,
    ObservationUnavailable
}

// Defines the execution states that endpoint observations can advance and how they map to action states.
public static class EndpointExecutionStatusRules
{
    public static bool IsTerminal(EndpointExecutionStatus status) =>
        status is EndpointExecutionStatus.Succeeded
            or EndpointExecutionStatus.Failed
            or EndpointExecutionStatus.Cancelled
            or EndpointExecutionStatus.Rejected
            or EndpointExecutionStatus.DestinationVerificationFailed;

    public static bool CanTransition(EndpointExecutionStatus from, EndpointExecutionStatus to)
    {
        if (from == to)
            return true;
        if (IsTerminal(from))
            return false;

        return from switch
        {
            EndpointExecutionStatus.Queued => to is EndpointExecutionStatus.SourceProving
                or EndpointExecutionStatus.DestinationVerifying
                or EndpointExecutionStatus.Cancelled
                or EndpointExecutionStatus.Rejected
                or EndpointExecutionStatus.Failed,
            EndpointExecutionStatus.SourceProving => to is EndpointExecutionStatus.StagingPayload
                or EndpointExecutionStatus.Cancelled
                or EndpointExecutionStatus.Rejected
                or EndpointExecutionStatus.Failed,
            EndpointExecutionStatus.StagingPayload => to is EndpointExecutionStatus.PayloadStaged
                or EndpointExecutionStatus.Cancelled
                or EndpointExecutionStatus.Failed,
            EndpointExecutionStatus.PayloadStaged => to is EndpointExecutionStatus.DestinationVerifying
                or EndpointExecutionStatus.Cancelled
                or EndpointExecutionStatus.Failed,
            EndpointExecutionStatus.DestinationVerifying => to is EndpointExecutionStatus.DestinationFinalizing
                or EndpointExecutionStatus.DestinationVerificationFailed
                or EndpointExecutionStatus.Cancelled
                or EndpointExecutionStatus.Failed,
            EndpointExecutionStatus.DestinationFinalizing => to is EndpointExecutionStatus.Succeeded
                or EndpointExecutionStatus.Cancelled
                or EndpointExecutionStatus.Failed,
            _ => false
        };
    }

    public static ActionState ToActionState(EndpointExecutionStatus status) =>
        status switch
        {
            EndpointExecutionStatus.Queued => ActionState.Approved,
            EndpointExecutionStatus.SourceProving => ActionState.CopyingToStaging,
            EndpointExecutionStatus.StagingPayload => ActionState.CopyingToStaging,
            EndpointExecutionStatus.PayloadStaged => ActionState.CopiedToStaging,
            EndpointExecutionStatus.DestinationVerifying => ActionState.DestinationVerifying,
            EndpointExecutionStatus.DestinationVerificationFailed => ActionState.DestinationVerificationFailed,
            EndpointExecutionStatus.DestinationFinalizing => ActionState.Finalizing,
            EndpointExecutionStatus.Succeeded => ActionState.Finalized,
            EndpointExecutionStatus.Cancelled => ActionState.Failed,
            EndpointExecutionStatus.Failed => ActionState.Failed,
            EndpointExecutionStatus.Rejected => ActionState.Failed,
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Endpoint execution status is not supported.")
        };
}

// Describes one row's observed execution phase and any proof or failure.
public sealed record EndpointExecutionItemStatus(
    string ActionId,
    RelativeFilePath RelativePath,
    EndpointExecutionStatus Status,
    DateTimeOffset UpdatedAt,
    EndpointFailureClassification? Failure = null,
    string? StagedPayloadPath = null,
    string? FinalDestinationPath = null,
    string? ExpectedChecksum = null,
    string? ActualChecksum = null,
    string? ChecksumAlgorithm = null,
    long? FinalSizeBytes = null,
    string? Message = null,
    string? FailedPayloadPath = null)
{
    public VerifiedCopyRoots? VerifiedCopyRoots { get; init; }

    public EndpointExecutionItemStatus Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ActionId);
        ArgumentNullException.ThrowIfNull(RelativePath);
        EndpointExecutionValidation.ValidateEnum(Status, nameof(Status));
        if (!EndpointExecutionStatusRules.IsTerminal(Status))
            throw new ArgumentException("Endpoint execution item status must be terminal.", nameof(Status));
        return this;
    }
}

// Projects observed endpoint execution for the orchestrator's state machine.
public sealed record EndpointExecutionStatusSnapshot(
    EndpointOperationId OperationId,
    EndpointIdentity SourceEndpointId,
    EndpointIdentity DestinationEndpointId,
    string RunId,
    string ActionId,
    EndpointExecutionStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    EndpointFailureClassification? Failure = null,
    string? StagedPayloadPath = null,
    string? FinalDestinationPath = null,
    string? ExpectedChecksum = null,
    string? ActualChecksum = null,
    string? ChecksumAlgorithm = null,
    long? FinalSizeBytes = null,
    long BytesProcessed = 0,
    long? TotalBytesExpected = null,
    IReadOnlyList<EndpointExecutionItemStatus>? Items = null,
    string? CurrentActionId = null,
    RelativeFilePath? CurrentRelativePath = null)
{
    public bool RecoveredInterruptedRequest { get; init; }

    public static EndpointExecutionStatusSnapshot Queued(
        EndpointOperationId OperationId,
        EndpointIdentity SourceEndpointId,
        EndpointIdentity DestinationEndpointId,
        string RunId,
        string ActionId,
        DateTimeOffset CreatedAt) =>
        new(
            OperationId,
            SourceEndpointId,
            DestinationEndpointId,
            RunId,
            ActionId,
            EndpointExecutionStatus.Queued,
            CreatedAt,
            CreatedAt);

    public EndpointExecutionStatusSnapshot TransitionTo(
        EndpointExecutionStatus nextStatus,
        DateTimeOffset updatedAt,
        EndpointFailureClassification? failure = null)
    {
        if (!EndpointExecutionStatusRules.CanTransition(Status, nextStatus))
        {
            throw new InvalidOperationException(
                $"Endpoint execution cannot transition from '{Status}' to '{nextStatus}'.");
        }

        return this with
        {
            Status = nextStatus,
            UpdatedAt = updatedAt,
            Failure = failure
        };
    }
}

// Checks the direction and enum values shared by the source and destination execution contracts.
internal static class EndpointExecutionValidation
{
    public static void ValidateEnum<T>(T value, string parameterName)
        where T : struct, Enum
    {
        if (!Enum.IsDefined(value))
            throw new ArgumentOutOfRangeException(parameterName, value, $"{typeof(T).Name} value is not supported.");
    }

    public static void ValidateDirection(EndpointSide sourceSide, EndpointSide destinationSide)
    {
        ValidateEnum(sourceSide, nameof(sourceSide));
        ValidateEnum(destinationSide, nameof(destinationSide));
        if (sourceSide == destinationSide)
            throw new ArgumentException("SourceSide and DestinationSide must be different.");
    }
}
