namespace AegisSync.Domain;

public enum EndpointResultStatus
{
    Succeeded,
    Failed,
    Rejected      // endpoint policy rejection, authorization failure, precondition failure, or other refusal before I/O
}

// SR-ENDPOINT-005: result artifacts are durable. Written under
// `<endpoint-jobs>/completed/<runId>/<actionId>/result.json` on success.
public sealed record EndpointResult
{
    public string SchemaVersion { get; init; } = "1";
    public required string RunId { get; init; }
    public required string ActionId { get; init; }
    public required EndpointResultStatus Status { get; init; }
    public required DateTimeOffset CompletedAt { get; init; }
    public string? ExpectedChecksum { get; init; }
    public string? ActualChecksum { get; init; }
    public long? FinalSizeBytes { get; init; }
    public string? Message { get; init; }
}
