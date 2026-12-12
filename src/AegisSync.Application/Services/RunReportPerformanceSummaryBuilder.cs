namespace AegisSync.Application;

// Summarizes measured execution costs and the available historical comparison.
public sealed class RunReportPerformanceSummaryBuilder
{
    public RunReportPerformanceSummary? Build(
        IReadOnlyList<PerformanceObservation> observations,
        IReadOnlyDictionary<PerformanceHistoryKey, PerformanceHistoryRecord?> existingHistory,
        DateTimeOffset updatedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(observations);
        ArgumentNullException.ThrowIfNull(existingHistory);

        if (observations.Count == 0)
            return null;

        var startedAt = observations.Min(o => o.StartedAtUtc);
        var completedAt = observations.Max(o => o.CompletedAtUtc);
        var copyBytes = observations.Sum(o => o.CopyBytes);
        var verifyBytes = observations.Sum(o => o.VerifyBytes);
        var copySeconds = SumPositive(observations.Select(o => o.CopySeconds));
        var verifySeconds = SumPositive(observations.Select(o => o.VerifySeconds));
        var proposedRecords = observations
            .Select(o =>
            {
                existingHistory.TryGetValue(o.Key, out var existing);
                return PerformanceHistoryPolicy.ApplyObservation(existing, o, updatedAtUtc);
            })
            .Where(r => r is not null)
            .Select(r => r!)
            .ToArray();

        return new RunReportPerformanceSummary
        {
            TotalElapsedSeconds = Math.Max(0, (completedAt - startedAt).TotalSeconds),
            CopyBytes = copyBytes,
            VerifiedBytes = verifyBytes,
            FilesCompleted = observations.Sum(o => o.CompletedFileActions),
            AverageCopyThroughputBytesPerSecond = Rate(copyBytes, copySeconds),
            AverageEndpointVerificationThroughputBytesPerSecond = Rate(verifyBytes, verifySeconds),
            AverageActionOverheadSeconds = AveragePositive(observations.Select(o => o.ActionOverheadSeconds)),
            AverageFinalizationOverheadSeconds = AveragePositive(observations.Select(o => o.FinalizationOverheadSeconds)),
            HistoricalComparison = BuildHistoricalComparison(observations, existingHistory),
            IsAnomalous = proposedRecords.Any(r => r.LastRunWasAnomalous)
        };
    }

    private static RunReportPerformanceHistoricalComparison? BuildHistoricalComparison(
        IReadOnlyList<PerformanceObservation> observations,
        IReadOnlyDictionary<PerformanceHistoryKey, PerformanceHistoryRecord?> existingHistory)
    {
        var priorRecords = observations
            .Select(o =>
            {
                existingHistory.TryGetValue(o.Key, out var existing);
                return (Observation: o, Existing: existing);
            })
            .Where(pair => pair.Existing?.SampleCount > 0)
            .ToArray();
        if (priorRecords.Length == 0)
            return null;

        return new RunReportPerformanceHistoricalComparison
        {
            PriorSampleCount = priorRecords.Sum(pair => pair.Existing!.SampleCount),
            CopyThroughputDeltaPercent = AverageNullable(priorRecords.Select(pair =>
                DeltaPercent(
                    Rate(pair.Observation.CopyBytes, pair.Observation.CopySeconds),
                    pair.Existing!.CopyThroughputBytesPerSecondEma))),
            VerifyThroughputDeltaPercent = AverageNullable(priorRecords.Select(pair =>
                DeltaPercent(
                    Rate(pair.Observation.VerifyBytes, pair.Observation.VerifySeconds),
                    pair.Existing!.VerifyThroughputBytesPerSecondEma))),
            ActionOverheadDeltaPercent = AverageNullable(priorRecords.Select(pair =>
                DeltaPercent(
                    pair.Observation.ActionOverheadSeconds,
                    pair.Existing!.ActionOverheadSecondsEma))),
            FinalizationOverheadDeltaPercent = AverageNullable(priorRecords.Select(pair =>
                DeltaPercent(
                    pair.Observation.FinalizationOverheadSeconds,
                    pair.Existing!.FinalizationOverheadSecondsEma)))
        };
    }

    private static double? Rate(long bytes, double? seconds) =>
        bytes > 0 && seconds is > 0 ? bytes / seconds.Value : null;

    private static double? DeltaPercent(double? sample, double? baseline) =>
        sample is > 0 && baseline is > 0
            ? (sample.Value / baseline.Value - 1d) * 100d
            : null;

    private static double? SumPositive(IEnumerable<double?> values)
    {
        var positive = values
            .Where(v => v is > 0)
            .Select(v => v!.Value)
            .ToArray();
        return positive.Length == 0 ? null : positive.Sum();
    }

    private static double? AveragePositive(IEnumerable<double?> values) =>
        AverageNullable(values.Where(v => v is > 0));

    private static double? AverageNullable(IEnumerable<double?> values)
    {
        var present = values
            .Where(v => v is not null)
            .Select(v => v!.Value)
            .ToArray();
        return present.Length == 0 ? null : present.Average();
    }
}
