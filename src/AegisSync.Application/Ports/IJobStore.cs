namespace AegisSync.Application;

public interface IJobStore
{
    Task<JobHandle> CreateJobAsync(
        SyncPlan plan,
        string? profileId = null,
        CancellationToken cancellationToken = default);

    Task<JobHandle> LoadJobAsync(
        string runId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default);

    // Phase 7: only jobs whose Status is not Completed. Used by master-host startup recovery.
    Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default);

    // Phase 7: persist a lifecycle transition (Created → Running → Completed). Updates
    // LastUpdatedAt as a side effect.
    Task UpdateStatusAsync(
        JobHandle job,
        JobStatus status,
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

public sealed record JobSummary(string RunId, DateTimeOffset CreatedAt, string JobFolder, JobStatus Status);
