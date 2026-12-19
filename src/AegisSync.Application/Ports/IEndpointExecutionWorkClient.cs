namespace AegisSync.Application;

// Delivers approved copy work and observes endpoint execution without granting arbitrary filesystem operations.
public interface IEndpointExecutionWorkClient
{
    /// <summary>Bind only to the same signed Mirror request. Never publish work during observation.</summary>
    Task<bool> TryResumeMirrorObservationAsync(string jobFolder, EndpointMirrorBatchRequest request,
        CancellationToken cancellationToken);

    Task DeliverMirrorBatchAsync(string jobFolder, EndpointMirrorBatchRequest request, CancellationToken cancellationToken);

    /// <summary>Deliver a verified pair of requests and retain enough evidence for retry after interruption.</summary>
    Task DeliverCopyBatchAsync(
        string jobFolder, EndpointSourceTransferBatchRequest source,
        EndpointDestinationVerifyFinalizeBatchRequest destination, CancellationToken cancellationToken);

    bool NeedsCopyBatchDelivery(string runId);

    string GetSourceProofPath(
        EndpointIdentity sourceEndpointId,
        EndpointOperationId sourceOperationId,
        string actionId);

    Task<EndpointExecutionStatusSnapshot?> GetExecutionStatusAsync(
        EndpointOperationId operationId,
        CancellationToken cancellationToken = default);

}
