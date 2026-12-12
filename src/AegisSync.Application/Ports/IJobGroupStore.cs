namespace AegisSync.Application;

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
}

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

public sealed record JobGroupAdmission(JobGroupRecord Group, bool IsCommitted);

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
    string? JobDefinitionId = null);

public sealed record QueuedJobProgress(PhaseBacklog Backlog, PerformanceHistoryKey? HistoryKey)
{
    public JobExecutionProgressDto ToProgress(DateTimeOffset now, PerformanceHistoryRecord? history)
    {
        var phase = new JobPhaseCheckpoint(Backlog.Bytes, 0, 0, null, Backlog: Backlog);
        return new JobProgressCheckpoint(JobProgressCheckpoint.CurrentVersion, 0, 0, [], "",
            phase, phase, LastSampleAt: null, UseAdaptiveEta: history is null || history.AdaptiveTiming is not null)
            .ToProgress(now, history);
    }
}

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
        return statuses.Any(s => s == JobStatus.Cancelled) ? JobStatus.Cancelled : JobStatus.Completed;
    }
}
