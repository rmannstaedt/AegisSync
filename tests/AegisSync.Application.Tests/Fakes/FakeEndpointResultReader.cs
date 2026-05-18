namespace AegisSync.Application.Tests;

// Reads from FakeEndpointResultWriter's recorded calls so tests don't need to round-trip JSON.
public sealed class FakeEndpointResultReader : IEndpointResultReader
{
    private readonly FakeEndpointResultWriter _writer;

    public FakeEndpointResultReader(FakeEndpointResultWriter writer) => _writer = writer;

    public Task<EndpointResult?> TryReadResultAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var match = _writer.Results.FirstOrDefault(r => string.Equals(r.Path, filePath, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult<EndpointResult?>(match.Result);
    }

    public Task<EndpointFailure?> TryReadFailureAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var match = _writer.Failures.FirstOrDefault(f => string.Equals(f.Path, filePath, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult<EndpointFailure?>(match.Failure);
    }
}
