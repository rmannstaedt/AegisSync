namespace AegisSync.Domain;

// Durable destination capacity held by a managed run until settlement.
public sealed record JobVolumeReservation(string VolumeKey, long Bytes);

// Physical root addresses observed before dispatch and used by later admissions.
public sealed record JobPathReservation(string SourceRoot, string DestinationRoot);

// Binds a signed operation to the endpoint that owns it, including for control delivery after restart.
public sealed record JobEndpointOperation(string OperationId, string EndpointId);

// Persists the approval and storage reservations that precede signed dispatch.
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
    // Control and progress observers route the approved buckets without loading the plan.
    public EndpointSide SourceSide { get; init; } = EndpointSide.Left;
    public IReadOnlyList<string> EndpointOperationIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<JobEndpointOperation> EndpointRoutes { get; init; } = [];
    public IReadOnlyList<JobVolumeReservation> VolumeReservations { get; init; } = [];
    public JobPathReservation? PathReservation { get; init; }

    public JobExecutionDispatchProof Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ProofId);
        if (CreatedAt == default)
            throw new ArgumentException("Dispatch proof creation time is required.", nameof(CreatedAt));
        if (!DestinationSpaceProofSatisfied)
            throw new InvalidOperationException("Destination-space proof is required before endpoint execution dispatch.");
        if (!PlanSafetyProofSatisfied)
            throw new InvalidOperationException("Plan safety proof is required before endpoint execution dispatch.");
        if (!Enum.IsDefined(SourceSide))
            throw new ArgumentOutOfRangeException(nameof(SourceSide));
        if (EndpointOperationIds is null || EndpointRoutes is null || VolumeReservations is null ||
            EndpointOperationIds.Any(id => id is null) || EndpointRoutes.Any(route => route is null) ||
            VolumeReservations.Any(volume => volume is null))
            throw new InvalidDataException("A dispatch proof collection or entry is missing.");
        foreach (var operationId in EndpointOperationIds)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
            EndpointOperationId.Parse(operationId);
        }
        if (EndpointRoutes.Count > 0 &&
            (!EndpointRoutes.Select(route => route.OperationId).SequenceEqual(EndpointOperationIds, StringComparer.Ordinal) ||
             EndpointOperationIds.Distinct(StringComparer.Ordinal).Count() != EndpointOperationIds.Count ||
             EndpointRoutes.Any(route => route.EndpointId is not (ManagedEndpointRoles.LeftId or ManagedEndpointRoles.RightId))))
            throw new InvalidDataException("The dispatch proof has invalid endpoint routes.");
        foreach (var volume in VolumeReservations)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(volume.VolumeKey);
            ArgumentOutOfRangeException.ThrowIfNegative(volume.Bytes);
        }
        if (PathReservation is { } paths)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(paths.SourceRoot);
            ArgumentException.ThrowIfNullOrWhiteSpace(paths.DestinationRoot);
        }

        return this;
    }
}
