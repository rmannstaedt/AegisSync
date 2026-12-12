namespace AegisSync.Application;

// Each operation is consumed serially. Timing snapshots and counters are independent of its durable outcomes.
internal sealed class EndpointOperationTiming(TimeProvider time)
{
    private readonly Guid _generation = Guid.NewGuid();
    private readonly EndpointTimingBucket[] _completed = new EndpointTimingBucket[3];
    private readonly EndpointTimingBucket[] _settled = new EndpointTimingBucket[3];
    private long _succeededBytes;
    private (int Bucket, long Size, double Handling, double Streaming)? _measured;
    private long _sequence;
    private long _attempt;

    public Attempt Start(string actionId, long size)
    {
        _measured = null;
        return new(this, time, ++_attempt, actionId, size);
    }

    public void BeginPass(EndpointBatchTally? seed)
    {
        _measured = null;
        _settled[0] = seed?.Settled.Tiny ?? default;
        _settled[1] = seed?.Settled.Small ?? default;
        _settled[2] = seed?.Settled.Large ?? default;
        _succeededBytes = seed?.SucceededBytes ?? 0;
    }

    public void RecordOutcome(long size, bool succeeded)
    {
        ref var bucket = ref _settled[(int)FileSizeBuckets.Classify(size)];
        bucket = new(bucket.Files + 1, bucket.Bytes + size);
        if (succeeded)
            _succeededBytes += size;
    }

    public void CommitMeasurement()
    {
        if (_measured is not { } measurement)
            return;
        ref var bucket = ref _completed[measurement.Bucket];
        bucket = new(bucket.Files + 1, bucket.Bytes + measurement.Size,
            bucket.HandlingSeconds + measurement.Handling, bucket.StreamingSeconds + measurement.Streaming);
        _measured = null;
    }

    public EndpointBatchTally Tally() => new(new(_settled[0], _settled[1], _settled[2]), _succeededBytes);

    public EndpointWorkerTiming Capture(Attempt? active, long bytes) =>
        new(_generation, ++_sequence, new(_completed[0], _completed[1], _completed[2]),
            active?.Capture(bytes), Tally());

    // Measures streaming and handling time for one endpoint attempt.
    internal sealed class Attempt(
        EndpointOperationTiming owner, TimeProvider time, long id, string actionId, long size)
    {
        private readonly long _started = time.GetTimestamp();
        private long _streamStarted;
        private double _observerSeconds;
        private double _streamSeconds;

        public void StartStream() => _streamStarted = time.GetTimestamp();

        public void EndStream() => _streamSeconds = ElapsedStream;

        public async Task ReportAsync(Func<Task> publish)
        {
            var before = time.GetTimestamp();
            try { await publish(); }
            finally { _observerSeconds += time.GetElapsedTime(before).TotalSeconds; }
        }

        public EndpointTimingAttempt Capture(long bytes) =>
            new(id, actionId, size, Math.Clamp(bytes, 0, size), ElapsedStream);

        public void Finish()
        {
            var bucket = FileSizeBuckets.Classify(size);
            var active = Math.Max(0, time.GetElapsedTime(_started).TotalSeconds - _observerSeconds);
            var handling = bucket == FileSizeBucket.Tiny ? active : Math.Max(0, active - _streamSeconds);
            owner._measured = ((int)bucket, size, handling, bucket == FileSizeBucket.Tiny ? 0 : _streamSeconds);
        }

        private double ElapsedStream =>
            Math.Max(0, time.GetElapsedTime(_streamStarted).TotalSeconds - _observerSeconds);
    }
}
