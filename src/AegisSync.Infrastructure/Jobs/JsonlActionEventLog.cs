namespace AegisSync.Infrastructure;

public sealed class JsonlActionEventLog : IActionEventLog
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> WriteLocks =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _path;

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

        var writeLock = WriteLocks.GetOrAdd(Path.GetFullPath(_path), _ => new SemaphoreSlim(1, 1));
        await writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var stream = new FileStream(
                _path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096, useAsync: true);
            await using var writer = new StreamWriter(stream, Encodings.Utf8NoBom, leaveOpen: false);
            await writer.WriteLineAsync(json.AsMemory(), cancellationToken);
            await writer.FlushAsync(cancellationToken);
        }
        finally
        {
            writeLock.Release();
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
        var lineNumber = 0;
        while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = TryParseEventLine(line);
            if (doc is null)
            {
                if (IsTrailingPartialLine(reader))
                    yield break;

                throw new InvalidDataException(
                    $"Malformed action event log line {lineNumber} in '{_path}'.");
            }

            yield return ReadEvent(doc.RootElement, lineNumber);
        }
    }

    private ActionEvent ReadEvent(JsonElement root, int lineNumber)
    {
        try
        {
            return new ActionEvent
            {
                ActionId = root.GetProperty("actionId").GetString()!,
                Timestamp = root.GetProperty("timestamp").GetDateTimeOffset(),
                FromState = StrictEnumParser.Parse<ActionState>(root.GetProperty("fromState").GetString(), "fromState"),
                ToState = StrictEnumParser.Parse<ActionState>(root.GetProperty("toState").GetString(), "toState"),
                Message = root.TryGetProperty("message", out var m) && m.ValueKind != JsonValueKind.Null
                    ? m.GetString() : null,
                Details = root.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.Object
                    ? ReadDetails(d) : null
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or InvalidDataException)
        {
            throw new InvalidDataException(
                $"Malformed action event log line {lineNumber} in '{_path}': {ex.Message}", ex);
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

    private static bool IsTrailingPartialLine(StreamReader reader) => reader.Peek() < 0;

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
