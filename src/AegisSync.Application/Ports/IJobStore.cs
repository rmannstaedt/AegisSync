namespace AegisSync.Application;

// Persist the approved recovery policy and any earlier interruption atomically with the new job.
public sealed record JobRecoveryContext(int Hours, DateTimeOffset? InterruptedAt = null, bool RejectedBeforeDispatch = false, WaitLimits? Waits = null);

// Called only under the run writer lease for a continuously active Orchestrator.
public interface IRunActivityCheckpoint
{
    Task CheckpointAsync(string runId, CancellationToken ct);
    Task RecordResumptionAsync(string runId, DateTimeOffset interruption, CancellationToken ct);
}

// Display reads may omit unavailable records. Never use a display list to authorize work.
public interface IJobReader : IJobProgressReader
{
    Task<JobHandle> LoadJobAsync(
        string runId,
        CancellationToken cancellationToken = default);

    async Task<JobMetadata> ReadMetadataAsync(string runId, CancellationToken cancellationToken) =>
        (await LoadJobAsync(runId, cancellationToken)).Metadata;

    Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default);
}

// Complete active inventory for maintenance and exclusive ownership decisions.
public interface IActiveJobInventory
{
    /// <summary>Missing or unreadable status for any known run must block the caller.</summary>
    Task<IReadOnlyList<JobSummary>> InspectActiveJobsAsync(CancellationToken cancellationToken);
}

// Admission probes must include jobs that completed during the free-space check.
public interface IReservationInventory : IActiveJobInventory
{
    Task<JobHandle> LoadJobAsync(string runId, CancellationToken cancellationToken = default);
    Task<JobMetadata> ReadMetadataAsync(string runId, CancellationToken cancellationToken);
    Task<IReadOnlyList<JobSummary>> InspectReservationsAsync(DateTimeOffset observedAt, CancellationToken ct);
}

// A contention signal from a reservation probe is retried outside the admission gate.
public interface IReservationSource
{
    IReservationInventory ReservationProbe { get; }
}

// Progress observations are optional telemetry. Missing observations cannot authorize publication.
public interface IJobProgressReader
{
    Task<JobProgressCheckpoint?> ReadProgressAsync(string runId, CancellationToken cancellationToken = default) =>
        Task.FromResult<JobProgressCheckpoint?>(null);
}

// Publishes revision-bound data under the caller's exclusive writer lease.
public interface IJobPublicationStore : IJobProgressReader
{
    /// <summary>Durably save pending completion before report writes and publish only their matching revision.</summary>
    Task WriteCompletionAsync(
        JobHandle job,
        JobCompletion completion,
        JobActionFailureSummary? publishedOutcome,
        CancellationToken cancellationToken);

    /// <summary>Write the supplied revision with the states. Dropping the revision breaks recovery.</summary>
    Task WriteCurrentStateAsync(
        JobHandle job, IReadOnlyList<ActionCurrentState> states, Guid? revision, CancellationToken cancellationToken);

    Task WriteReportAsync(
        JobHandle job,
        string reportFileName,
        string content,
        CancellationToken cancellationToken = default);

    Task WriteReportAsync(JobHandle job, string reportFileName, RunReport report,
        IRunReportWriter writer, CancellationToken cancellationToken) =>
        WriteReportAsync(job, reportFileName, writer.Render(report), cancellationToken);
}

// Running an existing job does not require the ability to create another one.
public interface IJobRunStore : IJobReader, IJobPublicationStore
{
    /// <summary>Exclude competing writers until disposal. Only confirmed contention can return null.</summary>
    Task<IAsyncDisposable?> TryAcquireRunWriterAsync(string runId, CancellationToken cancellationToken);

    // Persist a lifecycle transition. Updates LastUpdatedAt as a side effect.
    Task UpdateStatusAsync(
        JobHandle job,
        JobStatus status,
        CancellationToken cancellationToken = default);
}

// Diagnostics and admission can also create a run from a validated plan.
public interface IJobExecutionStore : IJobRunStore
{
    Task<JobHandle> CreateJobAsync(
        SyncPlan plan,
        string? profileId = null,
        string? displayName = null,
        CancellationToken cancellationToken = default,
        string? folderPairId = null,
        JobExecutionDispatchProof? dispatchProof = null,
        JobRecoveryContext? recovery = null);

    // Diagnostic runs can be discovered without authorizing any Orchestrator work.
    Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default);
}

// A submitting writer must observe reservations before creating new work.
public interface IJobSubmissionStore : IJobExecutionStore, IReservationSource { }

// Recovery requires complete inventory and durable interruption recording.
public interface IJobRecoveryStore : IJobRunStore, IActiveJobInventory, IRunActivityCheckpoint
{
    /// <summary>Preserve the earliest interruption for this episode until genuine resumption.</summary>
    Task RecordOrchestratorInterruptionAsync(string runId, CancellationToken cancellationToken);

    // Optional telemetry does not establish completion or reset the interruption window.
    Task ObserveEndpointTimingAsync(
        string runId, EndpointWorkerTiming? copy, EndpointWorkerTiming? verify, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

// Published reports are opened independently of any writer capability.
public interface IJobReportReader : IJobReader
{
    /// <summary>Open the Markdown for the published completion revision. The caller owns the stream.</summary>
    Task<Stream?> OpenPublishedMarkdownAsync(string runId, CancellationToken cancellationToken);
}

// The externally visible cursor is an opaque byte position for one journal.
public interface IJobEventPageReader
{
    /// <summary>Read complete records. Return reset at zero for stale or unaligned positions.</summary>
    Task<ActionEventPage> ReadEventPageAsync(
        string runId, long position, int limit, CancellationToken cancellationToken = default);
}

// One physical adapter supplies both service and diagnostic capabilities in their separate roots.
public interface IJobStore : IJobSubmissionStore, IJobRecoveryStore, IJobReportReader, IJobEventPageReader { }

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
    string? JobDefinitionId = null,
    string? FolderPairId = null);

// Collects job action failure totals for callers that need an overview.
public sealed record JobActionFailureSummary(
    int FailedActions,
    int VerificationFailedActions)
{
    public static JobActionFailureSummary None { get; } = new(0, 0);

    public static JobActionFailureSummary From(RunReportSummary summary) =>
        new(summary.Failed, summary.VerificationFailed);
}
