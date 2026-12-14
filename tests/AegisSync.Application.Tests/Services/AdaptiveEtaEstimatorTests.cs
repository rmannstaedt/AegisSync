namespace AegisSync.Application.Tests;

// Verifies adaptive ETA estimator behavior against its callers' expectations.
public sealed class AdaptiveEtaEstimatorTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    private const long MiB = 1024 * 1024;
    private static readonly PhaseBacklog OneLarge = new(default, default, new(1, 200 * MiB));

    [Fact]
    public void ColdRunLearnsWhileOneLargeFileIsStillStreamingAndRespondsToSlowdown()
    {
        var worker = Guid.NewGuid();
        Assert.Null(AdaptiveEtaEstimator.Estimate(OneLarge, null, null, false, null).Seconds);

        var first = Observe(null, worker, 1, bytes: 10 * MiB, seconds: 1);
        var second = Observe(first, worker, 2, bytes: 30 * MiB, seconds: 3);
        Assert.Null(Estimate(second));
        var third = Observe(second, worker, 3, bytes: 50 * MiB, seconds: 5);
        Assert.Equal(15, Estimate(third)!.Value, precision: 3);

        var slow = Observe(third, worker, 4, bytes: 60 * MiB, seconds: 35);
        Assert.True(Estimate(slow) > Estimate(third));
        Assert.Same(slow, Observe(slow, worker, 4, bytes: 60 * MiB, seconds: 35));
    }

    [Fact]
    public void ReconnectedWorkerAndRetriedFileDoNotInheritAnEarlierAttemptsBytesOrDowntime()
    {
        var worker = Guid.NewGuid();
        var first = Observe(null, worker, 1, bytes: 50 * MiB, seconds: 5);
        var active = Observe(first, worker, 2, bytes: 70 * MiB, seconds: 7);
        var phase = new JobPhaseCheckpoint(OneLarge.Bytes, 0, 0, null, Backlog: OneLarge, Timing: active);
        Assert.Equal(70 * MiB, phase.UsableWorkerAttempt(stale: false)?.Bytes);
        Assert.True(phase.IsWorkerStale(Start.AddDays(21)));
        Assert.Null(phase.UsableWorkerAttempt(stale: true));

        var replacement = Observe(active, Guid.NewGuid(), 1, bytes: 1024, seconds: 1, received: Start.AddDays(21));
        Assert.Equal(1024, replacement.Last.Active?.Bytes);
        Assert.Equal(active.Large.LiveStreaming, replacement.Large.LiveStreaming);
        Assert.Same(replacement, Observe(replacement, worker, 3, bytes: 90 * MiB, seconds: 9));

        var sameWorkerRetry = Observe(replacement, replacement.Last.Generation, 2, bytes: 512, seconds: 1, attemptId: 2);
        Assert.Equal(512, sameWorkerRetry.Last.Active?.Bytes);
        Assert.Equal(replacement.Large, sameWorkerRetry.Large);
    }

    [Fact]
    public void MixedFilesUseTinyTimePerFileAndExplicitStreamingAndHandlingForLargerFiles()
    {
        var remaining = new PhaseBacklog(new(10, 0), new(1, MiB), default);
        var compatible = new EndpointTimingBuckets(Tiny: new(5, 0, 5), Small: new(2, 2 * MiB, 4, 20));
        var historyEstimate = AdaptiveEtaEstimator.Estimate(remaining, null, compatible, false, null);
        Assert.Equal(22, historyEstimate.Seconds);
        Assert.Equal(ProgressEstimateSource.Historical, historyEstimate.Source);

        var worker = Guid.NewGuid();
        var learned = AdaptiveEtaEstimator.Observe(null, new(worker, 1,
            new(Tiny: new(5, 0, 10), Small: new(5, 5 * MiB, 10, 10)), null), Start);
        var liveEstimate = AdaptiveEtaEstimator.Estimate(remaining, learned, compatible, false, null);
        Assert.Equal(24, liveEstimate.Seconds);
        Assert.Equal(ProgressEstimateSource.Live, liveEstimate.Source);
        Assert.Null(AdaptiveEtaEstimator.Estimate(remaining, learned, compatible, true, null).Seconds);
        Assert.Null(AdaptiveEtaEstimator.Estimate(remaining, null, null, false, null).Seconds);
    }

    [Fact]
    public void WorkerTallyRetiresCompletedAndFailedRowsBeforeFullJournalReconciliation()
    {
        var backlog = new PhaseBacklog(new(500_000, 500_000), default, default);
        var phase = new JobPhaseCheckpoint(backlog.Bytes, 0, 0, null,
            Backlog: backlog, PlannedWork: backlog);
        var checkpoint = new JobProgressCheckpoint(JobProgressCheckpoint.CurrentVersion, 0, 500_000,
            [], ["destination"], phase, phase, null, UseAdaptiveEta: true);
        var work = new EndpointBatchTally(new(Tiny: new(200_000, 200_000)), SucceededBytes: 195_000);
        var sample = new EndpointWorkerTiming(Guid.NewGuid(), 1, new(Tiny: new(195_000, 195_000, 390)), null, work);
        var progress = checkpoint.ObserveEndpointTiming(sample, null, Start).ToProgress(Start);

        Assert.Equal(195_000, progress.CopiedBytes);
        Assert.Equal(300_000, progress.RemainingCopyFiles);
        Assert.Equal(300_000, progress.RemainingCopyBytes);
        Assert.Equal(600, progress.CautiousCopyEtaSeconds);
        Assert.Null(progress.CautiousEtaSeconds);
    }

    [Fact]
    public void GroupKeepsUnknownChildrenInTheEstimateAndUsesAConservativeSum()
    {
        var first = new JobExecutionProgressDto(100, 0, 100, null, null, 30, Start,
            TotalVerifyBytes: 100, RemainingVerifyBytes: 100, CautiousCopyEtaSeconds: 20,
            CautiousVerifyEtaSeconds: 10, UsesAdaptiveEta: true, RemainingCopyFiles: 1, RemainingVerifyFiles: 1);
        var second = first with { CautiousEtaSeconds = null, CautiousVerifyEtaSeconds = null };
        var partial = JobExecutionProgressAggregator.Aggregate([first, second]);
        Assert.Equal(40, partial?.CautiousCopyEtaSeconds);
        Assert.Null(partial?.CautiousEtaSeconds);
        var known = JobExecutionProgressAggregator.Aggregate([first, first]);
        Assert.Equal(60, known?.CautiousEtaSeconds);
    }

    private static double? Estimate(AdaptivePhaseTiming timing) =>
        AdaptiveEtaEstimator.Estimate(OneLarge, timing, null, false, timing.Last.Active).Seconds;

    private static AdaptivePhaseTiming Observe(
        AdaptivePhaseTiming? previous, Guid worker, long seq, long bytes, double seconds,
        DateTimeOffset? received = null, long attemptId = 1) =>
        Assert.IsType<AdaptivePhaseTiming>(AdaptiveEtaEstimator.Observe(previous,
            new(worker, seq, new(), new(attemptId, "file", OneLarge.Bytes, bytes, seconds)),
            received ?? Start.AddSeconds(seconds)));
}
