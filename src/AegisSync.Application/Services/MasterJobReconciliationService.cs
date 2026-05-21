namespace AegisSync.Application;

// Phase 7: synthesizes events into the master's per-action event log for endpoint outcomes the
// master did not observe directly (e.g. the master died after the endpoint wrote its result).
//
// Sources walked, in priority order (most authoritative first):
//   1. endpoint <jobs>/abandoned/<runId>/<actionId>/abandoned.json  → ActionState.Failed
//   2. endpoint <jobs>/failed/<runId>/<actionId>/failure.json       → DestinationVerificationFailed
//                                                                     for "EndpointHashMismatch",
//                                                                     ActionState.Failed otherwise
//   3. endpoint <jobs>/completed/<runId>/<actionId>/result.json     → ActionState.Finalized
//
// Synthesis is idempotent: if the action's current replay state is already terminal it is left
// alone (avoiding duplicate events on repeated startup recoveries).
public sealed class MasterJobReconciliationService
{
    private readonly IEndpointResultReader _resultReader;
    private readonly IAbandonedRecordReader _abandonedReader;
    private readonly IClock _clock;

    public MasterJobReconciliationService(
        IEndpointResultReader resultReader,
        IAbandonedRecordReader abandonedReader,
        IClock clock)
    {
        _resultReader = resultReader;
        _abandonedReader = abandonedReader;
        _clock = clock;
    }

    public async Task<ReconciliationOutcome> ReconcileAsync(
        JobHandle job,
        string endpointJobsFolder,
        CancellationToken cancellationToken = default)
    {
        var currentStates = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
        var stateByActionId = currentStates.ToDictionary(s => s.ActionId);

        var synthesized = 0;

        foreach (var action in job.Plan.Actions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!stateByActionId.TryGetValue(action.ActionId, out var current))
                current = new ActionCurrentState { ActionId = action.ActionId, State = ActionState.Approved };

            if (ActionStates.IsTerminal(current.State))
                continue;

            // Abandoned wins over failed wins over completed: any abandonment record means the
            // endpoint declared the work item untrustworthy, regardless of intermediate state.
            var abandonedPath = EndpointJobLayout.AbandonedRecordPath(endpointJobsFolder, job.RunId, action.ActionId);
            var abandoned = await _abandonedReader.TryReadAsync(abandonedPath, cancellationToken);
            if (abandoned is not null)
            {
                await AppendAsync(job, action.ActionId, current.State, ActionState.Failed,
                    $"Reconciled from endpoint abandoned record ({abandoned.Reason}).",
                    new Dictionary<string, string>
                    {
                        ["source"] = "endpoint-abandoned",
                        ["abandonReason"] = abandoned.Reason.ToString(),
                        ["abandonedAt"] = abandoned.ObservedAt.ToString("O")
                    },
                    cancellationToken);
                synthesized++;
                continue;
            }

            var failurePath = EndpointJobLayout.FailedFailurePath(endpointJobsFolder, job.RunId, action.ActionId);
            var failure = await _resultReader.TryReadFailureAsync(failurePath, cancellationToken);
            if (failure is not null)
            {
                var toState = string.Equals(failure.FailureStage, "EndpointHashMismatch", StringComparison.Ordinal)
                    ? ActionState.DestinationVerificationFailed
                    : ActionState.Failed;
                await AppendAsync(job, action.ActionId, current.State, toState,
                    $"Reconciled from endpoint failure ({failure.FailureStage}).",
                    new Dictionary<string, string>
                    {
                        ["source"] = "endpoint-failed",
                        ["failureStage"] = failure.FailureStage ?? "",
                        ["actualHash"] = failure.ActualChecksum ?? "",
                        ["expectedHash"] = failure.ExpectedChecksum ?? "",
                        ["failedPayloadPath"] = EndpointJobLayout.FailedPayloadPath(endpointJobsFolder, job.RunId, action.ActionId)
                    },
                    cancellationToken);
                synthesized++;
                continue;
            }

            var resultPath = EndpointJobLayout.CompletedResultPath(endpointJobsFolder, job.RunId, action.ActionId);
            var result = await _resultReader.TryReadResultAsync(resultPath, cancellationToken);
            if (result is not null && result.Status == EndpointResultStatus.Succeeded)
            {
                await AppendAsync(job, action.ActionId, current.State, ActionState.Finalized,
                    "Reconciled from endpoint completed result.",
                    new Dictionary<string, string>
                    {
                        ["source"] = "endpoint-completed",
                        ["actualHash"] = result.ActualChecksum ?? "",
                        ["expectedHash"] = result.ExpectedChecksum ?? ""
                    },
                    cancellationToken);
                synthesized++;
            }
        }

        return new ReconciliationOutcome(synthesized);
    }

    private Task AppendAsync(
        JobHandle job, string actionId,
        ActionState from, ActionState to,
        string message, IReadOnlyDictionary<string, string> details,
        CancellationToken ct) =>
        job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = actionId,
            Timestamp = _clock.UtcNow,
            FromState = from,
            ToState = to,
            Message = message,
            Details = details
        }, ct);
}

public sealed record ReconciliationOutcome(int SynthesizedEventCount);
