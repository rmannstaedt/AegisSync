namespace AegisSync.Application;

// Reads only the authenticated local copy of a batch whose publication was attempted.
public interface IEndpointDispatchReader
{
    Task<EndpointWorkRequest?> ReadDispatchAsync(JobHandle job, EndpointOperationId operation, CancellationToken ct);
}
