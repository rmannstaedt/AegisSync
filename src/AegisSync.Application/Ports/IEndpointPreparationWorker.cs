namespace AegisSync.Application;

// Starts endpoint-local preparation and returns the manifests and progress produced by that endpoint.
public interface IEndpointRunPreparationWorker
{
    Task<EndpointPreparationResult> PrepareAsync(
        EndpointRunPreparationRequest request,
        IProgress<EndpointPreparationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
