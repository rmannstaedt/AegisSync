namespace AegisSync.Infrastructure;

// Publishes plan revisions in the inspectable JSON format consumed by admission.
public sealed class JsonSyncPlanWriter : ISyncPlanWriter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true
    };

    public Task WriteAsync(
        SyncPlan plan,
        string outputPath,
        CancellationToken cancellationToken = default) =>
        WriteAsync(plan, outputPath, overwrite: true, cancellationToken);

    internal Task WriteNewAsync(SyncPlan plan, string outputPath, CancellationToken cancellationToken) =>
        WriteAsync(plan, outputPath, overwrite: false, cancellationToken);

    private static async Task WriteAsync(
        SyncPlan plan,
        string outputPath,
        bool overwrite,
        CancellationToken cancellationToken)
    {
        var dto = new
        {
            schemaVersion = plan.SchemaVersion,
            runIdCandidate = plan.RunIdCandidate,
            leftRoot = plan.LeftRoot,
            rightRoot = plan.RightRoot,
            leftEndpointId = plan.LeftEndpointId,
            rightEndpointId = plan.RightEndpointId,
            endpointPathRevision = plan.EndpointPathRevision,
            jobDefinitionId = plan.JobDefinitionId,
            reviewedFolderPairId = plan.ReviewedFolderPairId,
            reviewedDeletePolicy = plan.ReviewedDeletePolicy?.ToString(),
            metadataOnlyRemovals = plan.MetadataOnlyRemovals,
            twoWayReview = plan.TwoWayReview,
            syncMode = plan.SyncMode.ToString(),
            compareMode = plan.CompareMode.ToString(),
            generatedAt = plan.GeneratedAt,
            actions = plan.Actions.Select(a => new
            {
                actionId = a.ActionId,
                relativePath = a.RelativePath.Value,
                type = a.Type.ToString(),
                reason = a.Reason.ToString(),
                approval = a.Approval.ToString(),
                expectedSizeBytes = a.ExpectedSizeBytes,
                expectedLastModifiedUtc = a.ExpectedLastModifiedUtc,
                expectedChecksum = a.ExpectedChecksum,
                expectedChecksumAlgorithm = a.ExpectedChecksumAlgorithm,
                expectedDestinationSizeBytes = a.ExpectedDestinationSizeBytes,
                expectedDestinationLastModifiedUtc = a.ExpectedDestinationLastModifiedUtc,
                expectedDestinationChecksum = a.ExpectedDestinationChecksum,
                expectedDestinationChecksumAlgorithm = a.ExpectedDestinationChecksumAlgorithm,
                message = a.Message,
                twoWayReview = a.TwoWayReview
            }).ToArray()
        };

        var fullOutputPath = Path.GetFullPath(outputPath);
        var outputDirectory = Path.GetDirectoryName(fullOutputPath)
            ?? throw new InvalidDataException($"Plan path '{outputPath}' does not have a parent directory.");
        var tempPath = Path.Combine(
            outputDirectory,
            $".{Path.GetFileName(fullOutputPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, dto, Options, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                if (!overwrite)
                    stream.Flush(flushToDisk: true);
            }

            if (overwrite && File.Exists(fullOutputPath))
                File.Replace(tempPath, fullOutputPath, destinationBackupFileName: null);
            else
                File.Move(tempPath, fullOutputPath);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }
}
