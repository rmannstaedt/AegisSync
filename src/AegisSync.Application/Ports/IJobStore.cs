namespace AegisSync.Application;

// Persist the approved recovery policy and any earlier interruption atomically with the new job.
public sealed record JobRecoveryContext(int Hours, DateTimeOffset? InterruptedAt = null, bool RejectedBeforeDispatch = false, WaitLimits? Waits = null);

// Called only under the run writer lease for a continuously active Orchestrator.
public interface IRunActivityCheckpoint
{
    Task CheckpointAsync(string runId, CancellationToken ct);
    Task RecordResumptionAsync(string runId, DateTimeOffset interruption, CancellationToken ct);
}

// Owns run storage, the exclusive writer lease and publication of durable terminal outcomes.
public interface IJobStore
{
    // Reads under the shared admission gate may signal contention for retry outside the gate.
    IJobStore ReservationProbe => this;

    Task<JobProgressCheckpoint?> ReadProgressAsync(string runId, CancellationToken cancellationToken = default) =>
        Task.FromResult<JobProgressCheckpoint?>(null);

    Task ObserveEndpointTimingAsync(
        string runId, EndpointWorkerTiming? copy, EndpointWorkerTiming? verify, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    async Task<ActionEventPage> ReadEventPageAsync(
        string runId, long position, int limit, CancellationToken cancellationToken = default)
    {
        var job = await LoadJobAsync(runId, cancellationToken);
        return await job.EventLog.ReadPageAsync(position, limit, cancellationToken);
    }

    Task<JobHandle> CreateJobAsync(
        SyncPlan plan,
        string? profileId = null,
        string? displayName = null,
        CancellationToken cancellationToken = default,
        string? folderPairId = null,
        JobExecutionDispatchProof? dispatchProof = null,
        JobRecoveryContext? recovery = null);

    Task<JobHandle> LoadJobAsync(
        string runId,
        CancellationToken cancellationToken = default);

    async Task<JobMetadata> ReadMetadataAsync(string runId, CancellationToken cancellationToken) =>
        (await LoadJobAsync(runId, cancellationToken)).Metadata;

    Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default);

    // Includes settlements after the capacity probe. A display listing may silently omit unreadable jobs.
    Task<IReadOnlyList<JobSummary>> InspectReservationsAsync(DateTimeOffset observedAt, CancellationToken ct) =>
        throw new NotSupportedException("Admission requires complete reservation inspection.");

    // Only jobs whose Status is not terminal. Used by orchestrator startup recovery.
    Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default);

    // Maintenance must surface unreadable records instead of skipping them as a display list can.
    Task<IReadOnlyList<JobSummary>> InspectActiveJobsAsync(CancellationToken cancellationToken) =>
        ListNonTerminalJobsAsync(cancellationToken);

    Task<IAsyncDisposable?> TryAcquireRunWriterAsync(string runId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Orchestrator execution requires a durable run writer.");

    // Called under the run writer lease when a new Orchestrator process takes over an active run.
    Task RecordOrchestratorInterruptionAsync(string runId, CancellationToken cancellationToken) => Task.CompletedTask;

    Task WriteCompletionAsync(
        JobHandle job,
        JobCompletion completion,
        JobActionFailureSummary? publishedOutcome,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("Orchestrator execution requires durable completion.");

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

    Task WriteCurrentStateAsync(
        JobHandle job, IReadOnlyList<ActionCurrentState> states, Guid? revision, CancellationToken cancellationToken) =>
        WriteCurrentStateAsync(job, states, cancellationToken);

    Task WriteReportAsync(
        JobHandle job,
        string reportFileName,
        string content,
        CancellationToken cancellationToken = default);

    Task WriteReportAsync(JobHandle job, string reportFileName, RunReport report,
        IRunReportWriter writer, CancellationToken cancellationToken) =>
        WriteReportAsync(job, reportFileName, writer.Render(report), cancellationToken);

    /// <summary>Open the Markdown for the published completion revision. The caller owns the stream.</summary>
    Task<Stream?> OpenPublishedMarkdownAsync(string runId, CancellationToken cancellationToken) =>
        Task.FromResult<Stream?>(null);

    Task<RunReport?> ReadPublishedReportAsync(JobHandle job, CancellationToken cancellationToken) =>
        Task.FromResult<RunReport?>(null);
}

// Keeps a run's reviewed plan, metadata and event writer together for its execution lifetime.
public sealed class JobHandle
{
    public required string RunId { get; init; }
    public required string JobFolder { get; init; }
    public required JobMetadata Metadata { get; init; }
    public required SyncPlan Plan { get; init; }
    public required IActionEventLog EventLog { get; init; }
}

// Collects job totals for callers that need an overview.
public sealed record JobSummary(
    string RunId,
    DateTimeOffset CreatedAt,
    string JobFolder,
    JobStatus Status,
    DateTimeOffset? LastUpdatedAt = null,
    string? DisplayName = null,
    string? JobDefinitionName = null,
    int FailedActions = 0,
    int VerificationFailedActions = 0,
    JobOwner Owner = JobOwner.Orchestrator,
    string? JobDefinitionId = null);

// Collects job action failure totals for callers that need an overview.
public sealed record JobActionFailureSummary(
    int FailedActions,
    int VerificationFailedActions)
{
    public static JobActionFailureSummary None { get; } = new(0, 0);

    public static JobActionFailureSummary From(RunReportSummary summary) =>
        new(summary.Failed, summary.VerificationFailed);
}
