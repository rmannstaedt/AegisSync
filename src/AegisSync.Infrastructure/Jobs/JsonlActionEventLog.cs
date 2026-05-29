namespace AegisSync.Infrastructure;

public sealed class JsonlActionEventLog : IActionEventLog
{
    private readonly string _path;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public JsonlActionEventLog(string path) => _path = path;

    public async Task AppendAsync(ActionEvent ev, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(new
        {
            actionId = ev.ActionId,
            timestamp = ev.Timestamp,
            fromState = ev.FromState.ToString(),
            toState = ev.ToState.ToString(),
            message = ev.Message,
            details = ev.Details
        });

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var stream = new FileStream(
                _path, FileMode.Append, FileAccess.Write, FileShare.Read,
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

    public async IAsyncEnumerable<ActionEvent> ReadAllAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path)) yield break;

        await using var stream = new FileStream(
            _path,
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
            yield return new ActionEvent
            {
                ActionId = root.GetProperty("actionId").GetString()!,
                Timestamp = root.GetProperty("timestamp").GetDateTimeOffset(),
                FromState = Enum.Parse<ActionState>(root.GetProperty("fromState").GetString()!, ignoreCase: true),
                ToState = Enum.Parse<ActionState>(root.GetProperty("toState").GetString()!, ignoreCase: true),
                Message = root.TryGetProperty("message", out var m) && m.ValueKind != JsonValueKind.Null
                    ? m.GetString() : null,
                Details = root.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.Object
                    ? ReadDetails(d) : null
            };
        }
    }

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
