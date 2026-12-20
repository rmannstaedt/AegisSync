using System.Security.Cryptography;

namespace AegisSync.Infrastructure;

// Each scan has one writer. Publish the exact length and hash chain only after the
// delta is durable. A torn change blocks the pair rather than losing a deadline.
internal sealed class FileScanLockJournal(string path, string? revision,
    Func<FileScanLockJournal.Head, CancellationToken, Task> publish) : IScanLockJournal
{
    internal sealed record Head(int Version, string? Revision, long Length, string Digest);
    private readonly string _log = Path.ChangeExtension(path, "jsonl");
    private byte[] _digest = [];
    private long _length;
    private EndpointFileLock[]? _legacy;
    private bool _ready;

    public async Task<EndpointFileLock[]> ReadAsync(CancellationToken ct)
    {
        if (_ready)
            throw new InvalidOperationException("The scan journal has already been opened.");
        var locks = new Dictionary<string, EndpointFileLock>(StringComparer.OrdinalIgnoreCase);
        try
        {
            await using var input = await OpenAsync(path, ct);
            using var doc = await JsonDocument.ParseAsync(input, cancellationToken: ct);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                _legacy = doc.Deserialize<EndpointFileLock[]>() ?? throw Invalid();
                foreach (var file in _legacy)
                    Apply(new(file.RelativePath, file.Since, file.Detail));
                RequireNoLog();
            }
            else
            {
                var head = doc.Deserialize<Head>();
                if (head is not { Version: 1, Length: > 0 } || head.Revision != revision)
                    throw Invalid();
                await using var log = await OpenAsync(_log, ct);
                if (log.Length != head.Length)
                    throw Invalid();
                using var reader = new StreamReader(log);
                while (await reader.ReadLineAsync(ct) is { } line)
                {
                    var change = JsonSerializer.Deserialize<ScanLockChange>(line) ?? throw Invalid();
                    Apply(change);
                    Advance(System.Text.Encoding.UTF8.GetBytes(line));
                }
                if (_length != head.Length || !string.Equals(Convert.ToHexString(_digest), head.Digest, StringComparison.Ordinal))
                    throw Invalid();
            }
        }
        catch (FileNotFoundException ex) when (string.Equals(ex.FileName, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
        {
            RequireNoLog();
        }
        catch (Exception ex) when (ex is FileNotFoundException or JsonException or ArgumentException)
        {
            throw new InvalidDataException("The scan lock journal is incomplete or invalid.", ex);
        }
        _ready = true;
        return locks.Values.ToArray();

        void Apply(ScanLockChange change)
        {
            if (string.IsNullOrWhiteSpace(change.RelativePath))
                throw Invalid();
            if (change.Since is { } since)
            {
                if (since == default || string.IsNullOrWhiteSpace(change.Detail) ||
                    !locks.TryAdd(change.RelativePath, new(change.RelativePath, since, change.Detail)))
                    throw Invalid();
            }
            else if (change.Detail is not null || !locks.Remove(change.RelativePath))
                throw Invalid();
        }
    }

    private static Task<FileStream> OpenAsync(string name, CancellationToken ct) =>
        FileContention.RetryAsync(name, () => Task.FromResult(File.OpenRead(name)), ct);

    private void RequireNoLog()
    {
        try { _ = File.GetAttributes(_log); }
        catch (FileNotFoundException) { return; }
        throw Invalid();
    }

    public async Task AppendAsync(ScanLockChange change, CancellationToken ct)
    {
        if (!_ready)
            throw new InvalidOperationException("Load the scan lock journal before appending.");
        _ready = false;
        await using (var stream = await FileContention.RetryAsync(_log,
            () => Task.FromResult(new FileStream(_log, _length == 0 ? FileMode.CreateNew : FileMode.Open,
                FileAccess.Write, FileShare.Read, 4096, useAsync: true)), ct))
        {
            if (stream.Length != _length)
                throw Invalid();
            stream.Position = _length;
            if (_legacy is not null)
            {
                foreach (var entry in _legacy)
                    await WriteAsync(new(entry.RelativePath, entry.Since, entry.Detail));
                _legacy = null;
            }
            await WriteAsync(change);
            stream.Flush(flushToDisk: true);

            async Task WriteAsync(ScanLockChange row)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(row);
                await stream.WriteAsync(bytes, ct);
                stream.WriteByte((byte)'\n');
                Advance(bytes);
            }
        }
        await publish(new(1, revision, _length, Convert.ToHexString(_digest)), ct);
        _ready = true;
    }

    private void Advance(byte[] data)
    {
        _digest = SHA256.HashData((byte[])[.. _digest, .. data]);
        _length = checked(_length + data.Length + 1);
    }

    private InvalidDataException Invalid() =>
        new($"Cannot reconstruct scan locks for '{path}'. Repeat preparation with a new request.");
}
