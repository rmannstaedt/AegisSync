namespace AegisSync.Application;

// Counts completed bytes and files that support the current estimate.
public readonly record struct PhaseWork(long Files, long Bytes)
{
    public PhaseWork Adjust(long files, long bytes) => new(Math.Max(0, Files + files), Math.Max(0, Bytes + bytes));
}

// Tracks remaining payloads by size class so the estimate can separate stream and per-file costs.
public readonly record struct PhaseBacklog(PhaseWork Tiny, PhaseWork Small, PhaseWork Large)
{
    public PhaseWork For(FileSizeBucket bucket) => bucket switch
    {
        FileSizeBucket.Tiny => Tiny,
        FileSizeBucket.Small => Small,
        _ => Large
    };

    public PhaseBacklog Adjust(long size, int direction) => FileSizeBuckets.Classify(size) switch
    {
        FileSizeBucket.Tiny => this with { Tiny = Tiny.Adjust(direction, size * direction) },
        FileSizeBucket.Small => this with { Small = Small.Adjust(direction, size * direction) },
        _ => this with { Large = Large.Adjust(direction, size * direction) }
    };

    public long Files => Tiny.Files + Small.Files + Large.Files;
    public long Bytes => Tiny.Bytes + Small.Bytes + Large.Bytes;

    public PhaseBacklog ApplyWorkerSettlement(PhaseBacklog original, EndpointTimingBuckets settled) => new(
        Remaining(Tiny, original.Tiny, settled.Tiny),
        Remaining(Small, original.Small, settled.Small),
        Remaining(Large, original.Large, settled.Large));

    private static PhaseWork Remaining(PhaseWork current, PhaseWork original, EndpointTimingBucket settled) =>
        new(Math.Min(current.Files, Math.Max(0, original.Files - Math.Max(0, settled.Files))),
            Math.Min(current.Bytes, Math.Max(0, original.Bytes - Math.Max(0, settled.Bytes))));
}

// Carries active and completed timing evidence for one execution phase.
public sealed record AdaptivePhaseTiming(
    EndpointWorkerTiming Last, DateTimeOffset ReceivedAt, Guid[] RetiredGenerations,
    EndpointTimingBuckets Completed, AdaptiveBucketCost Tiny, AdaptiveBucketCost Small, AdaptiveBucketCost Large)
{
    public AdaptiveBucketCost For(FileSizeBucket bucket) => bucket switch
    {
        FileSizeBucket.Tiny => Tiny,
        FileSizeBucket.Small => Small,
        _ => Large
    };
}

// Stores streaming and handling measurements for one size class.
public readonly record struct AdaptiveBucketCost(
    double? Handling = null, double? Streaming = null, long CompletedFiles = 0, int ByteWindows = 0)
{
    public double? LiveHandling => CompletedFiles >= 5 ? Handling : null;
    public double? LiveStreaming => ByteWindows >= 2 ? Streaming : null;
}

// Carries measured copy and verification timing for the run.
public sealed record AdaptiveRunTiming(EndpointTimingBuckets? Copy, EndpointTimingBuckets? Verify);

// Estimates remaining copy and verification time from observed work and historical samples.
public static class AdaptiveEtaEstimator
{
    private static readonly FileSizeBucket[] Buckets = [FileSizeBucket.Tiny, FileSizeBucket.Small, FileSizeBucket.Large];
    public static readonly TimeSpan SampleLifetime = TimeSpan.FromSeconds(30);

