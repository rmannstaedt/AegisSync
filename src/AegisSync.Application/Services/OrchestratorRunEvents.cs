namespace AegisSync.Application;

// Wrap the journal while the caller owns the run's durable writer lease.
internal sealed class OrchestratorRunEvents(
    IActionEventLog journal, IReadOnlyList<ActionCurrentState> initialStates) : IActionEventLog
{
    private readonly Dictionary<string, ActionState> _states =
        initialStates.ToDictionary(state => state.ActionId, state => state.State, StringComparer.Ordinal);
    private readonly SemaphoreSlim _transition = new(1, 1);

    public static async Task<JobHandle> OpenAsync(JobHandle job, CancellationToken ct)
    {
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, ct);
        return new JobHandle
        {
            RunId = job.RunId,
            Plan = job.Plan,
            JobFolder = job.JobFolder,
            Metadata = job.Metadata,
            EventLog = new OrchestratorRunEvents(job.EventLog, states)
        };
    }

    public IAsyncEnumerable<ActionEvent> ReadAllAsync(CancellationToken cancellationToken = default) =>
        journal.ReadAllAsync(cancellationToken);

    public Task FlushAsync(CancellationToken cancellationToken = default) => journal.FlushAsync(cancellationToken);

    public async Task AppendAsync(ActionEvent ev, CancellationToken cancellationToken = default)
    {
        await _transition.WaitAsync(cancellationToken);
        try
        {
            if (!_states.TryGetValue(ev.ActionId, out var current) ||
                ActionStates.IsTerminal(current) || ev.FromState != current)
                return;

            if (!ActionStates.IsTerminal(ev.ToState) && ev.ToState < current &&
                (ev.ToState != ActionState.Approved || ev.Details?.GetValueOrDefault("resumeFromState") != current.ToString()))
                return;

            await journal.AppendAsync(ev, cancellationToken);
            _states[ev.ActionId] = ev.ToState;
        }
        finally
        {
            _transition.Release();
        }
    }
}
