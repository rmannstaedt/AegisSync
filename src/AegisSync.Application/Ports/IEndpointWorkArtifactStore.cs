namespace AegisSync.Application;

// Persists endpoint requests, progress, proofs, recovery state and results at their protocol locations.
public interface IEndpointWorkArtifactStore : IEndpointLockJournal, IEndpointRunJournal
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
        IReadOnlyList<EndpointWorkActivity> activities,
        string path,
        CancellationToken cancellationToken = default);

    Task WriteResultAsync(
        EndpointWorkResult result,
        string path,
        CancellationToken cancellationToken = default);

    bool ResultExists(string path);

    /// <summary>Read terminal identity, status and time independently of individual item proof.
    /// This can retire a request but cannot establish successful verification.</summary>
    Task<EndpointWorkResult> ReadResultEnvelopeAsync(string path, CancellationToken cancellationToken);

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

    Task WriteMirrorIntentAsync(EndpointMirrorIntent intent, string path, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Mirror intent persistence is not implemented.");

    Task<EndpointMirrorIntent?> TryReadMirrorIntentAsync(string path, CancellationToken cancellationToken) =>
        Task.FromResult<EndpointMirrorIntent?>(null);

    Task<EndpointDestinationCursor?> ReadDestinationCursorAsync(string path, CancellationToken cancellationToken) =>
        Task.FromResult<EndpointDestinationCursor?>(null);

    Task WriteDestinationCursorAsync(
        EndpointDestinationCursor cursor, string path, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Persist prior ownership before returning a working request to the queue.</summary>
    Task WriteRecoveredClaimAsync(EndpointRecoveredClaim claim, string path, CancellationToken cancellationToken);

    /// <summary>Only absence means the operation may be new. A read failure must propagate.</summary>
    Task<EndpointRecoveredClaim?> TryReadRecoveredClaimAsync(string path, CancellationToken cancellationToken);
}

// A recovered request without an active checkpoint is still interrupted. Authorization is checked separately.
public sealed record EndpointRecoveredClaim(string OperationId, string EndpointId, string RunId,
    string? Signature = null, DateTimeOffset? InterruptedAt = null);

// Records how far one signed destination batch progressed before yielding.
public sealed record EndpointDestinationCursor(
    string OperationId, string? Signature, int NextItem, EndpointBatchTally? Work = null);
// Identifies durable request evidence when comparing endpoint artifact observations.
public sealed record EndpointRequestStamp(FileObjectIdentity Identity, long Length, DateTimeOffset ModifiedAt);

// Binds an endpoint's durable removal decision to the exact signed request and filesystem object.
public sealed record EndpointMirrorIntent(
    string RequestSignature, string ActionId, string DestinationPath, FileObjectIdentity Identity,
    string? HoldingSlot = null, string? HoldingPath = null, bool Held = false, MirrorFileDisposition? Disposition = null);

// Records the verified staged identity and expected destination before a rename can take effect.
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
    DateTimeOffset? ExpectedDestinationLastModifiedUtc,
    string? ExpectedDestinationChecksum = null)
{
    public VerifiedCopyRoots? VerifiedCopyRoots { get; init; }
}
