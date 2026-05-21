namespace AegisSync.Infrastructure;

public sealed class JsonReadyMarkerReader : IReadyMarkerReader
{
    private const string DefaultAuthorizationAlgorithm = "HMAC-SHA256";

    public async Task<ReadyMarker> ReadAsync(string markerPath, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(markerPath);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = doc.RootElement;

        var schemaVersion = root.TryGetProperty("schemaVersion", out var sv) ? sv.GetString() ?? "1" : "1";
        if (schemaVersion != "1")
            throw new NotSupportedException($"ReadyMarker schemaVersion '{schemaVersion}' not supported.");

        return new ReadyMarker
        {
            SchemaVersion = schemaVersion,
            RunId = root.GetProperty("runId").GetString()!,
            ActionId = root.GetProperty("actionId").GetString()!,
            Operation = Enum.Parse<ReadyMarkerOperation>(root.GetProperty("operation").GetString()!, ignoreCase: true),
            RelativePath = RelativeFilePath.Parse(root.GetProperty("relativePath").GetString()!),
            StagedPayloadPath = root.GetProperty("stagedPayloadPath").GetString()!,
            FinalDestinationPath = root.GetProperty("finalDestinationPath").GetString()!,
            ExpectedSizeBytes = root.GetProperty("expectedSizeBytes").GetInt64(),
            ExpectedChecksum = root.GetProperty("expectedChecksum").GetString()!,
            ExpectedChecksumAlgorithm = root.TryGetProperty("expectedChecksumAlgorithm", out var ec)
                ? ec.GetString() ?? "SHA-256" : "SHA-256",
            ExpectedDestinationSizeBytes = ReadNullableLong(root, "expectedDestinationSizeBytes"),
            ExpectedDestinationLastModifiedUtc = ReadNullableDateTimeOffset(root, "expectedDestinationLastModifiedUtc"),
            FinalizationMode = Enum.Parse<FinalizationMode>(root.GetProperty("finalizationMode").GetString()!, ignoreCase: true),
            WrittenAt = root.TryGetProperty("writtenAt", out var wa)
                ? wa.GetDateTimeOffset() : default,
            Authorization = ReadAuthorization(root)
        };
    }

    private static ReadyMarkerAuthorization? ReadAuthorization(JsonElement root)
    {
        if (!root.TryGetProperty("authorization", out var auth) ||
            auth.ValueKind == JsonValueKind.Null)
            return null;

        return new ReadyMarkerAuthorization
        {
            MasterId = auth.GetProperty("masterId").GetString()!,
            EndpointId = auth.GetProperty("endpointId").GetString()!,
            KeyId = auth.GetProperty("keyId").GetString()!,
            Algorithm = auth.TryGetProperty("algorithm", out var algorithm)
                ? algorithm.GetString() ?? DefaultAuthorizationAlgorithm
                : DefaultAuthorizationAlgorithm,
            Signature = auth.GetProperty("signature").GetString()!
        };
    }

    private static long? ReadNullableLong(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null
            ? el.GetInt64()
            : null;

    private static DateTimeOffset? ReadNullableDateTimeOffset(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null
            ? el.GetDateTimeOffset()
            : null;
}
