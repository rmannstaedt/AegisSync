namespace AegisSync.Domain;

// Aggregates measured effort for one category of payload size.
public readonly record struct EndpointTimingBucket(
    long Files = 0, long Bytes = 0, double HandlingSeconds = 0, double StreamingSeconds = 0);

// Associates timing measurements with the size classes used for estimation.
public sealed record EndpointTimingBuckets(
    EndpointTimingBucket Tiny = default, EndpointTimingBucket Small = default, EndpointTimingBucket Large = default);

// Captures endpoint-local elapsed and streaming time for an observed file attempt.
public sealed record EndpointTimingAttempt(
    long AttemptId, string ActionId, long Size, long Bytes, double StreamingSeconds);

// Collects settled workload counts and measurements across a batch.
public sealed record EndpointBatchTally(EndpointTimingBuckets Settled, long SucceededBytes);

// Monotonic durations are local to this generation. Completed counters exclude abandoned attempts.
public sealed record EndpointWorkerTiming(
    Guid Generation, long Sequence, EndpointTimingBuckets Completed, EndpointTimingAttempt? Active,
    EndpointBatchTally? Work = null);
