namespace AegisSync.Application;

public interface IEndpointWorkArtifactStore
{
    Task WriteRequestAsync(
        EndpointWorkRequest request,
        string path,
        CancellationToken cancellationToken = default);

    Task<EndpointWorkRequest> ReadRequestAsync(
        string path,
        CancellationToken cancellationToken = default);

    Task WriteProgressAsync(
        EndpointWorkProgress progress,
        string path,
        CancellationToken cancellationToken = default);

    Task<EndpointWorkProgress> ReadProgressAsync(
        string path,
        CancellationToken cancellationToken = default);

    Task AppendActivityAsync(
        EndpointWorkActivity activity,
        string path,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EndpointWorkActivity>> ReadActivityAsync(
        string path,
        long afterSequenceNumber,
        CancellationToken cancellationToken = default);

    Task WriteResultAsync(
        EndpointWorkResult result,
        string path,
        CancellationToken cancellationToken = default);

    bool ResultExists(string path);

    Task<EndpointWorkResult> ReadResultAsync(
        string path,
        CancellationToken cancellationToken = default);

    Task WriteItemStateAsync(
        EndpointWorkItemState state,
        string path,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Endpoint item state persistence is not implemented by this artifact store.");

    Task<EndpointWorkItemState?> TryReadItemStateAsync(
        string path,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<EndpointWorkItemState?>(null);

    Task<IReadOnlyList<EndpointWorkItemState>> ReadItemStatesAsync(
        string directory,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<EndpointWorkItemState>>(Array.Empty<EndpointWorkItemState>());

    Task WriteSourceProofAsync(
        EndpointSourceProof proof,
        string path,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Endpoint source proof persistence is not implemented by this artifact store.");

    Task<EndpointSourceProof?> TryReadSourceProofAsync(
        string path,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<EndpointSourceProof?>(null);
}
