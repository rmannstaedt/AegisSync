namespace AegisSync.Application;

public interface IEndpointWorkClient
{
    Task<EndpointOperationSubmission> SubmitPreparationAsync(
        EndpointPreparationRequest request,
        CancellationToken cancellationToken = default);

    Task<EndpointOperationStatusSnapshot?> GetOperationStatusAsync(
        EndpointOperationId operationId,
        CancellationToken cancellationToken = default);

    Task<EndpointOperationStatusSnapshot> CancelOperationAsync(
        EndpointOperationId operationId,
        CancellationToken cancellationToken = default);
}
