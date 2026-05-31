namespace AegisSync.Application;

public sealed record HashOutcome(string AlgorithmName, string? Hash, FileStatus Status);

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

public sealed record HashProgress(long BytesHashed, long? TotalBytes);
