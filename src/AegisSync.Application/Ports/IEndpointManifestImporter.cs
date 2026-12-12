namespace AegisSync.Application;

// Imports endpoint-owned scan evidence into the orchestrator's workspace for comparison.
public interface IEndpointManifestImporter
{
    Task<EndpointManifestImportResult> ImportManifestAsync(
        EndpointManifestResult manifest,
        CancellationToken cancellationToken = default);
}