    public static AdaptivePhaseTiming? Observe(
        AdaptivePhaseTiming? previous, EndpointWorkerTiming sample, DateTimeOffset received)
    {
        if (sample.Generation == Guid.Empty || sample.Sequence <= 0 ||
            (previous is not null && previous.RetiredGenerations.Contains(sample.Generation)))
            return previous;
        var sameWorker = previous?.Last.Generation == sample.Generation;
        if (sameWorker && sample.Sequence <= previous!.Last.Sequence)
            return previous;
        var baseline = sameWorker ? previous!.Last.Completed : new EndpointTimingBuckets();
        if (sample.Completed is null || Buckets.Any(bucket => !ValidDelta(For(sample.Completed, bucket), For(baseline, bucket))))
            return previous;

        var active = sample.Active;
        if (active is not null && (active.AttemptId <= 0 || string.IsNullOrWhiteSpace(active.ActionId) ||
            active.Bytes < 0 || active.Bytes > active.Size || !ValidDuration(active.StreamingSeconds)))
            active = null;
        var priorAttempt = sameWorker ? previous!.Last.Active : null;
        var sameAttempt = active is not null && priorAttempt?.AttemptId == active.AttemptId &&
            priorAttempt.ActionId == active.ActionId && priorAttempt.Size == active.Size;
        var attemptBytes = sameAttempt ? active!.Bytes - priorAttempt!.Bytes : 0;
        var attemptSeconds = sameAttempt ? active!.StreamingSeconds - priorAttempt!.StreamingSeconds : 0;
        if (sameAttempt && (attemptBytes < 0 || attemptSeconds < 0))
            return previous;

        var retired = previous?.RetiredGenerations ?? [];
        if (previous is not null && !sameWorker)
            retired = [previous.Last.Generation, .. retired.Take(3)];
        var accumulated = previous?.Completed ?? new();
        var tiny = Delta(sample.Completed.Tiny, baseline.Tiny);
        var small = Delta(sample.Completed.Small, baseline.Small);
        var large = Delta(sample.Completed.Large, baseline.Large);
        var activeBucket = active is null ? FileSizeBucket.Tiny : FileSizeBuckets.Classify(active.Size);

        return new(sample with { Active = active, Work = MoreComplete(previous?.Last.Work, sample.Work) }, received, retired,
            new(Add(accumulated.Tiny, tiny), Add(accumulated.Small, small), Add(accumulated.Large, large)),
            Update(previous?.Tiny ?? default, tiny, 0, 0),
            Update(previous?.Small ?? default, small, activeBucket == FileSizeBucket.Small ? attemptBytes : 0, attemptSeconds),
            Update(previous?.Large ?? default, large, activeBucket == FileSizeBucket.Large ? attemptBytes : 0, attemptSeconds));
    }

    private static EndpointBatchTally? MoreComplete(EndpointBatchTally? prior, EndpointBatchTally? next)
    {
        if (next?.Settled is null)
            return prior;
        if (prior is null)
            return next;
        return new(new(MaxWork(prior.Settled.Tiny, next.Settled.Tiny), MaxWork(prior.Settled.Small, next.Settled.Small),
            MaxWork(prior.Settled.Large, next.Settled.Large)), Math.Max(prior.SucceededBytes, next.SucceededBytes));
    }

    private static EndpointTimingBucket MaxWork(EndpointTimingBucket prior, EndpointTimingBucket next) =>
        new(Math.Max(prior.Files, next.Files), Math.Max(prior.Bytes, next.Bytes));

    public static (double? Seconds, ProgressEstimateSource Source) Estimate(
        PhaseBacklog backlog, AdaptivePhaseTiming? timing, EndpointTimingBuckets? history, bool stale,
        EndpointTimingAttempt? active)
    {
        if (backlog.Files == 0)
            return (0, ProgressEstimateSource.None);
        if (stale)
            return (null, ProgressEstimateSource.None);

        var source = ProgressEstimateSource.None;
        var seconds = 0d;
        foreach (var bucket in Buckets)
        {
            var work = backlog.For(bucket);
            if (work.Files == 0)
                continue;

            var cost = timing?.For(bucket) ?? default;
            var seed = history is null ? default : For(history, bucket);
            var activeHere = active is not null && bucket == FileSizeBuckets.Classify(active.Size);
            var streamingBytes = Math.Max(0, work.Bytes - (activeHere ? active!.Bytes : 0));
            var handling = cost.LiveHandling;
            var estimatedFromHistory = handling is null && seed.Files > 0;
            if (estimatedFromHistory)
                handling = seed.HandlingSeconds / seed.Files;
            // Opening an in-flight file has already happened. Its remaining commit is shown as finalization.
            if (handling is null && activeHere && bucket != FileSizeBucket.Tiny && work.Files == 1)
                handling = 0;
            if (handling is null)
                return (null, ProgressEstimateSource.None);

            source = Combine(source, estimatedFromHistory ? ProgressEstimateSource.Historical : ProgressEstimateSource.Live);
            seconds += work.Files * handling.Value;
            if (streamingBytes == 0 || bucket == FileSizeBucket.Tiny)
                continue;

            var streaming = cost.LiveStreaming ??
                timing?.For(bucket == FileSizeBucket.Small ? FileSizeBucket.Large : FileSizeBucket.Small).LiveStreaming;
            estimatedFromHistory = streaming is null && seed.Bytes > 0 && seed.StreamingSeconds > 0;
            if (estimatedFromHistory)
                streaming = seed.StreamingSeconds / seed.Bytes;
            if (streaming is null)
                return (null, ProgressEstimateSource.None);
            source = Combine(source, estimatedFromHistory ? ProgressEstimateSource.Historical : ProgressEstimateSource.Live);
            seconds += streamingBytes * streaming.Value;
        }

        return double.IsFinite(seconds) ? (seconds, source) : (null, ProgressEstimateSource.None);
    }

