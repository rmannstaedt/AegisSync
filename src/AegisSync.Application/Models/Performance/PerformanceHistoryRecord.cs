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
    PerformanceHistoryDescription? Description = null);
