namespace AegisSync.Application;

public sealed record EndpointExecutionDispatchPreconditions(
    bool DestinationSpaceProofSatisfied,
    bool PlanSafetyProofSatisfied,
    string? ProofId = null)
{
    public EndpointExecutionDispatchPreconditions Validate()
    {
        if (!DestinationSpaceProofSatisfied)
            throw new InvalidOperationException("Destination-space proof is required before endpoint execution dispatch.");
        if (!PlanSafetyProofSatisfied)
            throw new InvalidOperationException("Plan safety proof is required before endpoint execution dispatch.");

        return this;
    }
}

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

public sealed record EndpointSourcePushRequest(
    EndpointOperationId OperationId,
    EndpointIdentity SourceEndpointId,
    EndpointIdentity DestinationEndpointId,
    string RunId,
    string ActionId,
    RelativeFilePath RelativePath,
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
        ArgumentException.ThrowIfNullOrWhiteSpace(SourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(DestinationStagedPayloadPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(FinalDestinationPath);
        EndpointExecutionValidation.ValidateEnum(FinalizationMode, nameof(FinalizationMode));

        PlanProof.Validate();
        DispatchPreconditions.Validate();
        return this;
    }
}

public sealed record EndpointDestinationVerifyFinalizeRequest(
    EndpointOperationId OperationId,
    EndpointIdentity SourceEndpointId,
    EndpointIdentity DestinationEndpointId,
    string RunId,
    string ActionId,
    RelativeFilePath RelativePath,
    string StagedPayloadPath,
    string FinalDestinationPath,
    long ExpectedSizeBytes,
    string ExpectedChecksum,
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
    Rejected
}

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
    long? TotalBytesExpected = null)
{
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

internal static class EndpointExecutionValidation
{
    public static void ValidateEnum<T>(T value, string parameterName)
        where T : struct, Enum
    {
        if (!Enum.IsDefined(value))
            throw new ArgumentOutOfRangeException(parameterName, value, $"{typeof(T).Name} value is not supported.");
    }
}
