namespace AegisSync.Application;

public interface IEndpointPreparationWorker
{
    Task<EndpointManifestResult> PrepareAsync(
        EndpointPreparationRequest request,
        string manifestPath,
        IProgress<EndpointPreparationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

public interface IEndpointRunPreparationWorker
{
    Task<EndpointPreparationResult> PrepareAsync(
        EndpointRunPreparationRequest request,
        IProgress<EndpointPreparationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
