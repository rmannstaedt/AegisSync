namespace AegisSync.Application;

// Admits representative observations and bounds their effect on future estimates.
public static class PerformanceHistoryPolicy
{
    public const int SchemaVersion = 2;
    public const int MinimumCompletedFileActions = 5;
    public const long MinimumCopiedOrVerifiedBytes = 1024L * 1024L * 1024L;
    private const double EmaAlpha = 0.25d;
    private const double MinimumNonAnomalousRatio = 0.25d;
    private const double MaximumNonAnomalousRatio = 4.0d;
    private const int ContributionWindow = 64;

    public static bool IsEligible(PerformanceObservation observation)
    {
        if (!CanUseForHistory(observation.Key) || !HasMinimumWork(observation))
            return false;

        return !IsFailureDominated(observation);
    }

    // Older TwoWay records and pooled mixed-route timings cannot describe a single route.
    internal static bool CanUseForHistory(PerformanceHistoryKey key) =>
        key.SyncDirection is not (nameof(SyncMode.TwoWay) or PerformanceHistoryKeyBuilder.MixedDirection);

    public static PerformanceHistoryRecord? ApplyObservation(
        PerformanceHistoryRecord? existing,
        PerformanceObservation observation,
        DateTimeOffset updatedAtUtc)
    {
        var recent = existing?.RecentContributions ?? [];
        if (!IsEligible(observation) || existing?.LastRunId == observation.RunId ||
            recent.Any(contribution => contribution.RunId == observation.RunId) ||
            observation.CompletedAtUtc <= existing?.RetiredThrough)
            return null;

        var contribution = new PerformanceContribution(observation.RunId, observation.CompletedAtUtc);
        var ordered = recent.Append(contribution).OrderByDescending(entry => entry.CompletedAt)
            .ThenByDescending(entry => entry.RunId, StringComparer.Ordinal).ToArray();
        var retired = ordered.Length > ContributionWindow ? ordered[^1].CompletedAt : existing?.RetiredThrough;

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
            observation.Description ?? existing?.Description,
            MergeTiming(existing?.AdaptiveTiming, observation.AdaptiveTiming),
            ordered.Take(ContributionWindow).ToArray(),
            retired);
    }

    private static AdaptiveRunTiming? MergeTiming(AdaptiveRunTiming? previous, AdaptiveRunTiming? sample) =>
        sample is null ? previous : new(MergeBuckets(previous?.Copy, sample.Copy), MergeBuckets(previous?.Verify, sample.Verify));

    private static EndpointTimingBuckets? MergeBuckets(EndpointTimingBuckets? previous, EndpointTimingBuckets? sample) =>
        sample is null ? previous : previous is null ? sample : new(
            BlendBucket(previous.Tiny, sample.Tiny),
            BlendBucket(previous.Small, sample.Small),
            BlendBucket(previous.Large, sample.Large));

    private static EndpointTimingBucket BlendBucket(EndpointTimingBucket previous, EndpointTimingBucket sample)
    {
        if (sample.Files == 0)
            return previous;
        if (previous.Files == 0)
            return sample;

        var handling = UpdateMetric(previous.HandlingSeconds / previous.Files, sample.HandlingSeconds / sample.Files);
        var streaming = UpdateMetric(RateBytesPerSecond(previous.Bytes, previous.StreamingSeconds),
            RateBytesPerSecond(sample.Bytes, sample.StreamingSeconds));
        return new(sample.Files, sample.Bytes, (handling ?? 0) * sample.Files,
            streaming is > 0 ? sample.Bytes / streaming.Value : 0);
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
