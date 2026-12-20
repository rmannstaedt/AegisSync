namespace AegisSync.Domain;

// Names the orchestrator expected to authorize work in a paired deployment.
public sealed record OrchestratorIdentity
{
    public string Value { get; }

    private OrchestratorIdentity(string value) => Value = value;

    public static OrchestratorIdentity Parse(string value) =>
        new(TopologyIdentifier.Normalize(value, nameof(value)));

    public override string ToString() => Value;
}

// Names the recipient and owner of an endpoint operation.
public sealed record EndpointIdentity
{
    public string Value { get; }

    private EndpointIdentity(string value) => Value = value;

    public static EndpointIdentity Parse(string value) =>
        new(TopologyIdentifier.Normalize(value, nameof(value)));

    public override string ToString() => Value;
}

// Names the work spool artifacts that belong to one endpoint operation.
public sealed record EndpointOperationId
{
    public string Value { get; }

    private EndpointOperationId(string value) => Value = value;

    public static EndpointOperationId Parse(string value) =>
        new(TopologyIdentifier.Normalize(value, nameof(value)));

    public override string ToString() => Value;
}

// Defines the direction values for endpoint.
public enum EndpointSide
{
    Left,
    Right
}

// Defines the endpoint capability choices understood by the workflow.
public enum EndpointCapability
{
    FileStats,
    EnumerateFiles,
    HashFiles,
    ReadSourceFiles,
    WriteDestinationStaging,
    VerifyStagedPayload,
    FinalizeDestination,
    ReportProgress
}

// Defines the recognized kinds for endpoint operation.
public enum EndpointOperationKind
{
    FileStats,
    EnumerateAndHash,
    SourceTransfer,
    SourceTransferBatch,
    DestinationVerifyFinalize,
    DestinationVerifyFinalizeBatch,
    CancelOperation,
    MirrorSourceCheck,
    MirrorDestinationApply
}

// Defines the lifecycle states for endpoint operation.
public enum EndpointOperationStatus
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled,
    Rejected
}

// Defines the endpoint operation transitions that observers can apply.
public static class EndpointOperationStatusRules
{
    public static bool IsTerminal(EndpointOperationStatus status) =>
        status is EndpointOperationStatus.Succeeded
            or EndpointOperationStatus.Failed
            or EndpointOperationStatus.Cancelled
            or EndpointOperationStatus.Rejected;

    public static bool CanTransition(EndpointOperationStatus from, EndpointOperationStatus to)
    {
        if (from == to)
            return true;

        if (IsTerminal(from))
            return false;

        return from switch
        {
            EndpointOperationStatus.Queued => to is EndpointOperationStatus.Running
                or EndpointOperationStatus.Cancelled
                or EndpointOperationStatus.Failed
                or EndpointOperationStatus.Rejected,
            EndpointOperationStatus.Running => IsTerminal(to),
            _ => false
        };
    }
}

// Defines the states for endpoint availability.
public enum EndpointAvailabilityState
{
    Unknown,
    Available,
    Unavailable,
    Failed,
    InvalidOrUntrusted
}

// Defines the recognized kinds for endpoint failure.
public enum EndpointFailureKind
{
    EndpointUnavailable,
    EndpointReturnedError,
    InvalidOrUntrustedResponse,
    UnsupportedOperation,
    PathPolicyRejected,
    Cancelled,
    ClaimedRequestRecovered,
    FinalizationAmbiguous,
    PayloadVerificationFailed,
    FileLocked
}

// Carries a typed endpoint failure and the diagnostic message presented to the caller.
public sealed record EndpointFailureClassification(EndpointFailureKind Kind, string Message);

// Describes whether the orchestrator can reach a configured endpoint spool.
public sealed record EndpointAvailability(
    EndpointIdentity EndpointId,
    EndpointAvailabilityState State,
    EndpointFailureClassification? Failure)
{
    public bool CanAcceptWork => State == EndpointAvailabilityState.Available;

    public static EndpointAvailability Available(EndpointIdentity endpointId) =>
        new(endpointId, EndpointAvailabilityState.Available, null);

    public static EndpointAvailability Unavailable(EndpointIdentity endpointId, string message) =>
        new(
            endpointId,
            EndpointAvailabilityState.Unavailable,
            new EndpointFailureClassification(EndpointFailureKind.EndpointUnavailable, message));

    public static EndpointAvailability ExplicitFailure(EndpointIdentity endpointId, string message) =>
        new(
            endpointId,
            EndpointAvailabilityState.Failed,
            new EndpointFailureClassification(EndpointFailureKind.EndpointReturnedError, message));

    public static EndpointAvailability InvalidOrUntrustedResponse(EndpointIdentity endpointId, string message) =>
        new(
            endpointId,
            EndpointAvailabilityState.InvalidOrUntrusted,
            new EndpointFailureClassification(EndpointFailureKind.InvalidOrUntrustedResponse, message));
}

// Applies the shared identifier constraints used by endpoint and orchestrator value types.
internal static class TopologyIdentifier
{
    public static string Normalize(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);

        var normalized = value.Trim();
        if (normalized is "." or ".." ||
            normalized.IndexOfAny(['/', '\\', ':']) >= 0 ||
            normalized.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException(
                "Topology identifiers must be safe single artifact path segments.",
                parameterName);
        }

        return normalized;
    }
}
