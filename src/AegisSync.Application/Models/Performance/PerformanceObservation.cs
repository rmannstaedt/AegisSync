namespace AegisSync.Application;

// Associates observed execution costs with the run and workload that produced them.
public sealed record PerformanceObservation(
    PerformanceHistoryKey Key,
    string RunId,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    int CompletedFileActions,
    int FailedFileActions,
    bool WasCancelled,
    long CopyBytes,
    double? CopySeconds,
    long VerifyBytes,
    double? VerifySeconds,
    double? ActionOverheadSeconds,
    double? FinalizationOverheadSeconds,
    PerformanceHistoryDescription? Description = null,
    AdaptiveRunTiming? AdaptiveTiming = null);
