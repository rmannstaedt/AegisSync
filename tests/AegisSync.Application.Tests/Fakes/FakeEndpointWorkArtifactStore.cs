namespace AegisSync.Application.Tests;

public sealed class FakeEndpointWorkArtifactStore : IEndpointWorkArtifactStore
{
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
        EndpointWorkActivity activity,
        string path,
        CancellationToken cancellationToken = default)
    {
        if (!Activity.TryGetValue(path, out var rows))
        {
            rows = [];
            Activity[path] = rows;
        }

        rows.Add(activity);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<EndpointWorkActivity>> ReadActivityAsync(
        string path,
        long afterSequenceNumber,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<EndpointWorkActivity>>(
            Activity.TryGetValue(path, out var rows)
                ? rows.Where(row => row.SequenceNumber > afterSequenceNumber).ToArray()
                : []);

    public Task WriteResultAsync(
        EndpointWorkResult result,
        string path,
        CancellationToken cancellationToken = default)
    {
        Results[path] = result;
        return Task.CompletedTask;
    }

    public bool ResultExists(string path) => Results.ContainsKey(path);

    public Task<EndpointWorkResult> ReadResultAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ResultReadPaths.Add(path);
        return Task.FromResult(Results[path]);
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
