namespace AegisSync.Domain;

// Append-only event capturing a per-action state transition.
// SR-JOB-002: state transitions are persisted so jobs can be reconstructed after restart.
public sealed record ActionEvent
{
    public required string ActionId { get; init; }
    public string? RelativePath { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public required ActionState FromState { get; init; }
    public required ActionState ToState { get; init; }

    // Human-readable summary of the transition. Shown in reports.
    public string? Message { get; init; }

    // Structured key/value fields for tooling. Replaces an earlier free-form "Detail" string
    // so that hashes, paths, and the like don't have to be parsed out of a delimited blob.
    public IReadOnlyDictionary<string, string>? Details { get; init; }
}
