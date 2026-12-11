namespace AegisSync.Application;

public static class PerformanceHistoryPolicy
{
    public const int SchemaVersion = 1;
    public const int MinimumCompletedFileActions = 5;
    public const long MinimumCopiedOrVerifiedBytes = 1024L * 1024L * 1024L;
    private const double EmaAlpha = 0.25d;
    private const double MinimumNonAnomalousRatio = 0.25d;
    private const double MaximumNonAnomalousRatio = 4.0d;

    public static bool IsEligible(PerformanceObservation observation)
    {
        if (!HasMinimumWork(observation))
            return false;

        return !IsFailureDominated(observation);
    }

    public static PerformanceHistoryRecord? ApplyObservation(
        PerformanceHistoryRecord? existing,
        PerformanceObservation observation,
        DateTimeOffset updatedAtUtc)
    {
        if (!IsEligible(observation))
            return null;

        var copyRate = RateBytesPerSecond(observation.CopyBytes, observation.CopySeconds);
        var verifyRate = RateBytesPerSecond(observation.VerifyBytes, observation.VerifySeconds);
        var actionOverhead = Positive(observation.ActionOverheadSeconds);
        var finalizationOverhead = Positive(observation.FinalizationOverheadSeconds);
        var anomalous =
            IsAnomalous(existing?.CopyThroughputBytesPerSecondEma, copyRate) ||
            IsAnomalous(existing?.VerifyThroughputBytesPerSecondEma, verifyRate) ||
            IsAnomalous(existing?.ActionOverheadSecondsEma, actionOverhead) ||
            IsAnomalous(existing?.FinalizationOverheadSecondsEma, finalizationOverhead);

        return new PerformanceHistoryRecord(
            SchemaVersion,
            observation.Key,
            (existing?.SampleCount ?? 0) + 1,
            updatedAtUtc,
            observation.RunId,
            UpdateMetric(existing?.CopyThroughputBytesPerSecondEma, copyRate),
            UpdateMetric(existing?.VerifyThroughputBytesPerSecondEma, verifyRate),
            UpdateMetric(existing?.ActionOverheadSecondsEma, actionOverhead),
            UpdateMetric(existing?.FinalizationOverheadSecondsEma, finalizationOverhead),
            anomalous,
            observation.Description ?? existing?.Description);
    }

    private static bool HasMinimumWork(PerformanceObservation observation) =>
        observation.CompletedFileActions >= MinimumCompletedFileActions ||
        observation.CopyBytes + observation.VerifyBytes >= MinimumCopiedOrVerifiedBytes;

    private static bool IsFailureDominated(PerformanceObservation observation) =>
        observation.FailedFileActions > observation.CompletedFileActions;

    private static double? RateBytesPerSecond(long bytes, double? seconds) =>
        bytes > 0 && seconds is > 0 ? bytes / seconds.Value : null;

    private static double? Positive(double? value) =>
        value is > 0 ? value.Value : null;

    private static double? UpdateMetric(double? existing, double? sample)
    {
        if (sample is not > 0)
            return existing;

        if (existing is not > 0)
            return sample.Value;

        var boundedSample = BoundSample(existing.Value, sample.Value);
        return existing.Value * (1d - EmaAlpha) + boundedSample * EmaAlpha;
    }

    private static bool IsAnomalous(double? existing, double? sample) =>
        existing is > 0 &&
        sample is > 0 &&
        (sample.Value < existing.Value * MinimumNonAnomalousRatio ||
         sample.Value > existing.Value * MaximumNonAnomalousRatio);

    private static double BoundSample(double existing, double sample) =>
        Math.Clamp(
            sample,
            existing * MinimumNonAnomalousRatio,
            existing * MaximumNonAnomalousRatio);
}
