namespace AegisSync.Application;

// Returns the algorithm and digest, or records that a stable file could not be proved.
public sealed record HashOutcome(string AlgorithmName, string? Hash, FileStatus Status);

// Computes a streaming content digest and reports instability observed during the read.
public interface IHashCalculator
{
    string AlgorithmName { get; }

    /// <summary>
    /// Hash the file at <paramref name="absolutePath"/>. Captures size and modified-utc
    /// before and after the read. If either drifts, returns <see cref="FileStatus.Unstable"/>
    /// with no trusted hash (SR-FILE-003).
    /// </summary>
    Task<HashOutcome> ComputeAsync(
        string absolutePath,
        CancellationToken cancellationToken = default,
        IProgress<HashProgress>? progress = null);
}

// Reports byte progress while the hasher reads a file.
public sealed record HashProgress(long BytesHashed, long? TotalBytes);
