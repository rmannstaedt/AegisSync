namespace AegisSync.Application;

public interface IEndpointManifestImporter
{
    Task<EndpointManifestImportResult> ImportManifestAsync(
        EndpointManifestResult manifest,
        CancellationToken cancellationToken = default);
}
