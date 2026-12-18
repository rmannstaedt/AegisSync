namespace AegisSync.Presentation;

// Formats workload, throughput and uncertainty for the progress displays.
internal static class ExecutionProgressDisplayFormatter
{
    public static bool HasMeaningfulProgress(JobExecutionProgressDto? progress) =>
        progress is not null &&
        (progress.TotalCopyBytes > 0 ||
         progress.CopiedBytes > 0 ||
         progress.RemainingCopyBytes > 0 ||
         progress.TotalVerifyBytes > 0 ||
         progress.VerifiedBytes > 0 ||
         progress.RemainingVerifyBytes > 0 ||
         progress.RemainingCopyFiles > 0 ||
         progress.RemainingVerifyFiles > 0 ||
         progress.IsWritingFinalReports || progress.FileWait is not null);

    public static double? HashProofProgressPercent(JobExecutionProgressDto? progress)
    {
        if (progress is null)
            return null;

        var totalCopyBytes = Math.Max(0, progress.TotalCopyBytes);
        var totalVerifyBytes = Math.Max(0, progress.TotalVerifyBytes);
        var totalBytes = totalCopyBytes + totalVerifyBytes;
        if (totalBytes <= 0)
            return null;

        var completedBytes = Math.Clamp(progress.CopiedBytes, 0, totalCopyBytes) +
            Math.Clamp(progress.VerifiedBytes, 0, totalVerifyBytes);
        return Math.Clamp(completedBytes / (double)totalBytes * 100.0, 0.0, 100.0);
    }

    public static string FormatCompactProgress(JobExecutionProgressDto progress, bool isLastReported)
    {
        if (!isLastReported && progress.FileWait is { Length: > 0 } wait)
            return wait;
        var percent = HashProofProgressPercent(progress);
        if (isLastReported)
            return percent is { } measured ? $"Overall {measured:N0}% · Last reported" : "Last reported progress";

        return progress.IsWritingFinalReports && progress.RemainingCopyFiles == 0 && progress.RemainingVerifyFiles == 0
            ? "Writing final reports"
            : $"Overall {percent.GetValueOrDefault():N0}%";
    }

    public static string FormatCompactCopyProgress(JobExecutionProgressDto progress, bool isLastReported)
    {
        if (progress.IsTelemetryUnavailable)
            return "Copy progress temporarily unavailable";
        var totals = progress.TotalCopyBytes == 0 && progress.RemainingCopyFiles > 0
            ? $"Copy {progress.RemainingCopyFiles:N0} files remaining"
            : $"Copy {FormatDisplayBytes(progress.CopiedBytes)} of {FormatDisplayBytes(progress.TotalCopyBytes)}";
        if (isLastReported)
            return totals;

        var parts = new List<string> { totals };
        if (FormatCompactCopyRates(progress) is { Length: > 0 } rates)
            parts.Add(rates);

        var eta = FormatPhaseEta(progress, ProgressPhase.Copy, isPaused: false);
        parts.Add(progress.UsesAdaptiveEta && progress.CautiousCopyEtaSeconds is not > 0 ? eta : $"ETA {eta}");
        return string.Join(" · ", parts);
    }

    public static string FormatCompactVerifyProgress(JobExecutionProgressDto progress, bool isLastReported)
    {
        if (progress.IsTelemetryUnavailable)
            return "Verification progress temporarily unavailable";
        if (progress.TotalVerifyBytes <= 0 && progress.RemainingVerifyFiles == 0)
            return "";

        var totals = progress.TotalVerifyBytes == 0 && progress.RemainingVerifyFiles > 0
            ? $"Verify {progress.RemainingVerifyFiles:N0} files remaining"
            : $"Verify {FormatDisplayBytes(progress.VerifiedBytes)} of {FormatDisplayBytes(progress.TotalVerifyBytes)}";
        if (isLastReported)
            return totals;

        var parts = new List<string> { totals };
        if (FormatCompactVerifyRates(progress) is { Length: > 0 } rates)
            parts.Add(rates);

        var etaText = FormatPhaseEta(progress, ProgressPhase.Verify, isPaused: false);
        parts.Add(IsVerifyAwaitingCopy(progress) ||
            progress.UsesAdaptiveEta && progress.CautiousVerifyEtaSeconds is not > 0 ? etaText : $"ETA {etaText}");
        return string.Join(" · ", parts);
    }

