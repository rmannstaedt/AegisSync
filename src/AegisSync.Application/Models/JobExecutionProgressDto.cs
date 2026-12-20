namespace AegisSync.Application;

// Summarizes action counts, transfer and verification work, and estimate confidence for the UI.
public sealed record JobExecutionProgressDto(
    long TotalCopyBytes,
    long CopiedBytes,
    long RemainingCopyBytes,
    double? CurrentMegabytesPerSecond,
    double? OneMinuteAverageMegabytesPerSecond,
    double? CautiousEtaSeconds,
    DateTimeOffset? LastSampleAt,
    bool IsProgressStale = false,
    double? AverageWindowSeconds = null,
    long TotalVerifyBytes = 0,
    long VerifiedBytes = 0,
    long RemainingVerifyBytes = 0,
    double? CurrentVerifyMegabytesPerSecond = null,
    double? OneMinuteVerifyMegabytesPerSecond = null,
    EstimateConfidence EtaConfidence = EstimateConfidence.None,
    double? CautiousEtaLowerBoundSeconds = null,
    double? CautiousEtaUpperBoundSeconds = null,
    ProgressEstimateSource EtaEstimateSource = ProgressEstimateSource.None,
    int? HistoricalSampleCount = null,
    double? CautiousCopyEtaSeconds = null,
    double? CautiousVerifyEtaSeconds = null,
    bool UsesAdaptiveEta = false,
    long RemainingCopyFiles = 0,
    long RemainingVerifyFiles = 0,
    bool IsWritingFinalReports = false,
    ProgressEstimateSource CopyEstimateSource = ProgressEstimateSource.None,
    ProgressEstimateSource VerifyEstimateSource = ProgressEstimateSource.None,
    string? FileWait = null,
    bool IsTelemetryUnavailable = false)
{
    // Missing measurement must not hide an independently observed file lock.
    internal static JobExecutionProgressDto? Notice(string? wait, bool writing) =>
        wait is null && !writing ? null : Unavailable(wait, writing);

    internal static JobExecutionProgressDto Unavailable(string? wait, bool writing) =>
        new(0, 0, 0, null, null, null, null,
            IsWritingFinalReports: writing, FileWait: wait, IsTelemetryUnavailable: true);
}

// Expresses how much evidence supports a time estimate.
public enum EstimateConfidence
{
    None,
    Low,
    Medium,
    High
}

// Identifies the origin of the rates used for a remaining-time estimate.
public enum ProgressEstimateSource
{
    None,
    Live,
    Observed,
    Historical,
    Mixed
}
