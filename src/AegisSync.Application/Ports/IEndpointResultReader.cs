namespace AegisSync.Application;

public interface IEndpointResultReader
{
    Task<EndpointResult?> TryReadResultAsync(string filePath, CancellationToken cancellationToken = default);
    Task<EndpointFailure?> TryReadFailureAsync(string filePath, CancellationToken cancellationToken = default);
}
