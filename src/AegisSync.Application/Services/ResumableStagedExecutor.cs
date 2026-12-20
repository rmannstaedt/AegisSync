namespace AegisSync.Application;

// Resume wrapper around an inner IStagedPlanExecutor. On entry:
//   1. Replays the event log via CurrentStateReplay to derive per-action current state.
//   2. Skips actions whose state is terminal (Finalized / Failed / Skipped /
//      DestinationVerificationFailed). No new events are emitted for them.
//   3. For mid-flight actions (CopyingToStaging, CopiedToStaging, DestinationVerifying,
//      Finalizing), appends a "Resumed; restarting from beginning" event so the trail is
//      explicit, then hands the action back to the inner executor (SR-JOB-004: interrupted
//      transfers redo the file from the beginning — no partial-file resume).
//
// One-way execution receives just the pending actions. Two-way execution needs all
// phase boundaries. Both paths reuse the journal and the validated dispatch evidence.
public sealed class ResumableStagedExecutor : IStagedPlanExecutor
{
    private readonly IStagedPlanExecutor _inner;
    private readonly IClock _clock;

    public ResumableStagedExecutor(IStagedPlanExecutor inner, IClock clock)
    {
        _inner = inner;
        _clock = clock;
    }

    public bool NeedsCopyBatchDelivery(string runId) =>
        _inner.NeedsCopyBatchDelivery(runId);

    public async Task ExecuteAsync(
        JobHandle job,
        string endpointJobsFolder,
        EndpointExecutionDispatchPreconditions dispatchPreconditions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dispatchPreconditions);
        dispatchPreconditions.Validate();

        var currentStates = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
        var stateByActionId = currentStates.ToDictionary(s => s.ActionId);

        var pending = new List<SyncAction>(job.Plan.Actions.Count);
        foreach (var action in job.Plan.Actions)
        {
            if (!stateByActionId.TryGetValue(action.ActionId, out var current))
            {
                pending.Add(action);
                continue;
            }

            if (ActionStates.IsTerminal(current.State))
                continue;

            if (current.State != ActionState.Approved)
            {
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = action.ActionId,
                    Timestamp = _clock.UtcNow,
                    FromState = current.State,
                    ToState = ActionState.Approved,
                    Message = "Resumed; restarting from beginning per SR-JOB-004.",
                    Details = new Dictionary<string, string>
                    {
                        ["resumeFromState"] = current.State.ToString()
                    }
                }, cancellationToken);
            }

            pending.Add(action);
        }

        if (pending.Count == 0)
            return;

        // Two-way phase boundaries also need the typed effects of already settled rows.
        if (pending.Count == job.Plan.Actions.Count || job.Plan.SyncMode == SyncMode.TwoWay)
        {
            await _inner.ExecuteAsync(job, endpointJobsFolder, dispatchPreconditions, cancellationToken);
            return;
        }

        var filteredJob = new JobHandle
        {
            RunId = job.RunId,
            JobFolder = job.JobFolder,
            Metadata = job.Metadata,
            Plan = job.Plan with { Actions = pending },
            EventLog = job.EventLog
        };

        await _inner.ExecuteAsync(filteredJob, endpointJobsFolder, dispatchPreconditions, cancellationToken);
    }
}
