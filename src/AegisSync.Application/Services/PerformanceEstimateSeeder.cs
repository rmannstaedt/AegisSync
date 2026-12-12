namespace AegisSync.Application;

// Collects workload and historical observations that can seed an estimate.
public sealed record PerformanceEstimateInputs(
    double? RollingCopyBytesPerSecond,
    double? ObservedCopyBytesPerSecond,
    double? RollingVerifyBytesPerSecond,
    double? ObservedVerifyBytesPerSecond,
    double? ObservedActionOverheadSeconds);

// Supplies initial rates for estimating work before enough live measurements exist.
public sealed record PerformanceEstimateSeed(
    double? CopyBytesPerSecond,
    ProgressEstimateSource CopySource,
    double? VerifyBytesPerSecond,
    ProgressEstimateSource VerifySource,
    double? ActionOverheadSeconds,
    ProgressEstimateSource ActionOverheadSource,
    int? HistoricalSampleCount)
{
    public ProgressEstimateSource CombinedSource => CombineSources(CopySource, VerifySource, ActionOverheadSource);

    private static ProgressEstimateSource CombineSources(params ProgressEstimateSource[] sources)
    {
        var meaningful = sources.Where(s => s != ProgressEstimateSource.None).Distinct().ToArray();
        if (meaningful.Length == 0)
            return ProgressEstimateSource.None;

        return meaningful.Length == 1 ? meaningful[0] : ProgressEstimateSource.Mixed;
    }
}

// Selects eligible historical observations for initial execution estimates.
public static class PerformanceEstimateSeeder
{
    public static PerformanceEstimateSeed Seed(
        PerformanceEstimateInputs inputs,
        PerformanceHistoryRecord? history)
    {
        var copy = Choose(
            inputs.RollingCopyBytesPerSecond,
            inputs.ObservedCopyBytesPerSecond,
            history?.CopyThroughputBytesPerSecondEma);
        var verify = Choose(
            inputs.RollingVerifyBytesPerSecond,
            inputs.ObservedVerifyBytesPerSecond,
            history?.VerifyThroughputBytesPerSecondEma);
        var actionOverhead = Choose(
            null,
            inputs.ObservedActionOverheadSeconds,
            history?.ActionOverheadSecondsEma);

        return new PerformanceEstimateSeed(
            copy.Value,
            copy.Source,
            verify.Value,
            verify.Source,
            actionOverhead.Value,
            actionOverhead.Source,
            history?.SampleCount);
    }

    private static (double? Value, ProgressEstimateSource Source) Choose(
        double? rolling,
        double? observed,
        double? historical)
    {
        if (rolling is > 0)
            return (rolling.Value, ProgressEstimateSource.Live);

        if (observed is > 0)
            return (observed.Value, ProgressEstimateSource.Observed);

        if (historical is > 0)
            return (historical.Value, ProgressEstimateSource.Historical);

        return (null, ProgressEstimateSource.None);
    }
}
