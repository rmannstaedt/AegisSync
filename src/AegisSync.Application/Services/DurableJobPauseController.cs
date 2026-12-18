namespace AegisSync.Application;

// Stores a requested control and its delivery state across service retries.
public sealed record JobControlIntent(
    string RunId, long Revision, JobControlMode Mode, DateTimeOffset RequestedAt, bool Acknowledged,
    bool SourceAcknowledged = false, bool DestinationAcknowledged = false)
{
    public JobPausePeriod[] Pauses { get; init; } = [];
    public string? Phase => Mode switch
    {
        JobControlMode.Pause => Acknowledged ? "Paused" : "Pausing",
        JobControlMode.Resume => Acknowledged ? null : "Resuming",
        JobControlMode.Cancel => "Cancelling",
        _ => null
    };
}

// Persists operator intent so resumed coordination can deliver controls in order.
public interface IJobControlIntentStore
{
    IReadOnlyList<JobControlIntent> Read();
    void Save(IReadOnlyCollection<JobControlIntent> intents);
}

public enum JobControlEndpointRole
{
    Source,
    Destination
}

// Tracks effective job controls and endpoint acknowledgements across service restarts.
public sealed class DurableJobPauseController(IJobControlIntentStore store, IClock clock) : IJobPauseController
{
    private readonly object _gate = new();
    private Dictionary<string, JobControlIntent> _intents =
        store.Read().ToDictionary(intent => intent.RunId, StringComparer.Ordinal);

    public JobControlIntent? CurrentIntent(string runId)
    {
        lock (_gate)
            return _intents.GetValueOrDefault(runId);
    }

    public bool IsPaused(string runId) => CurrentIntent(runId)?.Mode == JobControlMode.Pause;
    public bool IsCancelRequested(string runId) => CurrentIntent(runId)?.Mode == JobControlMode.Cancel;
    public void Pause(string runId) => ApplyGroup([runId], JobControlMode.Pause);
    public void Resume(string runId) => ApplyGroup([runId], JobControlMode.Resume);
    public void RequestCancel(string runId) => ApplyGroup([runId], JobControlMode.Cancel);

    public IReadOnlyList<JobControlEffect> ApplyGroup(IReadOnlyList<string> runIds, JobControlMode mode)
    {
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));

        lock (_gate)
        {
            var next = new Dictionary<string, JobControlIntent>(_intents, StringComparer.Ordinal);
            var changed = false;
            foreach (var runId in runIds)
            {
                var previous = next.GetValueOrDefault(runId);
                if (previous?.Mode == mode || previous?.Mode == JobControlMode.Cancel ||
                    (previous is null && mode == JobControlMode.Resume))
                    continue;

                var now = clock.UtcNow;
                next[runId] = new(runId, checked((previous?.Revision ?? 0) + 1), mode, now, false)
                {
                    Pauses = previous?.Mode == JobControlMode.Pause
                        ? [.. previous.Pauses, new JobPausePeriod(previous.RequestedAt, now)]
                        : previous?.Pauses ?? []
                };
                changed = true;
            }
            if (changed)
                Commit(next);

            return runIds.Select(runId =>
            {
                var intent = _intents.GetValueOrDefault(runId);
                return new JobControlEffect(runId, intent?.Mode, intent?.Revision, intent?.Acknowledged ?? true);
            }).ToArray();
        }
    }

    public IReadOnlyList<JobControlIntent> Pending()
    {
        lock (_gate)
            return _intents.Values.Where(intent => !intent.Acknowledged).ToArray();
    }

    public void Acknowledge(JobControlIntent delivered, JobControlEndpointRole? role = null)
    {
        lock (_gate)
        {
            if (!_intents.TryGetValue(delivered.RunId, out var current) || current.Acknowledged ||
                current.Revision != delivered.Revision || current.Mode != delivered.Mode ||
                current.RequestedAt != delivered.RequestedAt)
                return;

            var source = current.SourceAcknowledged || role is null or JobControlEndpointRole.Source;
            var destination = current.DestinationAcknowledged || role is null or JobControlEndpointRole.Destination;
            if (source == current.SourceAcknowledged && destination == current.DestinationAcknowledged)
                return;

            var next = new Dictionary<string, JobControlIntent>(_intents, StringComparer.Ordinal)
            {
                [delivered.RunId] = current with
                {
                    SourceAcknowledged = source,
                    DestinationAcknowledged = destination,
                    Acknowledged = source && destination
                }
            };
            Commit(next);
        }
    }

    public async Task WaitWhilePausedAsync(string runId, CancellationToken ct)
    {
        while (IsPaused(runId))
            await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
        if (IsCancelRequested(runId))
            throw new OperationCanceledException("Cancellation requested by the operator.", ct);
    }

    private void Commit(Dictionary<string, JobControlIntent> next)
    {
        store.Save(next.Values);
        _intents = next;
    }
}
