namespace AegisSync.Application;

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
    ProgressEstimateSource VerifyEstimateSource = ProgressEstimateSource.None);

public enum EstimateConfidence
{
    None,
    Low,
    Medium,
    High
}

public enum ProgressEstimateSource
{
    None,
    Live,
    Observed,
    Historical,
    Mixed
}
