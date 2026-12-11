namespace AegisSync.Application;

internal static class EndpointCopyBatchOperations
{
    public const string SourceSuffix = "-copy-batch-source";
    public const string DestinationSuffix = "-copy-batch-destination";

    public static EndpointOperationId SourceFor(string runId) => EndpointOperationId.Parse(runId + SourceSuffix);
    public static EndpointOperationId DestinationFor(string runId) => EndpointOperationId.Parse(runId + DestinationSuffix);
}
