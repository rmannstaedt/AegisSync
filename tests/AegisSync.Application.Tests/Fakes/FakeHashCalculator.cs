namespace AegisSync.Application.Tests;

public sealed class FakeHashCalculator : IHashCalculator
{
    private readonly Func<string, HashOutcome> _factory;

    public FakeHashCalculator(string fixedHash = "fake-hash-abc123")
        : this(_ => new HashOutcome("FAKE", fixedHash, FileStatus.Ok))
    {
    }

    public FakeHashCalculator(Func<string, HashOutcome> factory) => _factory = factory;

    public string AlgorithmName => "FAKE";

    public List<string> RequestedPaths { get; } = [];

    public Task<HashOutcome> ComputeAsync(string absolutePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequestedPaths.Add(absolutePath);
        return Task.FromResult(_factory(absolutePath));
    }
}
