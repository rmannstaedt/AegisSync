namespace AegisSync.Application.Tests;

// Provides a controllable endpoint work artifact store so the test can exercise its caller in isolation.
public sealed class FakeEndpointWorkArtifactStore : IEndpointWorkArtifactStore
{
    private readonly Dictionary<string, EndpointRecoveredClaim> _recovered = new(StringComparer.OrdinalIgnoreCase);
    public Task WriteRecoveredClaimAsync(EndpointRecoveredClaim claim, string path, CancellationToken cancellationToken)
    {
        _recovered[path] = claim;
        return Task.CompletedTask;
    }

    public Task<EndpointRecoveredClaim?> TryReadRecoveredClaimAsync(string path, CancellationToken cancellationToken) =>
        Task.FromResult(_recovered.GetValueOrDefault(path));

    private readonly Dictionary<string, EndpointRunCheckpoint> _checkpoints = new(StringComparer.OrdinalIgnoreCase);
    public Task<EndpointRunCheckpoint?> ReadRunAsync(string path, CancellationToken ct) =>
        Task.FromResult(_checkpoints.GetValueOrDefault(path));
    public Task WriteRunAsync(string path, EndpointRunCheckpoint checkpoint, CancellationToken ct)
    {
        _checkpoints[path] = checkpoint;
        return Task.CompletedTask;
    }

    private readonly Dictionary<string, SingleTransferAttempts> _attempts = [];
    public Task<SingleTransferAttempts?> ReadAttemptsAsync(string path, CancellationToken ct) =>
        Task.FromResult(_attempts.GetValueOrDefault(path));
    public Task SaveAttemptsAsync(string path, SingleTransferAttempts attempts, CancellationToken ct)
    {
        _attempts[path] = attempts;
        return Task.CompletedTask;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, FakeScanLockJournal.State> _scans = new();
    public IScanLockJournal OpenScanLocks(string path, string? revision) =>
        new FakeScanLockJournal(_scans.GetOrAdd(path, key => new FakeScanLockJournal.State(revision, _locks.GetValueOrDefault(key) ?? [])), revision);

    private readonly Dictionary<string, EndpointFileLock[]> _locks = [];
    public Task<EndpointFileLock[]> ReadLocksAsync(string path, CancellationToken ct) =>
        Task.FromResult(_locks.GetValueOrDefault(path) ?? []);
    public Task SaveLocksAsync(string path, EndpointFileLock[] locks, CancellationToken ct)
    {
        _locks[path] = locks;
        return Task.CompletedTask;
    }

    public Dictionary<string, EndpointWorkRequest> Requests { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, EndpointWorkProgress> Progress { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<EndpointWorkActivity>> Activity { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, EndpointWorkResult> Results { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, EndpointWorkItemState> ItemStates { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, EndpointSourceProof> SourceProofs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ResultReadPaths { get; } = [];
    public Task WriteRequestAsync(
        EndpointWorkRequest request,
        string path,
        CancellationToken cancellationToken = default)
    {
        Requests[path] = request;
        return Task.CompletedTask;
    }

    public Task<EndpointWorkRequest> ReadRequestAsync(
        string path,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Requests[path]);

    public Task WriteProgressAsync(
        EndpointWorkProgress progress,
        string path,
        CancellationToken cancellationToken = default)
    {
        Progress[path] = progress;
        return Task.CompletedTask;
    }

    public Task<EndpointWorkProgress> ReadProgressAsync(
        string path,
        CancellationToken cancellationToken = default) =>
        Progress.TryGetValue(path, out var progress)
            ? Task.FromResult(progress)
            : Task.FromException<EndpointWorkProgress>(new FileNotFoundException("Progress has not been published.", path));

    public Task AppendActivityAsync(
        IReadOnlyList<EndpointWorkActivity> activities,
        string path,
        CancellationToken cancellationToken = default)
    {
        if (!Activity.TryGetValue(path, out var rows))
        {
            rows = [];
            Activity[path] = rows;
        }

        rows.AddRange(activities);
        return Task.CompletedTask;
    }

    public Task WriteResultAsync(
        EndpointWorkResult result,
        string path,
        CancellationToken cancellationToken = default)
    {
        Results[path] = result;
        return Task.CompletedTask;
    }

    public bool ResultExists(string path) => Results.ContainsKey(path);

    public async Task<EndpointWorkResult> ReadResultEnvelopeAsync(string path, CancellationToken cancellationToken) =>
        (await ReadResultAsync(path, cancellationToken)) with { Items = null };

    public Task<EndpointWorkResult> ReadResultAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ResultReadPaths.Add(path);
        return Task.FromResult(Results[path]);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, EndpointMirrorIntent>
        _mirror = new(StringComparer.OrdinalIgnoreCase);

    public Task WriteMirrorIntentAsync(EndpointMirrorIntent intent, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _mirror[path] = intent;
        return Task.CompletedTask;
    }

    public Task<EndpointMirrorIntent?> TryReadMirrorIntentAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_mirror.GetValueOrDefault(path));
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, EndpointFinalizationIntent>
        _finalization = new(StringComparer.OrdinalIgnoreCase);

    public Task WriteFinalizationIntentAsync(EndpointFinalizationIntent intent, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _finalization[path] = intent;
        return Task.CompletedTask;
    }

    public Task<EndpointFinalizationIntent?> TryReadFinalizationIntentAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_finalization.GetValueOrDefault(path));
    }

    public Task WriteItemStateAsync(
        EndpointWorkItemState state,
        string path,
        CancellationToken cancellationToken = default)
    {
        ItemStates[path] = state;
        return Task.CompletedTask;
    }

    public Task<EndpointWorkItemState?> TryReadItemStateAsync(
        string path,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(ItemStates.TryGetValue(path, out var state) ? state : null);

    public Task<IReadOnlyList<EndpointWorkItemState>> ReadItemStatesAsync(
        string directory,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<EndpointWorkItemState>>(
            ItemStates
                .Where(pair => string.Equals(Path.GetDirectoryName(pair.Key), directory, StringComparison.OrdinalIgnoreCase))
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => pair.Value)
                .ToArray());

    public Task WriteSourceProofAsync(
        EndpointSourceProof proof,
        string path,
        CancellationToken cancellationToken = default)
    {
        SourceProofs[path] = proof;
        return Task.CompletedTask;
    }

    public Task<EndpointSourceProof?> TryReadSourceProofAsync(
        string path,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(SourceProofs.TryGetValue(path, out var proof) ? proof : null);
}
