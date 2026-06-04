namespace AegisSync.Domain;

public sealed record JobExecutionDispatchProof
{
    public const string EndpointPreconditionedExecutorKind = "EndpointPreconditioned";
    public const string CompatibilityExecutorKind = "Compatibility";

    public required string ProofId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required bool DestinationSpaceProofSatisfied { get; init; }
    public required bool PlanSafetyProofSatisfied { get; init; }
    public string? ExecutorKind { get; init; }

    public JobExecutionDispatchProof Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ProofId);
        if (CreatedAt == default)
            throw new ArgumentException("Dispatch proof creation time is required.", nameof(CreatedAt));
        if (!DestinationSpaceProofSatisfied)
            throw new InvalidOperationException("Destination-space proof is required before endpoint execution dispatch.");
        if (!PlanSafetyProofSatisfied)
            throw new InvalidOperationException("Plan safety proof is required before endpoint execution dispatch.");

        return this;
    }
}
