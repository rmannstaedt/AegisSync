namespace AegisSync.Domain;

// schemaVersion "2" includes Status + LastUpdatedAt. Older v1 metadata is no longer read
// (ADR-013; backwards compatibility intentionally not preserved at this stage).
public sealed record JobMetadata
{
    public required string RunId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public string? ProfileId { get; init; }
    public string? DisplayName { get; init; }
    public string? FolderPairId { get; init; }
    public JobStatus Status { get; init; } = JobStatus.Created;
    public DateTimeOffset? LastUpdatedAt { get; init; }
    public int FailedActions { get; init; }
    public int VerificationFailedActions { get; init; }
    public JobExecutionDispatchProof? ExecutionDispatchProof { get; init; }
    public string SchemaVersion { get; init; } = "2";
}
