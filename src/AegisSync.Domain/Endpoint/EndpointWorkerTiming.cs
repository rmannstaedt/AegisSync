namespace AegisSync.Domain;

public readonly record struct EndpointTimingBucket(
    long Files = 0, long Bytes = 0, double HandlingSeconds = 0, double StreamingSeconds = 0);

public sealed record EndpointTimingBuckets(
    EndpointTimingBucket Tiny = default, EndpointTimingBucket Small = default, EndpointTimingBucket Large = default);

public sealed record EndpointTimingAttempt(
    long AttemptId, string ActionId, long Size, long Bytes, double StreamingSeconds);

public sealed record EndpointBatchTally(EndpointTimingBuckets Settled, long SucceededBytes);

// Monotonic durations are local to this generation. Completed counters exclude abandoned attempts.
public sealed record EndpointWorkerTiming(
    Guid Generation, long Sequence, EndpointTimingBuckets Completed, EndpointTimingAttempt? Active,
    EndpointBatchTally? Work = null);
