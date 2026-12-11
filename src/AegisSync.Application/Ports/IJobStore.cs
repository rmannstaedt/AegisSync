namespace AegisSync.Application;

public interface IJobStore
{
    Task<JobHandle> CreateJobAsync(
        SyncPlan plan,
        string? profileId = null,
        string? displayName = null,
        CancellationToken cancellationToken = default,
        string? folderPairId = null);

    Task<JobHandle> LoadJobAsync(
        string runId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default);

    // Only jobs whose Status is not terminal. Used by orchestrator startup recovery.
    Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default);

    // Persist a lifecycle transition. Updates LastUpdatedAt as a side effect.
    Task UpdateStatusAsync(
        JobHandle job,
        JobStatus status,
        CancellationToken cancellationToken = default);

    Task UpdateStatusAsync(
        JobHandle job,
        JobStatus status,
        JobActionFailureSummary failureSummary,
        CancellationToken cancellationToken = default) =>
        UpdateStatusAsync(job, status, cancellationToken);

    Task UpdateExecutionDispatchProofAsync(
        JobHandle job,
        JobExecutionDispatchProof proof,
        CancellationToken cancellationToken = default);

    Task WriteCurrentStateAsync(
        JobHandle job,
        IReadOnlyList<ActionCurrentState> states,
        CancellationToken cancellationToken = default);

    Task WriteReportAsync(
        JobHandle job,
        string reportFileName,
        string content,
        CancellationToken cancellationToken = default);
}

public sealed class JobHandle
{
    public required string RunId { get; init; }
    public required string JobFolder { get; init; }
    public required JobMetadata Metadata { get; init; }
    public required SyncPlan Plan { get; init; }
    public required IActionEventLog EventLog { get; init; }
}

public sealed record JobSummary(
    string RunId,
    DateTimeOffset CreatedAt,
    string JobFolder,
    JobStatus Status,
    DateTimeOffset? LastUpdatedAt = null,
    string? DisplayName = null,
    string? JobDefinitionName = null,
    int FailedActions = 0,
    int VerificationFailedActions = 0);

public sealed record JobActionFailureSummary(
    int FailedActions,
    int VerificationFailedActions)
{
    public static JobActionFailureSummary None { get; } = new(0, 0);

    public static JobActionFailureSummary From(RunReportSummary summary) =>
        new(summary.Failed, summary.VerificationFailed);
}
