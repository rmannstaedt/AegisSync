namespace AegisSync.Application;

// ADR-016: in-process pause/cancel state for a running job. Not durable.
// The staged executor consults this between actions; the HTTP control channel toggles it.
public interface IJobPauseController
{
    bool IsPaused(string runId);
    bool IsCancelRequested(string runId);
    void Pause(string runId);
    void Resume(string runId);
    void RequestCancel(string runId);
    JobControlIntent? CurrentIntent(string runId) => null;
    string? ControlPhase(string runId) => CurrentIntent(runId)?.Phase;

    IReadOnlyList<JobControlEffect> ApplyGroup(IReadOnlyList<string> runIds, JobControlMode mode)
    {
        var effects = new List<JobControlEffect>(runIds.Count);
        foreach (var runId in runIds)
        {
            switch (mode)
            {
                case JobControlMode.Pause: Pause(runId); break;
                case JobControlMode.Resume: Resume(runId); break;
                case JobControlMode.Cancel: RequestCancel(runId); break;
                default: throw new ArgumentOutOfRangeException(nameof(mode));
            }
            if (CurrentIntent(runId) is { } intent)
                effects.Add(new(runId, intent.Mode, intent.Revision, intent.Acknowledged));
            else
                effects.Add(new(runId,
                    IsCancelRequested(runId) ? JobControlMode.Cancel : IsPaused(runId) ? JobControlMode.Pause : null,
                    Revision: null, Acknowledged: true));
        }
        return effects;
    }

    // Returns immediately if not paused; otherwise awaits until Resume or cancellation.
    // Throws OperationCanceledException when ct fires.
    Task WaitWhilePausedAsync(string runId, CancellationToken ct);
}

// Tracks pause and cancel for jobs that do not use a durable control store.
public sealed class InMemoryJobPauseController : IJobPauseController
{
    private readonly object _lock = new();
    private readonly Dictionary<string, JobControlState> _byRunId = new(StringComparer.Ordinal);

    public bool IsPaused(string runId)
    {
        lock (_lock) return _byRunId.TryGetValue(runId, out var s) && s.Paused;
    }

    public bool IsCancelRequested(string runId)
    {
        lock (_lock) return _byRunId.TryGetValue(runId, out var s) && s.CancelRequested;
    }

    public void Pause(string runId)
    {
        lock (_lock)
        {
            var s = Get(runId);
            if (s.Paused || s.CancelRequested) return;
            s.Paused = true;
            s.PauseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Resume(string runId)
    {
        TaskCompletionSource? gate = null;
        lock (_lock)
        {
            if (!_byRunId.TryGetValue(runId, out var s) || !s.Paused) return;
            s.Paused = false;
            gate = s.PauseGate;
            s.PauseGate = null;
        }
        gate?.TrySetResult();
    }

    public void RequestCancel(string runId)
    {
        TaskCompletionSource? gate = null;
        lock (_lock)
        {
            var s = Get(runId);
            s.CancelRequested = true;
            // Releasing the gate makes a paused-and-now-cancelled job leave the wait loop.
            gate = s.PauseGate;
            s.PauseGate = null;
            s.Paused = false;
        }
        gate?.TrySetResult();
    }

    public async Task WaitWhilePausedAsync(string runId, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Task gate;
            TaskCompletionSource gateSource;
            lock (_lock)
            {
                if (!_byRunId.TryGetValue(runId, out var s) || !s.Paused)
                    return;
                if (s.CancelRequested)
                    throw new OperationCanceledException("Cancelled via control channel.", ct);
                s.PauseGate ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                gateSource = s.PauseGate;
                gate = gateSource.Task;
            }
            using var registration = ct.Register(static state =>
            {
                if (state is TaskCompletionSource tcs) tcs.TrySetCanceled();
            }, gateSource);
            try { await gate.ConfigureAwait(false); }
            catch (TaskCanceledException) { throw new OperationCanceledException(ct); }
        }
    }

    private JobControlState Get(string runId)
    {
        if (!_byRunId.TryGetValue(runId, out var s))
        {
            s = new JobControlState();
            _byRunId[runId] = s;
        }
        return s;
    }

    // Tracks job control between workflow transitions.
    private sealed class JobControlState
    {
        public bool Paused;
        public bool CancelRequested;
        public TaskCompletionSource? PauseGate;
    }
}
