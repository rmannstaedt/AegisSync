namespace AegisSync.Application;

// Combines child job progress while preserving uncertainty about unreconciled work.
public static class JobExecutionProgressAggregator
{
    private const double Megabyte = 1024d * 1024d;

    public static JobExecutionProgressDto? Aggregate(IEnumerable<JobExecutionProgressDto?> snapshots,
        int? expectedChildren = null)
    {
        var children = snapshots.ToArray();
        var list = children
            .OfType<JobExecutionProgressDto>()
            .Where(s => s.TotalCopyBytes > 0 ||
                        s.CopiedBytes > 0 ||
                        s.RemainingCopyBytes > 0 ||
                        s.TotalVerifyBytes > 0 ||
                        s.VerifiedBytes > 0 ||
                        s.RemainingVerifyBytes > 0 || s.RemainingCopyFiles > 0 || s.RemainingVerifyFiles > 0 ||
                        s.IsWritingFinalReports || s.FileWait is not null || s.IsTelemetryUnavailable)
            .ToArray();
        if (list.Length == 0)
            return null;
        // Jobs can receive an incomplete set of child responses after a group poll.
        if (children.Length < expectedChildren || children.Any(s => s is null || s.IsTelemetryUnavailable))
            return JobExecutionProgressDto.Unavailable(EndpointFileWaits.Combine(list.Select(s => s.FileWait)),
                list.Any(s => s.IsWritingFinalReports));

        var totalBytes = list.Sum(s => s.TotalCopyBytes);
        var copiedBytes = list.Sum(s => s.CopiedBytes);
        var remainingBytes = list.Sum(s => s.RemainingCopyBytes);
        var totalVerifyBytes = list.Sum(s => s.TotalVerifyBytes);
        var verifiedBytes = list.Sum(s => s.VerifiedBytes);
        var remainingVerifyBytes = list.Sum(s => s.RemainingVerifyBytes);
        var current = SumPositive(list.Select(s => s.CurrentMegabytesPerSecond));
        var average = SumPositive(list.Select(s => s.OneMinuteAverageMegabytesPerSecond));
        var currentVerify = SumPositive(list.Select(s => s.CurrentVerifyMegabytesPerSecond));
        var averageVerify = SumPositive(list.Select(s => s.OneMinuteVerifyMegabytesPerSecond));
        var adaptive = list.Any(s => s.UsesAdaptiveEta);
        var isProgressStale = list.Any(s => s.IsProgressStale &&
            (s.RemainingCopyBytes > 0 || adaptive && (s.RemainingCopyFiles > 0 || s.RemainingVerifyFiles > 0)));
        var averageWindowSeconds = AggregateAverageWindowSeconds(list);
        var copyEtaSeconds = CautiousEtaSeconds(remainingBytes, current, average) ??
            AggregateKnownPhaseEta(list.Select(s => s.CautiousCopyEtaSeconds), remainingBytes);
        var verifyEtaSeconds = CautiousEtaSeconds(remainingVerifyBytes, currentVerify, averageVerify) ??
            AggregateKnownPhaseEta(list.Select(s => s.CautiousVerifyEtaSeconds), remainingVerifyBytes);
        var aggregateStructuredEta = SumEtaComponents(
            remainingBytes,
            copyEtaSeconds,
            remainingVerifyBytes,
            verifyEtaSeconds);
        var etaSeconds = isProgressStale
            ? null
            : AggregateEtaSeconds(
                aggregateStructuredEta,
                list);
        if (adaptive)
        {
            copyEtaSeconds = SumRequiredPhase(list.Where(s => s.RemainingCopyBytes > 0 || s.RemainingCopyFiles > 0)
                .Select(s => s.CautiousCopyEtaSeconds));
            verifyEtaSeconds = SumRequiredPhase(list.Where(s => s.RemainingVerifyBytes > 0 || s.RemainingVerifyFiles > 0)
                .Select(s => s.CautiousVerifyEtaSeconds));
            // Folder pairs can share workers or storage. Use the sequential bound until overlap is known.
            etaSeconds = isProgressStale ? null : copyEtaSeconds + verifyEtaSeconds;
        }
        var etaConfidence = AggregateConfidence(list, etaSeconds);
        var etaRange = EtaRangeFor(etaSeconds, etaConfidence);
        var etaEstimateSource = AggregateEstimateSource(list, etaSeconds);
        var historicalSampleCount = AggregateHistoricalSampleCount(list);

        return new JobExecutionProgressDto(
            TotalCopyBytes: totalBytes,
            CopiedBytes: copiedBytes,
            RemainingCopyBytes: remainingBytes,
            CurrentMegabytesPerSecond: current,
            OneMinuteAverageMegabytesPerSecond: average,
            CautiousEtaSeconds: etaSeconds,
            LastSampleAt: list.Select(s => s.LastSampleAt).Where(d => d is not null).DefaultIfEmpty().Max(),
            IsProgressStale: isProgressStale,
            AverageWindowSeconds: averageWindowSeconds,
            TotalVerifyBytes: totalVerifyBytes,
            VerifiedBytes: verifiedBytes,
            RemainingVerifyBytes: remainingVerifyBytes,
            CurrentVerifyMegabytesPerSecond: currentVerify,
            OneMinuteVerifyMegabytesPerSecond: averageVerify,
            EtaConfidence: etaConfidence,
            CautiousEtaLowerBoundSeconds: etaRange?.LowerSeconds,
            CautiousEtaUpperBoundSeconds: etaRange?.UpperSeconds,
            EtaEstimateSource: etaEstimateSource,
            HistoricalSampleCount: historicalSampleCount,
            CautiousCopyEtaSeconds: copyEtaSeconds,
            CautiousVerifyEtaSeconds: verifyEtaSeconds,
            UsesAdaptiveEta: adaptive,
            RemainingCopyFiles: list.Sum(s => s.RemainingCopyFiles),
            RemainingVerifyFiles: list.Sum(s => s.RemainingVerifyFiles),
            IsWritingFinalReports: list.Any(s => s.IsWritingFinalReports),
            CopyEstimateSource: list.Select(s => s.CopyEstimateSource).Aggregate(AdaptiveEtaEstimator.Combine),
            VerifyEstimateSource: list.Select(s => s.VerifyEstimateSource).Aggregate(AdaptiveEtaEstimator.Combine),
            FileWait: EndpointFileWaits.Combine(list.Select(item => item.FileWait)));
    }

