namespace AegisSync.Application.Tests;

public sealed class FakeEndpointResultWriter : IEndpointResultWriter
{
    private readonly FakeFileSystem? _fs;
    public List<(EndpointResult Result, string Path)> Results { get; } = [];
    public List<(EndpointFailure Failure, string Path)> Failures { get; } = [];

    public FakeEndpointResultWriter(FakeFileSystem? fs = null) => _fs = fs;

    public Task WriteResultAsync(EndpointResult result, string filePath, CancellationToken cancellationToken = default)
    {
        Results.Add((result, filePath));
        _fs?.AddFile(filePath, "{}"u8.ToArray(), DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }

    public Task WriteFailureAsync(EndpointFailure failure, string filePath, CancellationToken cancellationToken = default)
    {
        Failures.Add((failure, filePath));
        _fs?.AddFile(filePath, "{}"u8.ToArray(), DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }
}
