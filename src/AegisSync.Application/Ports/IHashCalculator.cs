namespace AegisSync.Application;

public interface IHashCalculator
{
    string AlgorithmName { get; }
    Task<string> ComputeAsync(Stream stream, CancellationToken cancellationToken = default);
}
