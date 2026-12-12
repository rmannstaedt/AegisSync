namespace AegisSync.Application;

// Stores historical measurements used to seed estimates for related runs.
public sealed record PerformanceHistoryRecord(
    int SchemaVersion,
    PerformanceHistoryKey Key,
    int SampleCount,
    DateTimeOffset LastUpdatedUtc,
    string? LastRunId,
    double? CopyThroughputBytesPerSecondEma,
    double? VerifyThroughputBytesPerSecondEma,
    double? ActionOverheadSecondsEma,
    double? FinalizationOverheadSecondsEma,
    bool LastRunWasAnomalous,
    PerformanceHistoryDescription? Description = null,
    AdaptiveRunTiming? AdaptiveTiming = null,
    PerformanceContribution[]? RecentContributions = null,
    DateTimeOffset? RetiredThrough = null);

// Quantifies one category's workload and time in an execution observation.
public sealed record PerformanceContribution(string RunId, DateTimeOffset CompletedAt);
