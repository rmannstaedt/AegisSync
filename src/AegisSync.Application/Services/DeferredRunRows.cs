namespace AegisSync.Application;

// Keep the immutable plan lookup and replay only appended events while this deferred run is observed.
// Callers hold the same durable writer lease used for terminal reconciliation.
internal sealed class DeferredRunRows(JobHandle job)
{
    private readonly Dictionary<string, SyncAction> _actions =
        job.Plan.Actions.ToDictionary(action => action.ActionId, StringComparer.Ordinal);
    private readonly Dictionary<string, ActionCurrentState> _states = new(StringComparer.Ordinal);
    private long _position;

    public async Task<(JobHandle Job, IReadOnlyList<ActionCurrentState> States)> SelectAsync(
        JobMetadata metadata, IReadOnlySet<string> ids, CancellationToken ct)
    {
        while (true)
        {
            var page = await job.EventLog.ReadPageAsync(_position, 256, ct);
            if (page.ResetRequired)
            {
                if (_position == 0)
                    throw new InvalidDataException("A fresh event cursor could not read the journal.");
                _position = 0;
                _states.Clear();
                continue;
            }
            foreach (var ev in page.Events)
            {
                if (CurrentStateReplay.IsReplayable(ev) && _actions.ContainsKey(ev.ActionId))
                    _states[ev.ActionId] = CurrentStateReplay.Project(ev);
            }
            _position = page.NextPosition;
            if (!page.HasMore)
                break;
        }

        var actions = new List<SyncAction>(ids.Count);
        var states = new List<ActionCurrentState>(ids.Count);
        foreach (var id in ids)
        {
            if (!_actions.TryGetValue(id, out var action))
                continue;
            actions.Add(action);
            states.Add(_states.GetValueOrDefault(id) ?? new ActionCurrentState { ActionId = id, State = ActionState.Approved });
        }

        job.EventLog.InvalidateProgressCheckpoint();
        return (new JobHandle
        {
            RunId = job.RunId,
            JobFolder = job.JobFolder,
            Plan = job.Plan with { Actions = actions },
            Metadata = metadata,
            EventLog = new OrchestratorRunEvents(job.EventLog, states)
        }, states);
    }
}
