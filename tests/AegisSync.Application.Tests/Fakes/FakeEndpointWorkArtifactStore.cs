namespace AegisSync.Application.Tests;

public sealed class FakeEndpointWorkArtifactStore : IEndpointWorkArtifactStore
{
    public Dictionary<string, EndpointWorkRequest> Requests { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, EndpointWorkProgress> Progress { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<EndpointWorkActivity>> Activity { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, EndpointWorkResult> Results { get; } = new(StringComparer.OrdinalIgnoreCase);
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
        Task.FromResult(Progress[path]);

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
}
