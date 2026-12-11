namespace AegisSync.Application;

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

public sealed record PerformanceContribution(string RunId, DateTimeOffset CompletedAt);
