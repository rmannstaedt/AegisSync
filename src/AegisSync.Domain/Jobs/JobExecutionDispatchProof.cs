namespace AegisSync.Domain;

public sealed record JobExecutionDispatchProof
{
    public const string EndpointPreconditionedExecutorKind = "EndpointPreconditioned";

    public required string ProofId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required bool DestinationSpaceProofSatisfied { get; init; }
    public required bool PlanSafetyProofSatisfied { get; init; }
    public string? ExecutorKind { get; init; }
    public string? PlanRevision { get; init; }
    public string? SafetyAssessmentRevision { get; init; }
    public IReadOnlyList<string> EndpointOperationIds { get; init; } = Array.Empty<string>();

    public JobExecutionDispatchProof Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ProofId);
        if (CreatedAt == default)
            throw new ArgumentException("Dispatch proof creation time is required.", nameof(CreatedAt));
        if (!DestinationSpaceProofSatisfied)
            throw new InvalidOperationException("Destination-space proof is required before endpoint execution dispatch.");
        if (!PlanSafetyProofSatisfied)
            throw new InvalidOperationException("Plan safety proof is required before endpoint execution dispatch.");
        foreach (var operationId in EndpointOperationIds)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
            EndpointOperationId.Parse(operationId);
        }

        return this;
    }
}
