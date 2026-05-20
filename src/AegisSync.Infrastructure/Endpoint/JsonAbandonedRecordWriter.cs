namespace AegisSync.Infrastructure;

public sealed class JsonAbandonedRecordWriter : IAbandonedRecordWriter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public async Task WriteAsync(AbandonedRecord record, string filePath, CancellationToken cancellationToken = default)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var dto = new
        {
            schemaVersion = record.SchemaVersion,
            runId = record.RunId,
            actionId = record.ActionId,
            relativePath = record.RelativePath,
            reason = record.Reason.ToString(),
            observedAt = record.ObservedAt,
            originalMarkerPath = record.OriginalMarkerPath,
            originalPayloadPath = record.OriginalPayloadPath,
            observedPayloadSizeBytes = record.ObservedPayloadSizeBytes,
            message = record.Message
        };

        var tmp = filePath + ".tmp";
        await using (var stream = new FileStream(
            tmp, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 4096, useAsync: true))
        {
            await JsonSerializer.SerializeAsync(stream, dto, Options, cancellationToken);
        }
        File.Move(tmp, filePath, overwrite: true);
    }
}

public sealed class JsonAbandonedRecordReader : IAbandonedRecordReader
{
    public async Task<AbandonedRecord?> TryReadAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath)) return null;
        try
        {
            await using var stream = File.OpenRead(filePath);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = doc.RootElement;
            return new AbandonedRecord
            {
                SchemaVersion = root.TryGetProperty("schemaVersion", out var sv) && sv.ValueKind == JsonValueKind.String
                    ? sv.GetString()! : "1",
                RunId = root.GetProperty("runId").GetString()!,
                ActionId = root.GetProperty("actionId").GetString()!,
                RelativePath = ReadString(root, "relativePath"),
                Reason = Enum.Parse<AbandonReason>(root.GetProperty("reason").GetString()!, ignoreCase: true),
                ObservedAt = root.GetProperty("observedAt").GetDateTimeOffset(),
                OriginalMarkerPath = ReadString(root, "originalMarkerPath"),
                OriginalPayloadPath = ReadString(root, "originalPayloadPath"),
                ObservedPayloadSizeBytes = ReadLong(root, "observedPayloadSizeBytes"),
                Message = ReadString(root, "message")
            };
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? ReadLong(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null;
}
