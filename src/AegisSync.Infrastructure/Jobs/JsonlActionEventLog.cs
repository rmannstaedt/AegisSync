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
            detail = ev.Detail
        });

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await using var stream = new FileStream(
                _path, FileMode.Append, FileAccess.Write, FileShare.Read,
                bufferSize: 4096, useAsync: true);
            await using var writer = new StreamWriter(stream, Encoding.UTF8, leaveOpen: false);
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

        using var reader = new StreamReader(_path, Encoding.UTF8);
        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            yield return new ActionEvent
            {
                ActionId = root.GetProperty("actionId").GetString()!,
                Timestamp = root.GetProperty("timestamp").GetDateTimeOffset(),
                FromState = Enum.Parse<ActionState>(root.GetProperty("fromState").GetString()!),
                ToState = Enum.Parse<ActionState>(root.GetProperty("toState").GetString()!),
                Message = root.TryGetProperty("message", out var m) && m.ValueKind != JsonValueKind.Null
                    ? m.GetString() : null,
                Detail = root.TryGetProperty("detail", out var d) && d.ValueKind != JsonValueKind.Null
                    ? d.GetString() : null
            };
        }
    }
}
