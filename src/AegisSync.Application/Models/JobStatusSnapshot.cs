namespace AegisSync.Application;

// Combines durable job lifecycle and projected action state at one observation.
public sealed record JobStatusSnapshot
{
    public required string RunId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required string JobFolder { get; init; }
    public required JobStatus Status { get; init; }
    public required int TotalActions { get; init; }
    public required int Approved { get; init; }
    public required int CopyingToStaging { get; init; }
    public required int DestinationVerifying { get; init; }
    public required int Finalizing { get; init; }
    public required int Finalized { get; init; }
    public required int Skipped { get; init; }
    public required int Failed { get; init; }
    public required int VerificationFailed { get; init; }
    public required bool IsComplete { get; init; }
}
