namespace AegisSync.Application;

// Defers orchestration when endpoint work is still active or its result is temporarily unavailable.
public sealed class EndpointWorkStillRunningException : Exception
{
    public EndpointWorkStillRunningException(string message)
        : base(message)
    {
    }
}
