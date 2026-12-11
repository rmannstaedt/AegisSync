namespace AegisSync.Application;

public sealed record PreparationControlTarget(string EndpointId, string OperationId, bool Acknowledged = false);

public sealed record PreparationControlTask(
    string TaskId, DateTimeOffset? CancellationRequestedAt, IReadOnlyList<PreparationControlTarget> Targets);

public interface IPreparationControlStore
{
    IReadOnlyList<PreparationControlTask> ReadPreparationControls();
    void SavePreparationControls(IReadOnlyCollection<PreparationControlTask> tasks);
}

public sealed class PreparationControlLedger(IPreparationControlStore store, IClock clock)
{
    private readonly object _gate = new();
    private Dictionary<string, PreparationControlTask> _tasks =
        store.ReadPreparationControls().ToDictionary(task => task.TaskId, StringComparer.Ordinal);

    public void Register(
        string taskId, EndpointIdentity endpoint, EndpointOperationId operation, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var task = GetOrCreate(taskId);
            if (task.CancellationRequestedAt is not null)
                throw new OperationCanceledException("Cancellation was requested for this preparation.", cancellationToken);

            var target = new PreparationControlTarget(endpoint.Value, operation.Value);
            if (!task.Targets.Contains(target))
                Save(task with { Targets = [.. task.Targets, target] });
        }
    }

    public void RequestCancellation(string taskId)
    {
        lock (_gate)
        {
            var task = GetOrCreate(taskId);
            if (task.CancellationRequestedAt is null)
                Save(task with { CancellationRequestedAt = clock.UtcNow });
        }
    }

    public bool IsCancelling(string taskId)
    {
        lock (_gate)
            return _tasks.GetValueOrDefault(taskId)?.CancellationRequestedAt is not null;
    }

    public IReadOnlyList<PreparationControlTask> Pending()
    {
        lock (_gate)
            return _tasks.Values.Where(task => task.CancellationRequestedAt is not null).ToArray();
    }

    public void Acknowledge(string taskId, PreparationControlTarget target)
    {
        lock (_gate)
        {
            if (_tasks.TryGetValue(taskId, out var task) && task.CancellationRequestedAt is not null &&
                task.Targets.Contains(target))
                Save(task with
                {
                    Targets = task.Targets.Select(current =>
                        current == target ? current with { Acknowledged = true } : current).ToArray()
                });
        }
    }

    public bool IsSettled(string taskId)
    {
        lock (_gate)
            return _tasks.TryGetValue(taskId, out var task) && task.CancellationRequestedAt is not null &&
                task.Targets.All(target => target.Acknowledged);
    }

    public void Complete(string taskId)
    {
        lock (_gate)
        {
            if (!_tasks.ContainsKey(taskId))
                return;
            var next = new Dictionary<string, PreparationControlTask>(_tasks, StringComparer.Ordinal);
            next.Remove(taskId);
            Commit(next);
        }
    }

    private PreparationControlTask GetOrCreate(string taskId) =>
        _tasks.GetValueOrDefault(EndpointJobLayout.EnsureSafeSegment(taskId)) ?? new(taskId, null, []);

    private void Save(PreparationControlTask task) =>
        Commit(new Dictionary<string, PreparationControlTask>(_tasks, StringComparer.Ordinal) { [task.TaskId] = task });

    private void Commit(Dictionary<string, PreparationControlTask> next)
    {
        store.SavePreparationControls(next.Values);
        _tasks = next;
    }
}
