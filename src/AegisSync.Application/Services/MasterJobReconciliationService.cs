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
public class OrchestratorJobReconciliationService
{
    private readonly IEndpointResultReader _resultReader;
    private readonly IAbandonedRecordReader _abandonedReader;
    private readonly IClock _clock;

    public OrchestratorJobReconciliationService(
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
        CancellationToken cancellationToken = default) =>
        await ReconcileAsync(job, [endpointJobsFolder], cancellationToken);

    public async Task<ReconciliationOutcome> ReconcileAsync(
        JobHandle job,
        IReadOnlyList<string> endpointJobsFolders,
        CancellationToken cancellationToken = default)
    {
        var roots = endpointJobsFolders
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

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
            var abandoned = await FindAbandonedAsync(roots, job.RunId, action.ActionId, cancellationToken);
            if (abandoned is not null)
            {
                await AppendAsync(job, action.ActionId, current.State, ActionState.Failed,
                    $"Reconciled from endpoint abandoned record ({abandoned.Record.Reason}).",
                    new Dictionary<string, string>
                    {
                        ["source"] = "endpoint-abandoned",
                        ["endpointJobsFolder"] = abandoned.EndpointJobsFolder,
                        ["abandonReason"] = abandoned.Record.Reason.ToString(),
                        ["abandonedAt"] = abandoned.Record.ObservedAt.ToString("O")
                    },
                    cancellationToken);
                synthesized++;
                continue;
            }

            var failure = await FindFailureAsync(roots, job.RunId, action.ActionId, cancellationToken);
            if (failure is not null)
            {
                var toState = string.Equals(failure.Record.FailureStage, "EndpointHashMismatch", StringComparison.Ordinal)
                    ? ActionState.DestinationVerificationFailed
                    : ActionState.Failed;
                await AppendAsync(job, action.ActionId, current.State, toState,
                    $"Reconciled from endpoint failure ({failure.Record.FailureStage}).",
                    new Dictionary<string, string>
                    {
                        ["source"] = "endpoint-failed",
                        ["endpointJobsFolder"] = failure.EndpointJobsFolder,
                        ["failureStage"] = failure.Record.FailureStage ?? "",
                        ["actualHash"] = failure.Record.ActualChecksum ?? "",
                        ["expectedHash"] = failure.Record.ExpectedChecksum ?? "",
                        ["failedPayloadPath"] = EndpointJobLayout.FailedPayloadPath(failure.EndpointJobsFolder, job.RunId, action.ActionId)
                    },
                    cancellationToken);
                synthesized++;
                continue;
            }

            var result = await FindCompletedAsync(roots, job.RunId, action.ActionId, cancellationToken);
            if (result is not null)
            {
                await AppendAsync(job, action.ActionId, current.State, ActionState.Finalized,
                    "Reconciled from endpoint completed result.",
                    new Dictionary<string, string>
                    {
                        ["source"] = "endpoint-completed",
                        ["endpointJobsFolder"] = result.EndpointJobsFolder,
                        ["actualHash"] = result.Record.ActualChecksum ?? "",
                        ["expectedHash"] = result.Record.ExpectedChecksum ?? ""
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

    private async Task<EndpointAbandonedArtifact?> FindAbandonedAsync(
        IReadOnlyList<string> endpointJobsFolders,
        string runId,
        string actionId,
        CancellationToken ct)
    {
        foreach (var root in endpointJobsFolders)
        {
            var path = EndpointJobLayout.AbandonedRecordPath(root, runId, actionId);
            var record = await _abandonedReader.TryReadAsync(path, ct);
            if (record is not null)
                return new EndpointAbandonedArtifact(root, record);
        }

        return null;
    }

    private async Task<EndpointFailureArtifact?> FindFailureAsync(
        IReadOnlyList<string> endpointJobsFolders,
        string runId,
        string actionId,
        CancellationToken ct)
    {
        foreach (var root in endpointJobsFolders)
        {
            var path = EndpointJobLayout.FailedFailurePath(root, runId, actionId);
            var record = await _resultReader.TryReadFailureAsync(path, ct);
            if (record is not null)
                return new EndpointFailureArtifact(root, record);
        }

        return null;
    }

    private async Task<EndpointCompletedArtifact?> FindCompletedAsync(
        IReadOnlyList<string> endpointJobsFolders,
        string runId,
        string actionId,
        CancellationToken ct)
    {
        foreach (var root in endpointJobsFolders)
        {
            var path = EndpointJobLayout.CompletedResultPath(root, runId, actionId);
            var record = await _resultReader.TryReadResultAsync(path, ct);
            if (record is not null && record.Status == EndpointResultStatus.Succeeded)
                return new EndpointCompletedArtifact(root, record);
        }

        return null;
    }

    private sealed record EndpointAbandonedArtifact(string EndpointJobsFolder, AbandonedRecord Record);
    private sealed record EndpointFailureArtifact(string EndpointJobsFolder, EndpointFailure Record);
    private sealed record EndpointCompletedArtifact(string EndpointJobsFolder, EndpointResult Record);
}

public sealed class MasterJobReconciliationService : OrchestratorJobReconciliationService
{
    public MasterJobReconciliationService(
        IEndpointResultReader resultReader,
        IAbandonedRecordReader abandonedReader,
        IClock clock)
        : base(resultReader, abandonedReader, clock)
    {
    }
}

public sealed record ReconciliationOutcome(int SynthesizedEventCount);
