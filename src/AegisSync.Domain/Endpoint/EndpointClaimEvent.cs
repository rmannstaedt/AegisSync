namespace AegisSync.Domain;

// One row in the per-claim endpoint event log.
// AbandonReason is populated only when Kind == EndpointEventKind.Abandoned.
public sealed record EndpointClaimEvent
{
    public required string RunId { get; init; }
    public required string ActionId { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public required EndpointEventKind Kind { get; init; }
    public string? Message { get; init; }
    public AbandonReason? Reason { get; init; }
    public IReadOnlyDictionary<string, string>? Details { get; init; }
}
