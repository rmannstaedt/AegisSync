namespace AegisSync.Application;

public interface IEndpointResultWriter
{
    Task WriteResultAsync(EndpointResult result, string filePath, CancellationToken cancellationToken = default);
    Task WriteFailureAsync(EndpointFailure failure, string filePath, CancellationToken cancellationToken = default);
}
