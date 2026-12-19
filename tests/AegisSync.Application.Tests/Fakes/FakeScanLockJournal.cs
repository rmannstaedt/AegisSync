namespace AegisSync.Application.Tests;

internal sealed class FakeScanLockJournal(FakeScanLockJournal.State state, string? revision) : IScanLockJournal
{
    internal sealed class State(string? signature, EndpointFileLock[] initial, Action<ScanLockChange>? observe = null)
    {
        public string? Signature { get; } = signature;
        public Action<ScanLockChange>? Observe { get; } = observe;
        public Dictionary<string, EndpointFileLock> Active { get; } =
            initial.ToDictionary(file => file.RelativePath, StringComparer.OrdinalIgnoreCase);
    }

    private bool _opened;

    public Task<EndpointFileLock[]> ReadAsync(CancellationToken ct)
    {
        if (_opened || state.Signature != revision)
            throw new InvalidDataException("Invalid scan journal session.");
        _opened = true;
        return Task.FromResult(state.Active.Values.ToArray());
    }

    public Task AppendAsync(ScanLockChange change, CancellationToken ct)
    {
        if (!_opened)
            throw new InvalidOperationException();
        state.Observe?.Invoke(change);
        if (change.Since is { } since)
            state.Active.Add(change.RelativePath, new(change.RelativePath, since, change.Detail!));
        else
            state.Active.Remove(change.RelativePath);
        return Task.CompletedTask;
    }
}