    public static string FormatTransferProgress(JobExecutionProgressDto progress, bool isPaused)
    {
        var verifyText = progress.TotalVerifyBytes > 0
            ? $"  Verify: {FormatDisplayBytes(progress.VerifiedBytes)} of {FormatDisplayBytes(progress.TotalVerifyBytes)} checked ({FormatDisplayBytes(progress.RemainingVerifyBytes)} remaining)"
            : "";
        var verifyRate = progress.TotalVerifyBytes > 0
            ? $", verify now {FormatRate(progress.CurrentVerifyMegabytesPerSecond)}, verify last minute {FormatRate(progress.OneMinuteVerifyMegabytesPerSecond)}"
            : "";

        return $"Transfer: {FormatDisplayBytes(progress.CopiedBytes)} of {FormatDisplayBytes(progress.TotalCopyBytes)} copied ({FormatDisplayBytes(progress.RemainingCopyBytes)} remaining){verifyText}  Speed: copy now {FormatCurrentCopyRate(progress)}, {FormatAverageCopyRate(progress)}{verifyRate}  Run ETA: {FormatEta(progress, isPaused)}";
    }

    private static string FormatCompactCopyRates(JobExecutionProgressDto progress)
    {
        if (progress.UsesAdaptiveEta && progress.OneMinuteAverageMegabytesPerSecond is > 0)
            return $"{FormatRate(progress.OneMinuteAverageMegabytesPerSecond)} smoothed";
        if (progress.CurrentMegabytesPerSecond is > 0 || progress.OneMinuteAverageMegabytesPerSecond is > 0)
        {
            return $"{FormatRate(progress.CurrentMegabytesPerSecond)} now, " +
                $"{FormatRate(progress.OneMinuteAverageMegabytesPerSecond)} {(progress.UsesAdaptiveEta ? "smoothed" : "last minute")}";
        }

        return "";
    }

    private static string FormatCompactVerifyRates(JobExecutionProgressDto progress)
    {
        if (progress.UsesAdaptiveEta && progress.OneMinuteVerifyMegabytesPerSecond is > 0)
            return $"{FormatRate(progress.OneMinuteVerifyMegabytesPerSecond)} smoothed";
        if (progress.TotalVerifyBytes > 0 &&
            (progress.CurrentVerifyMegabytesPerSecond is > 0 ||
             progress.OneMinuteVerifyMegabytesPerSecond is > 0))
        {
            return $"{FormatRate(progress.CurrentVerifyMegabytesPerSecond)} now, " +
                $"{FormatRate(progress.OneMinuteVerifyMegabytesPerSecond)} {(progress.UsesAdaptiveEta ? "smoothed" : "last minute")}";
        }

        return "";
    }

    private static string FormatRate(double? megabytesPerSecond) =>
        megabytesPerSecond is > 0
            ? $"{megabytesPerSecond.Value:N1} MB/s"
            : "estimating";

    private static string FormatCurrentCopyRate(JobExecutionProgressDto progress)
    {
        var rate = FormatRate(progress.CurrentMegabytesPerSecond);
        if (progress.CurrentMegabytesPerSecond is > 0)
        {
            return progress.IsProgressStale && progress.RemainingCopyBytes > 0
                ? $"{rate} (some progress stale)"
                : rate;
        }

        return progress.IsProgressStale && progress.RemainingCopyBytes > 0
            ? "idle"
            : rate;
    }

    private static string FormatAverageCopyRate(JobExecutionProgressDto progress)
    {
        var rate = FormatRate(progress.OneMinuteAverageMegabytesPerSecond);
        return $"Last minute average {rate}";
    }

    private static string FormatEta(JobExecutionProgressDto progress, bool isPaused)
    {
        if (progress.IsWritingFinalReports && progress.RemainingCopyFiles == 0 && progress.RemainingVerifyFiles == 0)
            return "Writing final reports";
        if (progress.UsesAdaptiveEta)
        {
            if (isPaused)
                return "Paused";
            if (progress.IsProgressStale)
                return "Waiting for endpoint progress";
            if (progress.CautiousEtaSeconds is null)
                return "Estimating…";
            if (progress.CautiousEtaSeconds <= 0 &&
                (progress.RemainingCopyFiles > 0 || progress.RemainingVerifyFiles > 0))
                return "Finalizing";
            if (progress.EtaEstimateSource == ProgressEstimateSource.Historical)
                return $"about {FormatEtaDuration(progress.CautiousEtaSeconds.Value)} (from previous runs)";
        }

        if (progress.IsProgressStale && progress.RemainingCopyBytes > 0 && !isPaused)
            return "unknown";

        if (progress.CautiousEtaSeconds is null)
            return FormatMissingEtaEvidence(progress, isPaused);

        if (progress.CautiousEtaSeconds is > 0 &&
            progress.EtaEstimateSource == ProgressEstimateSource.Historical)
        {
            var text = $"about {FormatEtaDuration(progress.CautiousEtaSeconds.Value)}";
            return isPaused ? $"{text} (paused)" : text;
        }

        var eta = FormatEta(
            progress.CautiousEtaSeconds,
            progress.CautiousEtaLowerBoundSeconds,
            progress.CautiousEtaUpperBoundSeconds,
            progress.EtaConfidence,
            isPaused);

        return eta;
    }

