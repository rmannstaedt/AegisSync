namespace AegisSync.Application;

// Persists committed job groups and admission receipts used to recover retries and child membership.
public interface IJobGroupStore
{
    Task<JobGroupAdmission?> FindAdmissionAsync(string groupId, CancellationToken cancellationToken = default);

    Task<JobGroupRecord> PrepareAdmissionAsync(
        string groupId,
        string fingerprint,
        IReadOnlyList<JobGroupChildRecord> children,
        CancellationToken cancellationToken = default);

    Task CommitAdmissionAsync(string groupId, CancellationToken cancellationToken = default);

    Task<JobGroupRecord> LoadAsync(
        string groupId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<JobGroupRecord>> ListAsync(CancellationToken cancellationToken = default);

    Task RecordFailureAsync(SubmissionFailure failure, CancellationToken ct);
    Task<SubmissionFailure?> ReadFailureAsync(string runId, CancellationToken ct);
    Task<IReadOnlyList<SubmissionFailure>> ListFailuresAsync(CancellationToken ct);
}

// A failed admission may have no job folder. Retain the reason for the lifetime of Jobs history.
public sealed record SubmissionFailure(string RunId, DateTimeOffset FailedAt, string Message,
    string? DisplayName = null, string? Definition = null, string? DefinitionId = null);

// Stores committed run membership and its admission identity for deduplication and recovery.
public sealed record JobGroupRecord(
    string GroupId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUpdatedAt,
    string GroupFolder,
    IReadOnlyList<JobGroupChildRecord> Children,
    string AdmissionFingerprint)
{
    public const string SingleSubmissionPrefix = "single-";
    public bool IsSingleSubmission => GroupId.StartsWith(SingleSubmissionPrefix, StringComparison.Ordinal);
}

// Represents a prepared group and the identity used to commit or retry its admission.
public sealed record JobGroupAdmission(JobGroupRecord Group, bool IsCommitted);

// Identifies one child run and the exact plan associated with its queued work.
public sealed record JobGroupChildRecord(
    string RunId,
    string PlanPath,
    string? FolderPairId,
    string? DisplayName,
    string? JobDefinitionName,
    string? JobName,
    string PlanRevision,
    string? SafetyAssessmentRevision,
    QueuedJobProgress? QueuedProgress = null,
    string? JobDefinitionId = null)
{
    public int RecoveryHours { get; init; } = AutomaticRecovery.DefaultHours;
    public WaitLimits Waits { get; init; } = WaitLimits.Defaults;
}

// Carries approved work totals before a child job has published its own progress.
public sealed record QueuedJobProgress(PhaseBacklog Backlog, PerformanceHistoryKey? HistoryKey)
{
    public JobExecutionProgressDto ToProgress(DateTimeOffset now, PerformanceHistoryRecord? history)
    {
        var phase = new JobPhaseCheckpoint(Backlog.Bytes, 0, 0, null, Backlog: Backlog);
        return new JobProgressCheckpoint(JobProgressCheckpoint.CurrentVersion, 0, 0, [], [],
            phase, phase, LastSampleAt: null, UseAdaptiveEta: history is null || history.AdaptiveTiming is not null)
            .ToProgress(now, history);
    }
}

// Derives a group lifecycle status from its children, including pending and failed work.
public static class JobGroupStatus
{
    public static JobStatus Aggregate(IEnumerable<JobStatus> childStatuses)
    {
        var statuses = childStatuses.ToArray();
        if (statuses.Length == 0)
            return JobStatus.Created;
        if (statuses.Any(s => !JobStatuses.IsTerminal(s)))
            return statuses.Any(s => s == JobStatus.Running) ? JobStatus.Running : JobStatus.Created;
        if (statuses.Any(s => s == JobStatus.Failed))
            return JobStatus.Failed;
        if (statuses.Contains(JobStatus.Unverified))
            return JobStatus.Unverified;
        return statuses.Any(s => s == JobStatus.Cancelled) ? JobStatus.Cancelled : JobStatus.Completed;
    }
}
