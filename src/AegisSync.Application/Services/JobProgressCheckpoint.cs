namespace AegisSync.Application;

// Caches the current journal position and execution aggregates for bounded status reads.
public sealed record JobProgressCheckpoint(
    int Version, long Position, int TotalActions, int[] Counts, string[] DestinationRoots,
    JobPhaseCheckpoint Copy, JobPhaseCheckpoint Verify, DateTimeOffset? LastSampleAt, string? JobFolder = null,
    PerformanceHistoryKey? HistoryKey = null, bool UseAdaptiveEta = false)
{
    public const int CurrentVersion = 3;
    public Guid? CompletionRevision { get; init; }
    public int Count(ActionState state) => Counts[(int)state];

    internal bool Matches(JobMetadata metadata)
    {
        if (!JobStatuses.IsTerminal(metadata.Status))
            return CompletionRevision is null;
        if (CompletionRevision is not null && CompletionRevision != metadata.CompletionRevision)
            return false;
        var summary = metadata.CompletionSummary;
        return TotalActions == (summary?.Planned ?? metadata.PlannedActions) &&
            Count(ActionState.Failed) == (summary?.Failed ?? metadata.FailedActions) &&
            Count(ActionState.DestinationVerificationFailed) == (summary?.VerificationFailed ?? metadata.VerificationFailedActions) &&
            (summary is null || Count(ActionState.Finalized) == summary.Finalized && Count(ActionState.Skipped) == summary.Skipped) &&
            Counts.Select((count, index) => count == 0 || ActionStates.IsTerminal((ActionState)index)).All(match => match) &&
            Copy.IsSettled && Verify.IsSettled;
    }

    internal JobProgressCheckpoint Settled(JobMetadata metadata)
    {
        var summary = metadata.CompletionSummary;
        var terminal = new int[Counts.Length];
        terminal[(int)ActionState.Failed] = summary?.Failed ?? metadata.FailedActions;
        terminal[(int)ActionState.DestinationVerificationFailed] = summary?.VerificationFailed ?? metadata.VerificationFailedActions;
        terminal[(int)ActionState.Finalized] = summary?.Finalized ?? Count(ActionState.Finalized);
        terminal[(int)ActionState.Skipped] = summary?.Skipped ?? Count(ActionState.Skipped);
        return this with
        {
            CompletionRevision = metadata.CompletionRevision, TotalActions = summary?.Planned ?? metadata.PlannedActions,
            Counts = terminal, Copy = End(Copy), Verify = End(Verify)
        };

        static JobPhaseCheckpoint End(JobPhaseCheckpoint phase) =>
            phase with { RetiredBytes = phase.TotalBytes, Backlog = default, Attempt = null, Timing = null };
    }

    public JobExecutionProgressDto ToProgress(DateTimeOffset now, PerformanceHistoryRecord? history = null)
    {
        if (UseAdaptiveEta)
            return ToAdaptiveProgress(now, history);

        var stale = LastSampleAt is { } sample && now - sample > TimeSpan.FromSeconds(15);
        var copyBytes = Copy.VisibleBytes(stale);
        var verifyBytes = Verify.VisibleBytes(stale);
        var copyRate = stale ? null : Copy.Attempt?.MegabytesPerSecond ?? Copy.ObservedRate;
        var verifyRate = stale ? null : Verify.Attempt?.MegabytesPerSecond ?? Verify.ObservedRate;
        var seed = PerformanceEstimateSeeder.Seed(new(null, copyRate * 1_048_576,
            null, verifyRate * 1_048_576, null), history);
        var copyRemaining = Copy.RemainingBytes(stale);
        var verifyRemaining = Verify.RemainingBytes(stale);
        var copyEta = Estimate(copyRemaining, seed.CopyBytesPerSecond, stale);
        var verifyEta = Estimate(verifyRemaining, seed.VerifyBytesPerSecond, stale);
        var eta = copyEta + verifyEta;
        return new(Copy.TotalBytes, copyBytes, copyRemaining,
            copyRate, copyRate, eta, LastSampleAt, stale,
            TotalVerifyBytes: Verify.TotalBytes, VerifiedBytes: verifyBytes,
            RemainingVerifyBytes: verifyRemaining, CurrentVerifyMegabytesPerSecond: verifyRate,
            OneMinuteVerifyMegabytesPerSecond: verifyRate,
            EtaConfidence: eta is null ? EstimateConfidence.None : EstimateConfidence.Low,
            EtaEstimateSource: eta is null ? ProgressEstimateSource.None : seed.CombinedSource,
            HistoricalSampleCount: seed.HistoricalSampleCount,
            CautiousCopyEtaSeconds: copyEta, CautiousVerifyEtaSeconds: verifyEta);
    }

    public JobProgressCheckpoint ObserveEndpointTiming(
        EndpointWorkerTiming? copy, EndpointWorkerTiming? verify, DateTimeOffset received)
    {
        var copyTiming = copy is null ? Copy.Timing : AdaptiveEtaEstimator.Observe(Copy.Timing, copy, received);
        var verifyTiming = verify is null ? Verify.Timing : AdaptiveEtaEstimator.Observe(Verify.Timing, verify, received);
        if (ReferenceEquals(copyTiming, Copy.Timing) && ReferenceEquals(verifyTiming, Verify.Timing))
            return this;

        return this with { Copy = Copy with { Timing = copyTiming }, Verify = Verify with { Timing = verifyTiming } };
    }

    private JobExecutionProgressDto ToAdaptiveProgress(DateTimeOffset now, PerformanceHistoryRecord? history)
    {
        var copyStale = Copy.IsWorkerStale(now);
        var verifyStale = Verify.IsWorkerStale(now);
        var copyWork = Copy.EffectiveBacklog;
        var verifyWork = Verify.EffectiveBacklog;
        var copyActive = Copy.UsableWorkerAttempt(copyStale);
        var verifyActive = Verify.UsableWorkerAttempt(verifyStale);
        var copyEstimate = AdaptiveEtaEstimator.Estimate(copyWork, Copy.Timing,
            history?.AdaptiveTiming?.Copy, copyStale, copyActive);
        var verifyEstimate = AdaptiveEtaEstimator.Estimate(verifyWork, Verify.Timing,
            history?.AdaptiveTiming?.Verify, verifyStale, verifyActive);
        var seconds = copyEstimate.Seconds + verifyEstimate.Seconds;
        var copyRate = copyStale ? null : AdaptiveEtaEstimator.StreamingMegabytesPerSecond(Copy.Timing);
        var verifyRate = verifyStale ? null : AdaptiveEtaEstimator.StreamingMegabytesPerSecond(Verify.Timing);
        var sample = Copy.Timing?.ReceivedAt > Verify.Timing?.ReceivedAt
            ? Copy.Timing.ReceivedAt : Verify.Timing?.ReceivedAt ?? Copy.Timing?.ReceivedAt;
        var copyBytes = Math.Min(Copy.TotalBytes, Copy.EffectiveCreditedBytes + (copyActive?.Bytes ?? 0));
        var verifyBytes = Math.Min(Verify.TotalBytes, Verify.EffectiveCreditedBytes + (verifyActive?.Bytes ?? 0));
        return new(Copy.TotalBytes, copyBytes, Math.Max(0, copyWork.Bytes - (copyActive?.Bytes ?? 0)),
            copyRate, copyRate, seconds, sample ?? LastSampleAt, copyStale || verifyStale,
            TotalVerifyBytes: Verify.TotalBytes, VerifiedBytes: verifyBytes,
            RemainingVerifyBytes: Math.Max(0, verifyWork.Bytes - (verifyActive?.Bytes ?? 0)),
            CurrentVerifyMegabytesPerSecond: verifyRate, OneMinuteVerifyMegabytesPerSecond: verifyRate,
            EtaConfidence: seconds is > 0 ? EstimateConfidence.Low : EstimateConfidence.None,
            EtaEstimateSource: seconds is null ? ProgressEstimateSource.None :
                AdaptiveEtaEstimator.Combine(copyEstimate.Source, verifyEstimate.Source),
            HistoricalSampleCount: history?.AdaptiveTiming is null ? null : history.SampleCount,
            CautiousCopyEtaSeconds: copyEstimate.Seconds, CautiousVerifyEtaSeconds: verifyEstimate.Seconds,
            UsesAdaptiveEta: true, RemainingCopyFiles: copyWork.Files, RemainingVerifyFiles: verifyWork.Files,
            CopyEstimateSource: copyEstimate.Source, VerifyEstimateSource: verifyEstimate.Source);
    }

    private static double? Estimate(long remaining, double? bytesPerSecond, bool stale) =>
        remaining == 0 ? 0 : !stale && bytesPerSecond is > 0 ? remaining / bytesPerSecond : null;

    public static JobProgressCheckpoint Initial(SyncPlan plan)
    {
        var counts = new int[Enum.GetValues<ActionState>().Length];
        counts[(int)ActionState.Approved] = plan.Actions.Count;
        var backlog = MeasureBacklog(plan);
        var phase = new JobPhaseCheckpoint(backlog.Bytes, 0, 0, null, Backlog: backlog, PlannedWork: backlog);
        var receivers = plan.Actions.Where(PlanExecutionAdmission.IsApprovedWrite)
            .Select(action => plan.SyncMode == SyncMode.TwoWay ? action.TwoWayReview?.SourceSide : plan.SourceSide)
            .OfType<EndpointSide>().Distinct()
            .Select(source => TwoWayOperations.RootFor(plan, source.Opposite())).ToArray();
        return new(CurrentVersion, 0, plan.Actions.Count, counts, receivers,
            phase, phase, null);
    }

    public static PhaseBacklog MeasureBacklog(SyncPlan plan)
    {
        var backlog = new PhaseBacklog();
        foreach (var action in plan.Actions)
        {
            if (PlanExecutionAdmission.IsApprovedCopy(action))
                backlog = backlog.Adjust(Math.Max(0, action.ExpectedSizeBytes ?? 0), 1);
        }
        return backlog;
    }

}

