namespace AegisSync.Application;

// A missing summary has no reliable position in the history. A readable plan can
// narrow its possible effects. An unreadable plan leaves the scope unknown.
public sealed record ReviewHistoryIndex(IReadOnlyList<JobSummary> Jobs, IReadOnlyList<SyncPlan?> MissingSummaries);

// Review needs complete evidence about possible intervening writes. The ordinary Jobs
// list is for display and may omit unreadable records.
public interface IReviewHistoryStore
{
    Task<ReviewHistoryIndex> ReadReviewHistoryAsync(CancellationToken cancellationToken);
    Task<JobMetadata> ReadMetadataAsync(string runId, CancellationToken cancellationToken);
    Task<JobHandle> LoadJobAsync(string runId, CancellationToken cancellationToken);
    Task<RunReport?> ReadPublishedReportAsync(JobHandle job, CancellationToken cancellationToken);
}