    private static string FormatPhaseEta(JobExecutionProgressDto progress, ProgressPhase phase, bool isPaused)
    {
        if (progress.UsesAdaptiveEta)
        {
            var files = phase == ProgressPhase.Copy ? progress.RemainingCopyFiles : progress.RemainingVerifyFiles;
            var estimate = phase == ProgressPhase.Copy ? progress.CautiousCopyEtaSeconds : progress.CautiousVerifyEtaSeconds;
            if (isPaused)
                return "Paused";
            if (files == 0)
                return "complete";
            if (estimate is > 0)
            {
                var source = phase == ProgressPhase.Copy ? progress.CopyEstimateSource : progress.VerifyEstimateSource;
                var history = source == ProgressEstimateSource.Historical ? " (from previous runs)" : "";
                return $"about {FormatEtaDuration(estimate.Value)}{history}";
            }
            if (progress.IsProgressStale)
                return "Waiting for endpoint progress";
            if (phase == ProgressPhase.Verify && IsVerifyAwaitingCopy(progress))
                return "Awaiting copy…";
            if (estimate == 0)
                return "Finalizing";
            return "Estimating…";
        }

        if (phase == ProgressPhase.Verify && IsVerifyAwaitingCopy(progress))
            return isPaused ? "Awaiting copy completion... (paused)" : "Awaiting copy...";

        var phaseEtaSeconds = PhaseEtaSeconds(progress, phase);
        var remainingBytes = phase == ProgressPhase.Copy
            ? progress.RemainingCopyBytes
            : progress.RemainingVerifyBytes;

        if (phase == ProgressPhase.Copy &&
            progress.IsProgressStale &&
            remainingBytes > 0 &&
            !isPaused)
        {
            return "unknown";
        }

        if (phaseEtaSeconds is null)
            return FormatMissingPhaseEtaEvidence(progress, phase, isPaused);

        phaseEtaSeconds = BoundVerifyEtaByCopyAvailability(progress, phase, phaseEtaSeconds.Value);

        if (phaseEtaSeconds is > 0 &&
            progress.EtaEstimateSource == ProgressEstimateSource.Historical)
        {
            var text = $"about {FormatEtaDuration(phaseEtaSeconds.Value)}";
            return isPaused ? $"{text} (paused)" : text;
        }

        var etaText = phaseEtaSeconds.Value <= 0
            ? "complete"
            : $"about {FormatEtaDuration(phaseEtaSeconds.Value)}";

        return isPaused ? $"{etaText} (paused)" : etaText;
    }

    private static double BoundVerifyEtaByCopyAvailability(
        JobExecutionProgressDto progress,
        ProgressPhase phase,
        double phaseEtaSeconds)
    {
        if (phase != ProgressPhase.Verify || progress.RemainingCopyBytes <= 0)
            return phaseEtaSeconds;

        var copyEtaSeconds = PhaseEtaSeconds(progress, ProgressPhase.Copy);
        if (copyEtaSeconds is not > 0)
            return phaseEtaSeconds;

        return Math.Max(phaseEtaSeconds, copyEtaSeconds.Value);
    }

    private static bool IsVerifyAwaitingCopy(JobExecutionProgressDto progress) =>
        progress.TotalVerifyBytes > 0 &&
        progress.RemainingVerifyBytes > 0 &&
        progress.RemainingCopyBytes > 0 &&
        progress.VerifiedBytes <= 0 &&
        progress.CurrentVerifyMegabytesPerSecond is not > 0 &&
        progress.OneMinuteVerifyMegabytesPerSecond is not > 0;

    private static double? PhaseEtaSeconds(JobExecutionProgressDto progress, ProgressPhase phase)
    {
        var explicitEta = phase == ProgressPhase.Copy
            ? progress.CautiousCopyEtaSeconds
            : progress.CautiousVerifyEtaSeconds;
        if (explicitEta is not null)
            return explicitEta;

        var remainingBytes = phase == ProgressPhase.Copy
            ? progress.RemainingCopyBytes
            : progress.RemainingVerifyBytes;
        if (remainingBytes <= 0)
            return 0;

        var current = phase == ProgressPhase.Copy
            ? progress.CurrentMegabytesPerSecond
            : progress.CurrentVerifyMegabytesPerSecond;
        var average = phase == ProgressPhase.Copy
            ? progress.OneMinuteAverageMegabytesPerSecond
            : progress.OneMinuteVerifyMegabytesPerSecond;
        var rate = CautiousPhaseRate(current, average);
        if (rate is > 0)
            return remainingBytes / (rate.Value * 1024d * 1024d);

        if (progress.EtaEstimateSource == ProgressEstimateSource.Historical &&
            progress.CautiousEtaSeconds is > 0)
        {
            var totalRemaining = Math.Max(0, progress.RemainingCopyBytes) +
                Math.Max(0, progress.RemainingVerifyBytes);
            if (totalRemaining > 0)
                return progress.CautiousEtaSeconds.Value * remainingBytes / totalRemaining;
        }

        return null;
    }

