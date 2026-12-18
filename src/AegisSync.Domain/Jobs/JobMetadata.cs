namespace AegisSync.Domain;

// schemaVersion "2" includes Status + LastUpdatedAt. Older v1 metadata is no longer read
// (ADR-013; backwards compatibility intentionally not preserved at this stage).
public sealed record JobMetadata
{
    public required string RunId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public string? ProfileId { get; init; }
    public string? JobDefinitionId { get; init; }
    public string? DisplayName { get; init; }
    public string? FolderPairId { get; init; }
    public JobStatus Status { get; init; } = JobStatus.Created;
    public JobOwner Owner { get; init; } = JobOwner.Orchestrator;
    public DateTimeOffset? LastUpdatedAt { get; init; }
    public int FailedActions { get; init; }
    public int VerificationFailedActions { get; init; }
    public int PlannedActions { get; init; }
    public bool OrchestratorExecutionInterrupted { get; init; }
    public DateTimeOffset? InterruptedAt { get; init; }
    public int RecoveryHours { get; init; } = AutomaticRecovery.DefaultHours;
    public WaitLimits Waits { get; init; } = WaitLimits.Defaults;
    public bool RejectedBeforeDispatch { get; init; }
    public JobExecutionDispatchProof? ExecutionDispatchProof { get; init; }
    public JobCompletion? PendingCompletion { get; init; }
    public JobCompletion? DisputedCompletion { get; init; }
    public Guid? CompletionRevision { get; init; }
    public string? SettlementEvidence { get; init; }
    public RunReportSummary? CompletionSummary { get; init; }
    public string SchemaVersion { get; init; } = "2";
}

// Binds the terminal outcome and publication time to a report revision.
// SupersedesRevision identifies the first disputed decision, including across diagnostic retries.
public sealed record JobCompletion(
    Guid Revision, JobStatus Status, DateTimeOffset RecordedAt,
    string? BaselineGeneration = null, string? BaselineFailure = null, string? UnverifiedReason = null,
    Guid? SupersedesRevision = null, string? EvidenceRevision = null, string? SnapshotRevision = null,
    RunReportSummary? Summary = null);

// Identifies the runtime responsible for a durable job's execution and recovery.
public enum JobOwner
{
    Unspecified,
    Orchestrator,
    Diagnostic
}
