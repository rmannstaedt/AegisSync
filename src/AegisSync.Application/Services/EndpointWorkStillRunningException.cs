namespace AegisSync.Application;

// Defers orchestration when endpoint work is still active or its result is temporarily unavailable.
public sealed class EndpointWorkStillRunningException : Exception
{
    public EndpointWorkStillRunningException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

// Delivery can reject a batch definitively only when no published request can still mutate files.
public sealed class EndpointDispatchRejectedException(string message, Exception inner) : Exception(message, inner);
