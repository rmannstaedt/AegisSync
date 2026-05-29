namespace AegisSync.Infrastructure;

public sealed class JsonReadyMarkerWriter : IReadyMarkerWriter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    // SR-STAGE-006: write `<name>.tmp` first, then atomic rename to `<name>`.
    public async Task<string> WriteAsync(
        ReadyMarker marker,
        string markerDirectory,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(markerDirectory);
        var fileName = EndpointJobLayout.MarkerFileName(marker.RunId, marker.ActionId);
        var finalPath = Path.Combine(markerDirectory, fileName);
        var tempPath = finalPath + ".tmp";

        await using (var stream = new FileStream(
            tempPath, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 4096, useAsync: true))
        {
            await JsonSerializer.SerializeAsync(stream, ToDto(marker), Options, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }

        // Atomic rename. File.Move with overwrite=true is safe on NTFS via ReplaceFile/Rename.
        File.Move(tempPath, finalPath, overwrite: true);

        return finalPath;
    }

    private static object ToDto(ReadyMarker m) => new
    {
        schemaVersion = m.SchemaVersion,
        runId = m.RunId,
        actionId = m.ActionId,
        operation = m.Operation.ToString(),
        relativePath = m.RelativePath.Value,
        stagedPayloadPath = m.StagedPayloadPath,
        finalDestinationPath = m.FinalDestinationPath,
        expectedSizeBytes = m.ExpectedSizeBytes,
        expectedChecksum = m.ExpectedChecksum,
        expectedChecksumAlgorithm = m.ExpectedChecksumAlgorithm,
        expectedDestinationSizeBytes = m.ExpectedDestinationSizeBytes,
        expectedDestinationLastModifiedUtc = m.ExpectedDestinationLastModifiedUtc,
        finalizationMode = m.FinalizationMode.ToString(),
        writtenAt = m.WrittenAt,
        authorization = m.Authorization is null
            ? null
            : new
            {
                masterId = m.Authorization.MasterId,
                endpointId = m.Authorization.EndpointId,
                keyId = m.Authorization.KeyId,
                algorithm = m.Authorization.Algorithm,
                signature = m.Authorization.Signature
            }
    };
}
