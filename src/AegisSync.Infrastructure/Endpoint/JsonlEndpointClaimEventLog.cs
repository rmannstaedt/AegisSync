namespace AegisSync.Infrastructure;

public sealed class JsonlEndpointClaimEventLog : IEndpointClaimEventLog
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public async Task AppendAsync(string logFilePath, EndpointClaimEvent ev, CancellationToken cancellationToken = default)
    {
        var dir = Path.GetDirectoryName(logFilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(new
        {
            runId = ev.RunId,
            actionId = ev.ActionId,
            timestamp = ev.Timestamp,
            kind = ev.Kind.ToString(),
            message = ev.Message,
            reason = ev.Reason?.ToString(),
            details = ev.Details
        }, Options);

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var stream = new FileStream(
                logFilePath, FileMode.Append, FileAccess.Write, FileShare.Read,
                bufferSize: 4096, useAsync: true);
            await using var writer = new StreamWriter(stream, Encodings.Utf8NoBom, leaveOpen: false);
            await writer.WriteLineAsync(json.AsMemory(), cancellationToken);
            await writer.FlushAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async IAsyncEnumerable<EndpointClaimEvent> ReadAllAsync(
        string logFilePath,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!File.Exists(logFilePath)) yield break;

        await using var stream = new FileStream(
            logFilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var reader = new StreamReader(stream, Encodings.Utf8NoBom, leaveOpen: false);
        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = TryParseEventLine(line);
            if (doc is null)
                yield break;

            var root = doc.RootElement;
            yield return new EndpointClaimEvent
            {
                RunId = root.GetProperty("runId").GetString()!,
                ActionId = root.GetProperty("actionId").GetString()!,
                Timestamp = root.GetProperty("timestamp").GetDateTimeOffset(),
                Kind = Enum.Parse<EndpointEventKind>(root.GetProperty("kind").GetString()!, ignoreCase: true),
                Message = root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                    ? m.GetString() : null,
                Reason = root.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String
                    ? Enum.Parse<AbandonReason>(r.GetString()!, ignoreCase: true)
                    : null,
                Details = root.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.Object
                    ? ReadDetails(d) : null
            };
        }
    }

    public bool Exists(string logFilePath) => File.Exists(logFilePath);

    private static JsonDocument? TryParseEventLine(string line)
    {
        try
        {
            return JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyDictionary<string, string> ReadDetails(JsonElement el)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var prop in el.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
                dict[prop.Name] = prop.Value.GetString() ?? "";
            else if (prop.Value.ValueKind != JsonValueKind.Null)
                dict[prop.Name] = prop.Value.ToString();
        }
        return dict;
    }
}
