namespace AegisSync.Application;

public interface IEndpointRunPreparationWorker
{
    Task<EndpointPreparationResult> PrepareAsync(
        EndpointRunPreparationRequest request,
        IProgress<EndpointPreparationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
