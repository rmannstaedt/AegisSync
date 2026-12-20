namespace AegisSync.Application;

// Identifies published endpoint work and records a stop that can be delivered after restart.
public sealed record PreparationControlTarget(
    string EndpointId, string OperationId, bool Acknowledged = false, DateTimeOffset? CancellationRequestedAt = null);

// Keeps cleanup obligations even after the wizard has published a partial result.
public sealed record PreparationControlTask(
    string TaskId, DateTimeOffset? CancellationRequestedAt, IReadOnlyList<PreparationControlTarget> Targets,
    bool TaskEnded = false);

// Persists cancellation delivery state for each preparation task and endpoint.
public interface IPreparationControlStore
{
    IReadOnlyList<PreparationControlTask> ReadPreparationControls();
    void SavePreparationControls(IReadOnlyCollection<PreparationControlTask> tasks);
}

// Tracks preparation cancellation until all registered endpoint operations settle.
public sealed class PreparationControlLedger(IPreparationControlStore store, IClock clock)
{
    private readonly object _gate = new();
    // Startup recovery can retry a busy ledger. Never turn a failed read into an empty registration set.
    private Dictionary<string, PreparationControlTask>? _loaded;
    private Dictionary<string, PreparationControlTask> Tasks =>
        _loaded ??= store.ReadPreparationControls().ToDictionary(task => task.TaskId, StringComparer.Ordinal);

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
            if (!task.Targets.Any(existing => SameOperation(existing, target)))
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
            return Tasks.GetValueOrDefault(taskId)?.CancellationRequestedAt is not null;
    }

    public void RequestTargetCancellation(string taskId, EndpointIdentity endpoint, EndpointOperationId operation)
    {
        lock (_gate)
        {
            var target = new PreparationControlTarget(endpoint.Value, operation.Value);
            if (Tasks.TryGetValue(taskId, out var task))
                Save(task with
                {
                    Targets = task.Targets.Select(current => SameOperation(current, target)
                        ? current with { CancellationRequestedAt = current.CancellationRequestedAt ?? clock.UtcNow }
                        : current).ToArray()
                });
        }
    }

    public bool HasPendingTargets(string taskId)
    {
        lock (_gate)
            return Tasks.TryGetValue(taskId, out var task) && task.Targets.Any(target => NeedsCancellation(task, target));
    }

    public bool HasRegisteredTargets(string taskId)
    {
        lock (_gate)
            return Tasks.GetValueOrDefault(taskId)?.Targets.Count is > 0;
    }

    // A registration can precede both cancellation and the next task snapshot.
    public IReadOnlyList<string> RegisteredTaskIds()
    {
        lock (_gate)
            return Tasks.Keys.ToArray();
    }

    public IReadOnlyList<PreparationControlTask> Pending()
    {
        lock (_gate)
            return Tasks.Values
                .Where(task => task.CancellationRequestedAt is not null || task.Targets.Any(target => NeedsCancellation(task, target)))
                .Select(task => task.CancellationRequestedAt is not null ? task : task with
                {
                    Targets = task.Targets.Where(target => NeedsCancellation(task, target)).ToArray()
                }).ToArray();
    }

    public void Acknowledge(string taskId, PreparationControlTarget target)
    {
        lock (_gate)
        {
            if (!Tasks.TryGetValue(taskId, out var task) ||
                !task.Targets.Any(current => SameOperation(current, target) && NeedsCancellation(task, current)))
                return;

            var updated = task with
            {
                Targets = task.Targets.Select(current =>
                    SameOperation(current, target) ? current with { Acknowledged = true } : current).ToArray()
            };
            if (updated.TaskEnded && !updated.Targets.Any(current => NeedsCancellation(updated, current)))
                Remove(taskId);
            else
                Save(updated);
        }
    }

    public bool IsSettled(string taskId)
    {
        lock (_gate)
            return Tasks.TryGetValue(taskId, out var task) && task.CancellationRequestedAt is not null &&
                task.Targets.All(target => target.Acknowledged);
    }

    public void Complete(string taskId)
    {
        lock (_gate)
        {
            if (!Tasks.TryGetValue(taskId, out var task))
                return;

            var pending = task.Targets.Where(target => NeedsCancellation(task, target)).ToArray();
            if (pending.Length == 0)
                Remove(taskId);
            else
                Save(task with { Targets = pending, TaskEnded = true });
        }
    }

    private static bool SameOperation(PreparationControlTarget left, PreparationControlTarget right) =>
        string.Equals(left.EndpointId, right.EndpointId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.OperationId, right.OperationId, StringComparison.Ordinal);

    private static bool NeedsCancellation(PreparationControlTask task, PreparationControlTarget target) =>
        !target.Acknowledged && (task.CancellationRequestedAt is not null || target.CancellationRequestedAt is not null);

    private void Remove(string taskId)
    {
        var next = new Dictionary<string, PreparationControlTask>(Tasks, StringComparer.Ordinal);
        next.Remove(taskId);
        Commit(next);
    }

    private PreparationControlTask GetOrCreate(string taskId) =>
        Tasks.GetValueOrDefault(EndpointJobLayout.EnsureSafeSegment(taskId)) ?? new(taskId, null, []);

    private void Save(PreparationControlTask task) =>
        Commit(new Dictionary<string, PreparationControlTask>(Tasks, StringComparer.Ordinal) { [task.TaskId] = task });

    private void Commit(Dictionary<string, PreparationControlTask> next)
    {
        store.SavePreparationControls(next.Values);
        _loaded = next;
    }
}
