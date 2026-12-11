namespace AegisSync.Application;

public interface IEndpointWorkArtifactStore
{
    EndpointRequestStamp? GetRequestStamp(string path) => null;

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

    Task WriteFinalizationIntentAsync(
        EndpointFinalizationIntent intent, string path, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Endpoint finalization intent persistence is not implemented.");

    Task<EndpointFinalizationIntent?> TryReadFinalizationIntentAsync(
        string path, CancellationToken cancellationToken) =>
        Task.FromResult<EndpointFinalizationIntent?>(null);

    Task<EndpointDestinationCursor?> ReadDestinationCursorAsync(string path, CancellationToken cancellationToken) =>
        Task.FromResult<EndpointDestinationCursor?>(null);

    Task WriteDestinationCursorAsync(
        EndpointDestinationCursor cursor, string path, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed record EndpointDestinationCursor(
    string OperationId, string? Signature, int NextItem, EndpointBatchTally? Work = null);
public sealed record EndpointRequestStamp(FileObjectIdentity Identity, long Length, DateTimeOffset ModifiedAt);

public sealed record EndpointFinalizationIntent(
    int Version,
    string OperationId,
    string EndpointId,
    string? RunId,
    string? ActionId,
    int Attempt,
    EndpointWorkAuthorization? Authorization,
    string StagedPath,
    string DestinationPath,
    FileObjectIdentity StagedIdentity,
    DateTimeOffset StagedLastModifiedUtc,
    FileObjectIdentity? PriorDestinationIdentity,
    long Size,
    string Checksum,
    string Algorithm,
    DateTimeOffset LastModifiedUtc,
    FinalizationMode? Mode,
    long? ExpectedDestinationSize,
    DateTimeOffset? ExpectedDestinationLastModifiedUtc);
