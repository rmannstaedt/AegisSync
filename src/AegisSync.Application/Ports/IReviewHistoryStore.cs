namespace AegisSync.Application;

public sealed record ReviewHistoryQuery(TwoWayPairBinding Binding,
    EndpointPathNamespaces EndpointPaths, IReadOnlySet<RelativeFilePath> Differences);

// Preserve these fields even if a different field prevents reading a full summary.
public sealed record ReviewHistoryClaim(
    string? JobDefinitionId, string? FolderPairId, string? DispatchRevision,
    bool HasDispatch, bool HasPublication, bool RejectedBeforeDispatch)
{
    // Labels and roots in job.json and plan.json can both be damaged. Require
    // independent evidence before excluding a published or dispatched run.
    public bool RequiresCorroboration(TwoWayPairBinding binding) =>
        (HasDispatch || HasPublication) &&
        (JobDefinitionId != binding.JobDefinitionId || FolderPairId != binding.FolderPairId);
}

// A readable, run-bound plan can limit uncertainty to its writes. Null means unknown scope.
public sealed record ReviewHistoryGap(
    SyncPlan? Plan, ReviewHistoryClaim? Claim = null, RunReport? ScopeReport = null,
    JobMetadata? Metadata = null, bool ComparableLeft = false, bool ComparableRight = false)
{
    internal bool ConfirmsIdentity(JobSummary job) =>
        Plan is { } plan && plan.RunIdCandidate == job.RunId && plan.GeneratedAt <= job.CreatedAt &&
        job.LastUpdatedAt >= job.CreatedAt && plan.JobDefinitionId == job.JobDefinitionId &&
        plan.ReviewedFolderPairId == job.FolderPairId &&
        PlanExecutionAdmission.CheckRevision(plan, Claim?.DispatchRevision) is null;
}

// Review needs complete evidence about possible intervening writes. The ordinary Jobs
// list is for display and may omit unreadable records.
public interface IReviewHistoryStore
{
    Task<ReviewHistoryIndex> ReadReviewHistoryAsync(ReviewHistoryQuery query, CancellationToken cancellationToken);
    Task<JobMetadata> ReadMetadataAsync(string runId, CancellationToken cancellationToken);
    Task<JobHandle> LoadJobAsync(string runId, CancellationToken cancellationToken);
    Task<RunReport?> ReadPublishedReportAsync(JobHandle job, CancellationToken cancellationToken);
}
