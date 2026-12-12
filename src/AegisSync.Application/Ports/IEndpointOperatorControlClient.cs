namespace AegisSync.Application;

// Delivers operator intent to endpoints and observes their acknowledgement independently of job execution.
public interface IEndpointOperatorControlClient
{
    Task<bool> DeliverOperatorControlAsync(
        JobControlIntent intent, EndpointOperationId operation, EndpointIdentity endpoint,
        CancellationToken cancellationToken);
}
