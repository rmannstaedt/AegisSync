namespace AegisSync.Domain;

// Compact snapshot of an action's current state, reconstructed from the event log.
public sealed record ActionCurrentState
{
    public required string ActionId { get; init; }
    public required ActionState State { get; init; }
    public DateTimeOffset? LastTransitionAt { get; init; }
    public string? LastMessage { get; init; }
    public TransferProof? TransferProof { get; init; }
}