    public static double? StreamingMegabytesPerSecond(AdaptivePhaseTiming? timing) =>
        (timing?.Large.LiveStreaming ?? timing?.Small.LiveStreaming) is > 0 and var secondsPerByte
            ? 1 / secondsPerByte / 1_048_576 : null;

    public static ProgressEstimateSource Combine(ProgressEstimateSource a, ProgressEstimateSource b) =>
        a == ProgressEstimateSource.None ? b : b == ProgressEstimateSource.None || a == b ? a : ProgressEstimateSource.Mixed;

    public static EndpointTimingBucket For(EndpointTimingBuckets buckets, FileSizeBucket size) =>
        size switch { FileSizeBucket.Tiny => buckets.Tiny, FileSizeBucket.Small => buckets.Small, _ => buckets.Large };

    private static AdaptiveBucketCost Update(
        AdaptiveBucketCost prior, EndpointTimingBucket completed, long activeBytes, double activeSeconds)
    {
        var handling = completed.Files > 0 ? completed.HandlingSeconds / completed.Files : (double?)null;
        var (bytes, seconds) = activeBytes > 0 && activeSeconds > 0
            ? (activeBytes, activeSeconds)
            : (completed.Bytes, completed.StreamingSeconds);
        var enoughToTrack = bytes > 0 && seconds > 0;
        return new(
            Smooth(prior.Handling, handling, completed.HandlingSeconds + completed.StreamingSeconds),
            Smooth(prior.Streaming, enoughToTrack ? seconds / bytes : null, seconds),
            prior.CompletedFiles + completed.Files,
            Math.Min(2, prior.ByteWindows + (enoughToTrack ? (activeBytes > 0 ? 1 : (int)Math.Min(completed.Files, 2)) : 0)));
    }

    private static double? Smooth(double? before, double? sample, double activeSeconds)
    {
        if (sample is null)
            return before;
        return before is null ? sample : before + (sample - before) * (1 - Math.Pow(2, -activeSeconds / 30));
    }

    private static bool ValidDelta(EndpointTimingBucket current, EndpointTimingBucket prior) =>
        current.Files >= prior.Files && current.Bytes >= prior.Bytes &&
        current.HandlingSeconds >= prior.HandlingSeconds && ValidDuration(current.HandlingSeconds) &&
        current.StreamingSeconds >= prior.StreamingSeconds && ValidDuration(current.StreamingSeconds);

    private static bool ValidDuration(double seconds) => double.IsFinite(seconds) && seconds >= 0;

    private static EndpointTimingBucket Delta(EndpointTimingBucket a, EndpointTimingBucket b) =>
        new(a.Files - b.Files, a.Bytes - b.Bytes, a.HandlingSeconds - b.HandlingSeconds, a.StreamingSeconds - b.StreamingSeconds);

    private static EndpointTimingBucket Add(EndpointTimingBucket a, EndpointTimingBucket b) =>
        new(a.Files + b.Files, a.Bytes + b.Bytes, a.HandlingSeconds + b.HandlingSeconds, a.StreamingSeconds + b.StreamingSeconds);
}
