namespace AegisSync.Infrastructure;

public sealed class JsonlActionEventLog : IActionEventLog
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> WriteLocks =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _path;

    public JsonlActionEventLog(string path) => _path = path;

    public Task FlushAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        stream.Flush(flushToDisk: true);
        return Task.CompletedTask;
    }

    internal static void DiscardIncompleteTail(string path)
    {
        if (!File.Exists(path))
            return;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> chunk = stackalloc byte[4096];
        var end = stream.Length;
        while (end > 0)
        {
            var size = (int)Math.Min(end, chunk.Length);
            stream.Position = end - size;
            stream.ReadExactly(chunk[..size]);
            var newline = chunk[..size].LastIndexOf((byte)'\n');
            if (newline >= 0)
            {
                var length = end - size + newline + 1;
                if (length != stream.Length)
                    stream.SetLength(length);
                return;
            }

            end -= size;
        }

        if (stream.Length > 0)
            stream.SetLength(0);
    }

    public Task AppendAsync(ActionEvent ev, CancellationToken cancellationToken = default) =>
        AppendWithPositionAsync(ev, cancellationToken);

    public async Task<long> AppendWithPositionAsync(ActionEvent ev, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(new
        {
            actionId = ev.ActionId,
            relativePath = ev.RelativePath,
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
            return stream.Position;
        }
        finally
        {
            writeLock.Release();
        }
    }

    public async Task<ActionEventPage> ReadPageAsync(
        long position, int limit, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path))
            return new([], 0, HasMore: false, ResetRequired: position != 0);

        await using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
        if (position < 0 || position > stream.Length ||
            (position > 0 && !IsLineBoundary(stream, position)))
            return new([], 0, HasMore: false, ResetRequired: true);
        stream.Position = position;

        // A byte position points at a record boundary and remains stable while records append.
        var buffer = new byte[8192];
        using var line = new MemoryStream();
        var events = new List<ActionEvent>();
        var consumed = position;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            var start = 0;
            while (start < read)
            {
                var newline = Array.IndexOf(buffer, (byte)'\n', start, read - start);
                var end = newline < 0 ? read : newline;
                line.Write(buffer, start, end - start);
                if (newline < 0)
                    break;

                consumed += line.Length + 1;
                if (line.Length > 0 && line.GetBuffer()[0] != (byte)'\r')
                {
                    using var document = JsonDocument.Parse(line.GetBuffer().AsMemory(0, checked((int)line.Length)));
                    events.Add(ReadEvent(document.RootElement, events.Count + 1));
                    if (events.Count == limit)
                        return new(events, consumed, HasMore: consumed < stream.Length);
                }
                line.SetLength(0);
                start = newline + 1;
            }
        }
        return new(events, consumed, HasMore: false);
    }

    private static bool IsLineBoundary(FileStream stream, long position)
    {
        stream.Position = position - 1;
        return stream.ReadByte() == '\n';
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
                RelativePath = root.TryGetProperty("relativePath", out var path) && path.ValueKind == JsonValueKind.String
                    ? path.GetString() : null,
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
