namespace AegisSync.Application;

// Stream the ordinary pass once. Only locked entries need to be retained and revisited.
internal sealed class ScanFileWaits(ScanRequest request, IClock clock, IHashCalculator hashes,
    IFileSystemReader reader, Action<string, string?> report)
{
    private readonly Dictionary<string, EndpointFileLock> _locks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(FileSystemEntry Entry, DateTimeOffset Due)> _pending = new();
    private readonly List<string> _expired = [];
    private readonly IFileLockInspector? _inspector = hashes as IFileLockInspector;

    internal bool IsLocked(Exception ex) => ex is FileBusyException || _inspector?.IsFileLocked(ex) == true;

    public async Task ParkAsync(FileSystemEntry entry, Exception error, CancellationToken ct)
    {
        _pending.Enqueue((entry, clock.UtcNow.AddSeconds(5)));
        var path = entry.RelativePath.Value;
        if (!_locks.TryGetValue(path, out var saved))
        {
            var since = clock.UtcNow;
            var detail = FileWaitMessage.Describe("Scan", entry.AbsolutePath, since, error,
                _inspector?.DescribeFileUsers(entry.AbsolutePath));
            _locks[path] = saved = new EndpointFileLock(path, since, detail);
            if (request.LockJournal is { } journal)
                await journal.AppendAsync(new(path, since, detail), ct);
        }
        Report(path);
    }

    private void Report(string path) => report(path, _locks.Count == 0 ? null :
        $"Temporarily locked. Waiting for access to {_locks.Count} file(s). " +
        string.Join(Environment.NewLine, _locks.Values.Take(8).Select(row => row.Detail)));

    private async IAsyncEnumerable<(FileSystemEntry Entry, bool DuringWork)> InterleaveAsync(
        IAsyncEnumerable<FileSystemEntry> entries, bool ordinaryPass,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var entry in entries.WithCancellation(ct))
        {
            if (ordinaryPass && _pending.TryPeek(out var queued) && queued.Due <= clock.UtcNow)
                yield return (_pending.Dequeue().Entry, true);
            yield return (entry, false);
        }
    }

    public async IAsyncEnumerable<FileSystemEntry> ReadAsync(IAsyncEnumerable<FileSystemEntry> entries,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if (request.LockJournal is { } journal)
        {
            foreach (var saved in await journal.ReadAsync(ct))
                _locks.Add(saved.RelativePath, saved);
            // Do not even begin a fresh traversal if it could revisit a previously expired file.
            foreach (var saved in _locks.Values.Where(Expired))
                _expired.Add(saved.Detail);
            ThrowIfExpired();
        }
        var delay = 1;
        var ordinaryPass = true;
        while (true)
        {
            await foreach (var (original, duringWork) in InterleaveAsync(entries, ordinaryPass, ct))
            {
                ct.ThrowIfCancellationRequested();
                var path = original.RelativePath.Value;
                var known = _locks.TryGetValue(path, out var saved);
                if (known && !duringWork && Expired(saved!))
                {
                    _expired.Add(saved!.Detail);
                    continue;
                }

                // A due retry can be interleaved with enumeration without yielding the lane.
                if (known)
                    request.BeforeLockRetry?.Invoke();
                var entry = original;
                if (entry.Locked)
                {
                    try { entry = reader.RetryLockedMetadata(entry); }
                    catch (Exception ex) when (IsLocked(ex))
                    {
                        await ParkAsync(entry, ex, ct);
                        continue;
                    }
                    if (entry.Locked)
                    {
                        await ParkAsync(entry, new IOException(entry.Error), ct);
                        continue;
                    }
                }
                var parked = _pending.Count;
                yield return entry;
                if (known && parked == _pending.Count)
                {
                    _locks.Remove(path);
                    if (request.LockJournal is { } active)
                        await active.AppendAsync(new(path), ct);
                    Report(path);
                }
            }

            if (_pending.Count == 0)
                break;
            ordinaryPass = false;
            var retry = _pending.Select(row => row.Entry).ToArray();
            _pending.Clear();
            var remaining = retry.Min(row => _locks[row.RelativePath.Value].Since) + TimeSpan.FromMinutes(request.Waits.FileLockMinutes) - clock.UtcNow;
            var pause = TimeSpan.FromSeconds(delay);
            if (pause > remaining)
                pause = remaining;
            if (pause > TimeSpan.Zero)
                await (request.YieldLane?.Invoke(pause) ?? Task.Delay(pause, ct));
            delay = Math.Min(30, delay * 2);
            entries = ReplayAsync(retry);
        }
        ThrowIfExpired();
        if (_locks.Count > 0)
            throw new IOException("Locked paths disappeared during preparation. Repeat the scan. " +
                string.Join(" ", _locks.Values.Select(row => row.Detail)));
    }

    private bool Expired(EndpointFileLock saved) => clock.UtcNow - saved.Since >= TimeSpan.FromMinutes(request.Waits.FileLockMinutes);

    private void ThrowIfExpired()
    {
        if (_expired.Count > 0)
            throw new IOException("Scan incomplete. File lock timed out. " + string.Join(" ", _expired));
    }

    private static async IAsyncEnumerable<FileSystemEntry> ReplayAsync(IEnumerable<FileSystemEntry> entries)
    {
        await Task.CompletedTask;
        foreach (var entry in entries)
            yield return entry;
    }
}
