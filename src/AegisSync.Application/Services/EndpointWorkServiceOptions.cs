namespace AegisSync.Application;

// Carries configuration values that endpoint work service uses at runtime.
public sealed class EndpointWorkServiceOptions
{
    public string? DestinationStagingRoot { get; init; }
}
