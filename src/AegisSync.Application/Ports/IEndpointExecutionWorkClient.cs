namespace AegisSync.Application;

public interface IEndpointExecutionWorkClient
{
    Task<EndpointOperationSubmission> SubmitSourcePushAsync(
        EndpointSourcePushRequest request,
        CancellationToken cancellationToken = default);

    Task<EndpointOperationSubmission> SubmitSourceTransferBatchAsync(
        EndpointSourceTransferBatchRequest request,
        CancellationToken cancellationToken = default);

    Task<EndpointOperationSubmission> SubmitDestinationVerifyFinalizeAsync(
        EndpointDestinationVerifyFinalizeRequest request,
        CancellationToken cancellationToken = default);

    Task<EndpointOperationSubmission> SubmitDestinationVerifyFinalizeBatchAsync(
        EndpointDestinationVerifyFinalizeBatchRequest request,
        CancellationToken cancellationToken = default);

    Task<EndpointExecutionStatusSnapshot?> GetExecutionStatusAsync(
        EndpointOperationId operationId,
        CancellationToken cancellationToken = default);

    Task<EndpointExecutionStatusSnapshot> CancelExecutionAsync(
        EndpointOperationId operationId,
        CancellationToken cancellationToken = default);
}
