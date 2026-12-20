namespace AegisSync.Application;

// Copy coordination fixtures model each side separately. Any Mirror dispatch is a test failure.
internal interface ICopyTestClient : IEndpointExecutionWorkClient
{
    Task<EndpointOperationSubmission> SubmitSourceTransferBatchAsync(
        EndpointSourceTransferBatchRequest request, CancellationToken cancellationToken);

    Task<EndpointOperationSubmission> SubmitDestinationVerifyFinalizeBatchAsync(
        EndpointDestinationVerifyFinalizeBatchRequest request, CancellationToken cancellationToken);

    async Task IEndpointExecutionWorkClient.DeliverCopyBatchAsync(
        string jobFolder, EndpointSourceTransferBatchRequest source,
        EndpointDestinationVerifyFinalizeBatchRequest destination, CancellationToken cancellationToken)
    {
        await SubmitSourceTransferBatchAsync(source, cancellationToken);
        await SubmitDestinationVerifyFinalizeBatchAsync(destination, cancellationToken);
    }

    bool IEndpointExecutionWorkClient.NeedsCopyBatchDelivery(string runId) => false;

    Task<bool> IEndpointExecutionWorkClient.TryResumeMirrorObservationAsync(
        string jobFolder, EndpointMirrorBatchRequest request, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected Mirror observation.");

    Task IEndpointExecutionWorkClient.DeliverMirrorBatchAsync(
        string jobFolder, EndpointMirrorBatchRequest request, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected Mirror dispatch.");
}