    private static double? SumRequiredPhase(IEnumerable<double?> values)
    {
        var sum = 0d;
        foreach (var value in values)
        {
            if (value is null)
                return null;
            sum += value.Value;
        }
        return sum;
    }

    private static double? SumPositive(IEnumerable<double?> values)
    {
        var any = false;
        var sum = 0d;
        foreach (var value in values)
        {
            if (value is not > 0)
                continue;

            any = true;
            sum += value.Value;
        }

        return any ? sum : null;
    }

    private static double? AggregateAverageWindowSeconds(IReadOnlyList<JobExecutionProgressDto> snapshots)
    {
        var windows = snapshots
            .Select(s => s.AverageWindowSeconds)
            .Where(seconds => seconds is > 0)
            .Select(seconds => seconds!.Value)
            .ToArray();
        if (windows.Length == 0)
            return null;

        return windows.Max() - windows.Min() <= 1
            ? windows.Max()
            : null;
    }

    private static double? CautiousEtaSeconds(
        long remainingBytes,
        double? currentMegabytesPerSecond,
        double? averageMegabytesPerSecond)
    {
        if (remainingBytes <= 0)
            return 0;
        if (averageMegabytesPerSecond is not > 0)
            return null;

        var etaRateMegabytesPerSecond = currentMegabytesPerSecond is > 0
            ? Math.Min(currentMegabytesPerSecond.Value, averageMegabytesPerSecond.Value)
            : averageMegabytesPerSecond.Value;

        return remainingBytes / (etaRateMegabytesPerSecond * Megabyte);
    }