    private static double? CautiousPhaseRate(double? currentMegabytesPerSecond, double? averageMegabytesPerSecond)
    {
        if (averageMegabytesPerSecond is not > 0)
            return null;
        return currentMegabytesPerSecond is > 0
            ? Math.Min(currentMegabytesPerSecond.Value, averageMegabytesPerSecond.Value)
            : averageMegabytesPerSecond.Value;
    }

    private static string FormatMissingPhaseEtaEvidence(
        JobExecutionProgressDto progress,
        ProgressPhase phase,
        bool isPaused)
    {
        var text = phase switch
        {
            ProgressPhase.Copy => "measuring copy speed...",
            ProgressPhase.Verify when progress.VerifiedBytes > 0 ||
                                      progress.CurrentMegabytesPerSecond is > 0 ||
                                      progress.OneMinuteAverageMegabytesPerSecond is > 0 => "waiting for verification speed...",
            ProgressPhase.Verify => "measuring verification speed...",
            _ => "measuring..."
        };

        return isPaused ? $"{text} (paused)" : text;
    }

    private static string FormatMissingEtaEvidence(JobExecutionProgressDto progress, bool isPaused)
    {
        var missingCopyRate = progress.RemainingCopyBytes > 0 &&
            progress.CurrentMegabytesPerSecond is not > 0 &&
            progress.OneMinuteAverageMegabytesPerSecond is not > 0;
        var missingVerifyRate = progress.RemainingVerifyBytes > 0 &&
            progress.CurrentVerifyMegabytesPerSecond is not > 0 &&
            progress.OneMinuteVerifyMegabytesPerSecond is not > 0;

        var text = (missingCopyRate, missingVerifyRate) switch
        {
            (true, true) => "measuring copy and verification speed...",
            (true, false) => "waiting for copy speed...",
            (false, true) => "waiting for verification speed...",
            _ => "measuring..."
        };

        return isPaused ? $"{text} (paused)" : text;
    }

    private static string FormatEta(
        double? seconds,
        double? lowerSeconds,
        double? upperSeconds,
        EstimateConfidence confidence,
        bool isPaused)
    {
        if (seconds is null)
            return isPaused ? "measuring... (paused)" : "measuring...";

        var value = seconds.Value;
        if (value <= 0)
            return isPaused ? "complete (paused)" : "complete";

        var text = ShouldShowEtaRange(lowerSeconds, upperSeconds, confidence)
            ? $"about {FormatEtaDuration(lowerSeconds!.Value)}-{FormatEtaDuration(upperSeconds!.Value)}"
            : $"about {FormatEtaDuration(value)}";

        text = confidence switch
        {
            EstimateConfidence.Low => $"{text} (low confidence)",
            EstimateConfidence.Medium => $"{text} (medium confidence)",
            _ => text
        };

        return isPaused ? $"{text} (paused)" : text;
    }

    private static bool ShouldShowEtaRange(
        double? lowerSeconds,
        double? upperSeconds,
        EstimateConfidence confidence) =>
        confidence != EstimateConfidence.High &&
        lowerSeconds is { } low &&
        upperSeconds is { } high &&
        high > low;

    private static string FormatEtaDuration(double seconds)
    {
        var value = Math.Max(0, seconds);
        if (value < 60)
            return $"{Math.Ceiling(value):N0} sec";
        if (value < 3600)
            return $"{Math.Ceiling(value / 60):N0} min";

        if (value >= 86400)
        {
            var roundedHours = Math.Ceiling(value / 3600);
            return $"{Math.Floor(roundedHours / 24):N0} d {roundedHours % 24:N0} h";
        }

        var hours = Math.Floor(value / 3600);
        var minutes = Math.Ceiling((value - hours * 3600) / 60);
        return minutes <= 0
            ? $"{hours:N0} h"
            : $"{hours:N0} h {minutes:N0} min";
    }

    private static string FormatDisplayBytes(long bytes) =>
        bytes <= 0 ? "0 bytes" : PlanReviewDisplayFormatter.FormatDisplayBytes(bytes);

    // Defines the execution phases for progress.
    private enum ProgressPhase
    {
        Copy,
        Verify
    }
}
