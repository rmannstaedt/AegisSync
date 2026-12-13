namespace AegisSync.Application;

// Derives the signed mirror operation identities used by dispatch, control and recovery.
public static class EndpointMirrorOperations
{
    public const string SourceSuffix = "-mirror-source";
    public const string DestinationSuffix = "-mirror-destination";

    public static EndpointOperationId SourceFor(string runId) => EndpointOperationId.Parse(runId + SourceSuffix);
    public static EndpointOperationId DestinationFor(string runId) => EndpointOperationId.Parse(runId + DestinationSuffix);
}
