namespace AegisSync.Application;

public interface IEndpointOperatorControlClient
{
    Task<bool> DeliverOperatorControlAsync(
        JobControlIntent intent, EndpointOperationId operation, EndpointIdentity endpoint,
        CancellationToken cancellationToken);
}
