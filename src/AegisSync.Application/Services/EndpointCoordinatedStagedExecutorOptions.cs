namespace AegisSync.Application;

public sealed class EndpointCoordinatedStagedExecutorOptions
{
    public EndpointIdentity SourceEndpointId { get; init; } = EndpointIdentity.Parse("firebird");
    public EndpointIdentity DestinationEndpointId { get; init; } = EndpointIdentity.Parse("aegis");
    public string? DestinationStagingRoot { get; init; }
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan PerActionTimeout { get; init; } = TimeSpan.FromMinutes(5);
}
