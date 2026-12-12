namespace AegisSync.Application;

public sealed class EndpointCoordinatedStagedExecutorOptions
{
    public EndpointIdentity SourceEndpointId => ManagedEndpointRoles.Source;
    public EndpointIdentity DestinationEndpointId => ManagedEndpointRoles.Destination;
    public EndpointPathNamespaces PathNamespaces { get; init; } = EndpointPathNamespaces.Shared;
    public string? DestinationStagingRoot { get; init; }
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(500);
    // Bounds one observation pass. The orchestrator follows deferred batches to their durable results.
    public TimeSpan PerActionTimeout { get; init; } = TimeSpan.FromMinutes(5);
    public bool DeferBatchObservation { get; init; }
}
