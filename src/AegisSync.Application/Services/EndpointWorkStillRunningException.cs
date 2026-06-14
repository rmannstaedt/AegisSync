namespace AegisSync.Application;

public sealed class EndpointWorkStillRunningException : Exception
{
    public EndpointWorkStillRunningException(string message)
        : base(message)
    {
    }
}
