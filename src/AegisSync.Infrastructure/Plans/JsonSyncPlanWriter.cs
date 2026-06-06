namespace AegisSync.Infrastructure;

public sealed class JsonSyncPlanWriter : ISyncPlanWriter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true
    };

    public async Task WriteAsync(
        SyncPlan plan,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        var dto = new
        {
            schemaVersion = plan.SchemaVersion,
            runIdCandidate = plan.RunIdCandidate,
            leftRoot = plan.LeftRoot,
            rightRoot = plan.RightRoot,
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
                message = a.Message
            }).ToArray()
        };

        await using var stream = new FileStream(
            outputPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            useAsync: true);

        await JsonSerializer.SerializeAsync(stream, dto, Options, cancellationToken);
    }
}
