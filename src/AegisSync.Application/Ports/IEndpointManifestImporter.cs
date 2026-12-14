namespace AegisSync.Application;

// Imports endpoint-owned scan evidence into the orchestrator's workspace for comparison.
public interface IEndpointManifestImporter
{
    // Execution only needs a validated in-memory observation, never a new workspace file per poll.
    Task<ManifestDocument> ReadVerifiedAsync(EndpointManifestResult manifest, CancellationToken ct) =>
        throw new NotSupportedException("Execution requires verified endpoint manifests.");

    Task<EndpointManifestImportResult> ImportManifestAsync(
        EndpointManifestResult manifest,
        CancellationToken cancellationToken = default);
}