// Tracks observed work and timing for one live execution phase.
public sealed record JobPhaseCheckpoint(
    long TotalBytes, long CreditedBytes, long RetiredBytes, JobProgressAttempt? Attempt, double? ObservedRate = null,
    PhaseBacklog Backlog = default, AdaptivePhaseTiming? Timing = null, PhaseBacklog PlannedWork = default)
{
    internal bool IsSettled => EffectiveBacklog.Files == 0 && Attempt is null && RemainingBytes(stale: true) == 0;
    public long VisibleBytes(bool stale) => Math.Min(TotalBytes, CreditedBytes + (stale ? 0 : Attempt?.Bytes ?? 0));
    public long RemainingBytes(bool stale) => Math.Max(0, TotalBytes - RetiredBytes - (stale ? 0 : Attempt?.Bytes ?? 0));

    internal PhaseBacklog EffectiveBacklog =>
        Timing?.Last.Work is { } work ? Backlog.ApplyWorkerSettlement(PlannedWork, work.Settled) : Backlog;

    internal long EffectiveCreditedBytes =>
        Math.Clamp(Math.Max(CreditedBytes, Timing?.Last.Work?.SucceededBytes ?? 0), 0, TotalBytes);

    public bool IsWorkerStale(DateTimeOffset now) =>
        EffectiveBacklog.Files > 0 && Timing is { Last.Active: not null } &&
        now - Timing.ReceivedAt > AdaptiveEtaEstimator.SampleLifetime;

    public EndpointTimingAttempt? UsableWorkerAttempt(bool stale) =>
        !stale && Timing?.Last.Active is { } active &&
        EffectiveBacklog.For(FileSizeBuckets.Classify(active.Size)).Files > 0 ? active : null;
}

// Distinguishes measurements from a particular file attempt so retries do not reuse progress.
public sealed record JobProgressAttempt(string ActionId, long Bytes, DateTimeOffset ObservedAt, double? MegabytesPerSecond);

// Reads and replaces the checkpoint derived from a run journal.
public interface IJobProgressCheckpointStore
{
    Task<JobProgressCheckpoint?> ReadAsync(CancellationToken cancellationToken);
    Task WriteAsync(JobProgressCheckpoint checkpoint, CancellationToken cancellationToken);
}
