namespace AegisSync.Application.Tests;

public sealed class FakeHashCalculator : IHashCalculator
{
    private readonly string _fixedHash;

    public FakeHashCalculator(string fixedHash = "fake-hash-abc123") => _fixedHash = fixedHash;

    public string AlgorithmName => "FAKE";

    public Task<string> ComputeAsync(Stream stream, CancellationToken cancellationToken = default)
        => Task.FromResult(_fixedHash);
}
