namespace AegisSync.Application;

// Only absence returns null. A busy or invalid ownership record must block another launch.
public interface IEndpointRunJournal
{
    Task<EndpointRunCheckpoint?> ReadRunAsync(string path, CancellationToken ct);
    Task WriteRunAsync(string path, EndpointRunCheckpoint checkpoint, CancellationToken ct);
}

public sealed record EndpointRunCheckpoint(int Version, string EndpointId, EndpointRunClaim[] Claims);

// InterruptedAt survives restarts until execution really continues. Polling does not renew the deadline.
public sealed record EndpointRunClaim(string OperationId, string Launch, string? Signature,
    DateTimeOffset LastActive, DateTimeOffset? InterruptedAt = null, DateTimeOffset? PausedAt = null,
    long? PauseRevision = null);
