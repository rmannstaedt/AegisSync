namespace AegisSync.Application.Tests;

// Provides a controllable hash calculator so the test can exercise its caller in isolation.
public sealed class FakeHashCalculator : IHashCalculator
{
    private readonly Func<string, HashOutcome> _factory;

    public FakeHashCalculator(string fixedHash = "fake-hash-abc123")
        : this(_ => new HashOutcome("FAKE", fixedHash, FileStatus.Ok))
    {
    }

    public FakeHashCalculator(Func<string, HashOutcome> factory) => _factory = factory;

    public string AlgorithmName => "FAKE";

    public HashOutcome? FixedOutcome { get; set; }

    public List<string> RequestedPaths { get; } = [];

    public Action<string, IProgress<HashProgress>?>? OnCompute { get; set; }

    public Task<HashOutcome> ComputeAsync(
        string absolutePath,
        CancellationToken cancellationToken = default,
        IProgress<HashProgress>? progress = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequestedPaths.Add(absolutePath);
        OnCompute?.Invoke(absolutePath, progress);
        return Task.FromResult(FixedOutcome ?? _factory(absolutePath));
    }
}