    private static double? SumEtaComponents(
        long remainingCopyBytes,
        double? copyEtaSeconds,
        long remainingVerifyBytes,
        double? verifyEtaSeconds)
    {
        if (remainingCopyBytes > 0 && copyEtaSeconds is null)
            return null;
        if (remainingVerifyBytes > 0 && verifyEtaSeconds is null)
            return null;

        return (copyEtaSeconds ?? 0) + (verifyEtaSeconds ?? 0);
    }

    private static double? AggregateKnownPhaseEta(IEnumerable<double?> values, long remainingBytes)
    {
        if (remainingBytes <= 0)
            return 0;

        var known = values
            .Where(v => v is not null)
            .Select(v => v!.Value)
            .ToArray();
        return known.Length == 0 ? null : known.Max();
    }

    private static double? AggregateEtaSeconds(
        double? structuredEtaSeconds,
        IReadOnlyList<JobExecutionProgressDto> snapshots)
    {
        if (structuredEtaSeconds is null)
        {
            var knownRemaining = snapshots
                .Where(s => s.RemainingCopyBytes > 0 || s.RemainingVerifyBytes > 0)
                .Select(s => s.CautiousEtaSeconds)
                .Where(v => v is not null)
                .Select(v => v!.Value)
                .ToArray();
            return knownRemaining.Length == 0 ? null : knownRemaining.Max();
        }

        var known = snapshots
            .Select(s => s.CautiousEtaSeconds)
            .Append(structuredEtaSeconds)
            .Where(v => v is not null)
            .Select(v => v!.Value)
            .ToArray();
        return known.Length == 0 ? null : known.Max();
    }

    private static EstimateConfidence AggregateConfidence(
        IReadOnlyList<JobExecutionProgressDto> snapshots,
        double? etaSeconds)
    {
        if (etaSeconds is null)
            return EstimateConfidence.None;

        var confidences = snapshots
            .Where(s => s.CautiousEtaSeconds is not null)
            .Select(s => s.EtaConfidence)
            .Where(c => c != EstimateConfidence.None)
            .ToArray();
        return confidences.Length == 0 ? EstimateConfidence.None : confidences.Min();
    }

    private static ProgressEstimateSource AggregateEstimateSource(
        IReadOnlyList<JobExecutionProgressDto> snapshots,
        double? etaSeconds)
    {
        if (etaSeconds is null)
            return ProgressEstimateSource.None;

        var sources = snapshots
            .Where(s => s.CautiousEtaSeconds is not null)
            .Select(s => s.EtaEstimateSource)
            .Where(source => source != ProgressEstimateSource.None)
            .Distinct()
            .ToArray();
        if (sources.Length == 0)
            return ProgressEstimateSource.None;

        return sources.Length == 1 && sources[0] != ProgressEstimateSource.Mixed
            ? sources[0]
            : ProgressEstimateSource.Mixed;
    }

    private static int? AggregateHistoricalSampleCount(IReadOnlyList<JobExecutionProgressDto> snapshots)
    {
        var samples = snapshots
            .Select(s => s.HistoricalSampleCount)
            .Where(count => count is > 0)
            .Select(count => count!.Value)
            .ToArray();
        return samples.Length == 0 ? null : samples.Sum();
    }

    private static EtaRange? EtaRangeFor(double? etaSeconds, EstimateConfidence confidence)
    {
        if (etaSeconds is null || confidence == EstimateConfidence.None)
            return null;

        var value = Math.Max(0d, etaSeconds.Value);
        var (low, high) = confidence switch
        {
            EstimateConfidence.Low => (0.50d, 2.00d),
            EstimateConfidence.Medium => (0.75d, 1.50d),
            EstimateConfidence.High => (0.90d, 1.20d),
            _ => (1.00d, 1.00d)
        };

        return new EtaRange(value * low, value * high);
    }

    // Keeps ETA range information together while job execution progress aggregator processes it.
    private sealed record EtaRange(double LowerSeconds, double UpperSeconds);
}
