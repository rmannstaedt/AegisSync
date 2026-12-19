using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace AegisSync.Service.Tests;

// Each outer traversal or hash call owns its own observation, including overlapping calls.
internal sealed class PreparationScanRecorder : IHashCalculator
{
    private readonly ConcurrentQueue<Observation> _finished = new();
    private readonly StreamingSha256HashCalculator _hash = new();
    private long _started;

    public string AlgorithmName => _hash.AlgorithmName;
    public Action<string, string>? BeforeTraversal { get; set; }
    public bool SimulateReceiverMismatch { get; set; }
    public long Checkpoint() => Interlocked.Read(ref _started);
    public Observation[] Since(long checkpoint) => _finished.Where(entry => entry.Start > checkpoint).ToArray();
    public IFileSystemReader Reader(string endpoint) => new CountingReader(this, endpoint, new FileSystemReader());

    public Task<HashOutcome> ComputeAsync(string path, CancellationToken ct = default, IProgress<HashProgress>? progress = null) =>
        RecordHashAsync(path, verified: false, ct, progress);

    public Task<HashOutcome> ComputeVerifiedPathAsync(string path, CancellationToken ct, IProgress<HashProgress>? progress = null) =>
        RecordHashAsync(path, verified: true, ct, progress);

    private async Task<HashOutcome> RecordHashAsync(string path, bool verified, CancellationToken ct, IProgress<HashProgress>? progress)
    {
        var start = Interlocked.Increment(ref _started);
        var bytes = 0L;
        var completed = false;
        string? digest = null;
        var observe = new InlineProgress(value =>
        {
            bytes = value.BytesHashed;
            progress?.Report(value);
        });
        try
        {
            var result = verified
                ? await _hash.ComputeVerifiedPathAsync(path, ct, observe)
                : await _hash.ComputeAsync(path, ct, observe);
            if (SimulateReceiverMismatch && !verified)
                result = result with { Hash = new string('0', 64) };
            completed = true;
            digest = result.Status == FileStatus.Ok ? result.Hash : null;
            return result;
        }
        finally
        {
            _finished.Enqueue(new(start, verified ? "verified hash" : "hash", path, null,
                completed, ct.IsCancellationRequested, bytes, digest));
        }
    }

    internal sealed record Observation(long Start, string Kind, string Path, string? Endpoint,
        bool Completed, bool Cancelled, long Bytes = 0, string? Digest = null);

    private sealed class InlineProgress(Action<HashProgress> callback) : IProgress<HashProgress>
    {
        public void Report(HashProgress value) => callback(value);
    }

    private sealed class CountingReader(PreparationScanRecorder recorder, string endpoint, IFileSystemReader inner)
        : IFileSystemReader
    {
        public IAsyncEnumerable<FileSystemEntry> EnumerateAsync(string root, CancellationToken ct = default) =>
            ObserveAsync(inner.EnumerateAsync(root, ct), root, "files", ct);

        public IAsyncEnumerable<FileSystemEntry> EnumerateTreeAsync(string root, CancellationToken ct = default) =>
            ObserveAsync(inner.EnumerateTreeAsync(root, ct), root, "tree", ct);

        private async IAsyncEnumerable<FileSystemEntry> ObserveAsync(IAsyncEnumerable<FileSystemEntry> entries,
            string root, string kind, [EnumeratorCancellation] CancellationToken ct)
        {
            var start = Interlocked.Increment(ref recorder._started);
            var completed = false;
            try
            {
                recorder.BeforeTraversal?.Invoke(endpoint, root);
                await foreach (var entry in entries.WithCancellation(ct))
                    yield return entry;
                completed = true;
            }
            finally
            {
                recorder._finished.Enqueue(new(start, kind, root, endpoint, completed, ct.IsCancellationRequested));
            }
        }
    }
}
