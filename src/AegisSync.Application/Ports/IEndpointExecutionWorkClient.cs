namespace AegisSync.Application;

// Delivers approved copy work and observes endpoint execution without granting arbitrary filesystem operations.
public interface IEndpointExecutionWorkClient
{
    // Bind observation to a previously published, signed request without publishing any work.
    Task<bool> TryResumeMirrorObservationAsync(string jobFolder, EndpointMirrorBatchRequest request,
        CancellationToken cancellationToken) => Task.FromResult(false);

    Task DeliverMirrorBatchAsync(string jobFolder, EndpointMirrorBatchRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This endpoint client does not support mirror work.");

    async Task DeliverCopyBatchAsync(
        string jobFolder, EndpointSourceTransferBatchRequest source,
        EndpointDestinationVerifyFinalizeBatchRequest destination, CancellationToken cancellationToken)
    {
        await SubmitSourceTransferBatchAsync(source, cancellationToken);
        await SubmitDestinationVerifyFinalizeBatchAsync(destination, cancellationToken);
    }

    bool NeedsCopyBatchDelivery(string runId) => false;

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

    string GetSourceProofPath(
        EndpointIdentity sourceEndpointId,
        EndpointOperationId sourceOperationId,
        string actionId);

    Task<EndpointExecutionStatusSnapshot?> GetExecutionStatusAsync(
        EndpointOperationId operationId,
        CancellationToken cancellationToken = default);

    Task<EndpointExecutionStatusSnapshot> CancelExecutionAsync(
        EndpointOperationId operationId,
        CancellationToken cancellationToken = default);
}
