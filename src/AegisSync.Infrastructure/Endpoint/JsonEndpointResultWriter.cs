namespace AegisSync.Infrastructure;

public sealed class JsonEndpointResultWriter : IEndpointResultWriter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public async Task WriteResultAsync(EndpointResult result, string filePath, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        await using var stream = new FileStream(
            filePath, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 4096, useAsync: true);
        await JsonSerializer.SerializeAsync(stream, new
        {
            schemaVersion = result.SchemaVersion,
            runId = result.RunId,
            actionId = result.ActionId,
            status = result.Status.ToString(),
            completedAt = result.CompletedAt,
            expectedChecksum = result.ExpectedChecksum,
            actualChecksum = result.ActualChecksum,
            finalSizeBytes = result.FinalSizeBytes,
            message = result.Message
        }, Options, cancellationToken);
    }

    public async Task WriteFailureAsync(EndpointFailure failure, string filePath, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        await using var stream = new FileStream(
            filePath, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 4096, useAsync: true);
        await JsonSerializer.SerializeAsync(stream, new
        {
            schemaVersion = failure.SchemaVersion,
            runId = failure.RunId,
            actionId = failure.ActionId,
            failureStage = failure.FailureStage,
            recordedAt = failure.RecordedAt,
            expectedChecksum = failure.ExpectedChecksum,
            actualChecksum = failure.ActualChecksum,
            expectedSizeBytes = failure.ExpectedSizeBytes,
            actualSizeBytes = failure.ActualSizeBytes,
            message = failure.Message,
            finalDestinationPath = failure.FinalDestinationPath
        }, Options, cancellationToken);
    }
}
