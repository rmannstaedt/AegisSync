namespace AegisSync.Domain;

// Append-only event capturing a per-action state transition.
// SR-JOB-002: state transitions are persisted so jobs can be reconstructed after restart.
public sealed record ActionEvent
{
    public required string ActionId { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public required ActionState FromState { get; init; }
    public required ActionState ToState { get; init; }
    public string? Message { get; init; }
    public string? Detail { get; init; }
}
