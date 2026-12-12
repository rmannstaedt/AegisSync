namespace AegisSync.Application;

// Derives stable operation IDs so delivery and recovery address the same two copy batches.
public static class EndpointCopyBatchOperations
{
    public const string SourceSuffix = "-copy-batch-source";
    public const string DestinationSuffix = "-copy-batch-destination";

    public static EndpointOperationId SourceFor(string runId) => EndpointOperationId.Parse(runId + SourceSuffix);
    public static EndpointOperationId DestinationFor(string runId) => EndpointOperationId.Parse(runId + DestinationSuffix);
}
