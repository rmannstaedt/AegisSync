namespace AegisSync.Infrastructure;

public sealed class JsonEndpointResultReader : IEndpointResultReader
{
    public async Task<EndpointResult?> TryReadResultAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath)) return null;
        await using var stream = File.OpenRead(filePath);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = doc.RootElement;
        return new EndpointResult
        {
            SchemaVersion = root.TryGetProperty("schemaVersion", out var sv) ? sv.GetString() ?? "1" : "1",
            RunId = root.GetProperty("runId").GetString()!,
            ActionId = root.GetProperty("actionId").GetString()!,
            Status = Enum.Parse<EndpointResultStatus>(root.GetProperty("status").GetString()!, ignoreCase: true),
            CompletedAt = root.GetProperty("completedAt").GetDateTimeOffset(),
            ExpectedChecksum = ReadNullableString(root, "expectedChecksum"),
            ActualChecksum = ReadNullableString(root, "actualChecksum"),
            FinalSizeBytes = ReadNullableLong(root, "finalSizeBytes"),
            Message = ReadNullableString(root, "message")
        };
    }

    public async Task<EndpointFailure?> TryReadFailureAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath)) return null;
        await using var stream = File.OpenRead(filePath);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = doc.RootElement;
        return new EndpointFailure
        {
            SchemaVersion = root.TryGetProperty("schemaVersion", out var sv) ? sv.GetString() ?? "1" : "1",
            RunId = root.GetProperty("runId").GetString()!,
            ActionId = root.GetProperty("actionId").GetString()!,
            FailureStage = root.GetProperty("failureStage").GetString()!,
            RecordedAt = root.GetProperty("recordedAt").GetDateTimeOffset(),
            ExpectedChecksum = ReadNullableString(root, "expectedChecksum"),
            ActualChecksum = ReadNullableString(root, "actualChecksum"),
            ExpectedSizeBytes = ReadNullableLong(root, "expectedSizeBytes"),
            ActualSizeBytes = ReadNullableLong(root, "actualSizeBytes"),
            Message = ReadNullableString(root, "message"),
            FinalDestinationPath = ReadNullableString(root, "finalDestinationPath")
        };
    }

    private static string? ReadNullableString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetString() : null;

    private static long? ReadNullableLong(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetInt64() : null;
}
