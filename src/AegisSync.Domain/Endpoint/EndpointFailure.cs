namespace AegisSync.Domain;

// SR-STAGE-007: failed payloads are preserved with structured metadata.
// Written to `<endpoint-jobs>/failed/<runId>/<actionId>/failure.json`,
// optionally alongside the failed staged payload as `payload.aegissync-failed`.
public sealed record EndpointFailure
{
    public string SchemaVersion { get; init; } = "1";
    public required string RunId { get; init; }
    public required string ActionId { get; init; }
    public required string FailureStage { get; init; }   // e.g. "EndpointHashMismatch", "EndpointPolicyRejected"
    public required DateTimeOffset RecordedAt { get; init; }
    public string? ExpectedChecksum { get; init; }
    public string? ActualChecksum { get; init; }
    public long? ExpectedSizeBytes { get; init; }
    public long? ActualSizeBytes { get; init; }
    public string? Message { get; init; }
    public string? FinalDestinationPath { get; init; }
}
