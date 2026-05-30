namespace AegisSync.Application.Tests;

// Test fake that optionally writes a placeholder into a FakeFileSystem so production code that
// asks the filesystem whether the log exists (or moves it) stays consistent. The dictionary
// is keyed by the path the log was first written to; later moves are not re-keyed because
// tests inspect events via the dictionary, not via path lookup.
public sealed class FakeEndpointClaimEventLog : IEndpointClaimEventLog
{
    private readonly FakeFileSystem? _fs;
    private readonly Dictionary<string, List<EndpointClaimEvent>> _events =
        new(StringComparer.OrdinalIgnoreCase);

    public FakeEndpointClaimEventLog(FakeFileSystem? fs = null) => _fs = fs;

    public IReadOnlyDictionary<string, List<EndpointClaimEvent>> EventsByPath => _events;

    public IEnumerable<EndpointClaimEvent> AllEvents => _events.Values.SelectMany(v => v);

    public Task AppendAsync(string logFilePath, EndpointClaimEvent ev, CancellationToken cancellationToken = default)
    {
        if (!_events.TryGetValue(logFilePath, out var list))
        {
            list = [];
            _events[logFilePath] = list;
        }
        list.Add(ev);
        if (_fs is not null && !_fs.FileExists(logFilePath))
            _fs.AddFile(logFilePath, "{}"u8.ToArray(), DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<EndpointClaimEvent> ReadAllAsync(
        string logFilePath,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!TryGetEvents(logFilePath, out var list)) yield break;
        foreach (var ev in list)
        {
            yield return ev;
            await Task.Yield();
        }
    }

    public bool Exists(string logFilePath) =>
        _fs is not null ? _fs.FileExists(logFilePath) : _events.ContainsKey(logFilePath);

    private bool TryGetEvents(string logFilePath, out List<EndpointClaimEvent> events)
    {
        if (_events.TryGetValue(logFilePath, out events!))
            return true;

        var fileName = System.IO.Path.GetFileName(logFilePath);
        foreach (var (path, list) in _events)
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(System.IO.Path.GetFileName(path), fileName))
            {
                events = list;
                return true;
            }
        }

        events = [];
        return false;
    }
}
