namespace AegisSync.Application;

// Synthesizes events into the orchestrator's per-action event log for endpoint-work outcomes the
// orchestrator did not observe directly (for example, after an endpoint wrote its result).
public class OrchestratorJobReconciliationService
{
    private readonly IEndpointWorkArtifactStore _artifacts;
    private readonly IClock _clock;

    public OrchestratorJobReconciliationService(
        IEndpointWorkArtifactStore artifacts,
        IClock clock)
    {
        _artifacts = artifacts;
        _clock = clock;
    }

    public async Task<ReconciliationOutcome> ReconcileAsync(
        JobHandle job,
        string endpointJobRoot,
        CancellationToken cancellationToken = default) =>
        await ReconcileAsync(job, [endpointJobRoot], cancellationToken);

    public async Task<ReconciliationOutcome> ReconcileAsync(
        JobHandle job,
        IReadOnlyList<string> endpointJobRoots,
        CancellationToken cancellationToken = default)
    {
        var roots = endpointJobRoots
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

            var destinationOperationId = OperationId(job.RunId, action.ActionId, "destination");
            var destinationFailure = await FindResultAsync(roots, destinationOperationId, failed: true, cancellationToken);
            if (destinationFailure is not null)
            {
                var result = destinationFailure.Result;
                var toState = IsDestinationVerificationFailure(result)
                    ? ActionState.DestinationVerificationFailed
                    : ActionState.Failed;

                await AppendAsync(job, action.ActionId, current.State, toState,
                    $"Reconciled from endpoint-work destination result ({result.Status}).",
                    FailureDetails("endpoint-work-destination-failed", destinationFailure, result),
                    cancellationToken);
                synthesized++;
                continue;
            }

            var destinationCompleted = await FindResultAsync(roots, destinationOperationId, failed: false, cancellationToken);
            if (destinationCompleted is { Result.Status: EndpointOperationStatus.Succeeded })
            {
                await AppendAsync(job, action.ActionId, current.State, ActionState.Finalized,
                    "Reconciled from endpoint-work destination completed result.",
                    SuccessDetails("endpoint-work-destination-completed", destinationCompleted),
                    cancellationToken);
                synthesized++;
                continue;
            }

            var sourceOperationId = OperationId(job.RunId, action.ActionId, "source");
            var sourceFailure = await FindResultAsync(roots, sourceOperationId, failed: true, cancellationToken);
            if (sourceFailure is not null)
            {
                var result = sourceFailure.Result;
                await AppendAsync(job, action.ActionId, current.State, ActionState.Failed,
                    $"Reconciled from endpoint-work source result ({result.Status}).",
                    FailureDetails("endpoint-work-source-failed", sourceFailure, result),
                    cancellationToken);
                synthesized++;
                continue;
            }

            var sourceCompleted = await FindResultAsync(roots, sourceOperationId, failed: false, cancellationToken);
            if (sourceCompleted is { Result.Status: EndpointOperationStatus.Succeeded })
            {
                await AppendAsync(job, action.ActionId, current.State, ActionState.CopiedToStaging,
                    "Reconciled from endpoint-work source completed result.",
                    SuccessDetails("endpoint-work-source-completed", sourceCompleted),
                    cancellationToken);
                synthesized++;
            }
        }

        return new ReconciliationOutcome(synthesized);
    }

    private Task AppendAsync(
        JobHandle job,
        string actionId,
        ActionState from,
        ActionState to,
        string message,
        IReadOnlyDictionary<string, string> details,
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

    private async Task<EndpointWorkResultArtifact?> FindResultAsync(
        IReadOnlyList<string> endpointJobRoots,
        EndpointOperationId operationId,
        bool failed,
        CancellationToken cancellationToken)
    {
        foreach (var root in endpointJobRoots)
        {
            var path = failed
                ? EndpointJobLayout.FailedEndpointWorkFailurePath(root, operationId.Value)
                : EndpointJobLayout.CompletedEndpointWorkResultPath(root, operationId.Value);

            if (!_artifacts.ResultExists(path))
                continue;

            try
            {
                var result = await _artifacts.ReadResultAsync(path, cancellationToken);
                if (!string.Equals(result.OperationId.Value, operationId.Value, StringComparison.Ordinal))
                    continue;

                return new EndpointWorkResultArtifact(root, operationId, result);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Missing or malformed artifacts are ignored here; endpoint recovery writes
                // explicit failed results for claimed work that must affect orchestration.
            }
        }

        return null;
    }

    private static bool IsDestinationVerificationFailure(EndpointWorkResult result) =>
        !string.IsNullOrWhiteSpace(result.ExpectedChecksum) &&
        !string.IsNullOrWhiteSpace(result.ActualChecksum) &&
        !string.Equals(result.ExpectedChecksum, result.ActualChecksum, StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, string> SuccessDetails(
        string source,
        EndpointWorkResultArtifact artifact)
    {
        var details = BaseDetails(source, artifact);
        if (!string.IsNullOrWhiteSpace(artifact.Result.ExpectedChecksum))
            details["expectedHash"] = artifact.Result.ExpectedChecksum!;
        if (!string.IsNullOrWhiteSpace(artifact.Result.ActualChecksum))
            details["actualHash"] = artifact.Result.ActualChecksum!;
        if (artifact.Result.FinalSizeBytes is { } finalSize)
            details["bytes"] = finalSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return details;
    }

    private static Dictionary<string, string> FailureDetails(
        string source,
        EndpointWorkResultArtifact artifact,
        EndpointWorkResult result)
    {
        var details = BaseDetails(source, artifact);
        details["status"] = result.Status.ToString();
        if (result.FailureKind is { } failureKind)
            details["failureKind"] = failureKind.ToString();
        if (!string.IsNullOrWhiteSpace(result.Message))
            details["message"] = result.Message!;
        if (!string.IsNullOrWhiteSpace(result.ExpectedChecksum))
            details["expectedHash"] = result.ExpectedChecksum!;
        if (!string.IsNullOrWhiteSpace(result.ActualChecksum))
            details["actualHash"] = result.ActualChecksum!;
        return details;
    }

    private static Dictionary<string, string> BaseDetails(
        string source,
        EndpointWorkResultArtifact artifact) =>
        new(StringComparer.Ordinal)
        {
            ["source"] = source,
            ["endpointJobRoot"] = artifact.EndpointJobRoot,
            ["endpointOperationId"] = artifact.OperationId.Value,
            ["endpointId"] = artifact.Result.EndpointId.Value
        };

    private static EndpointOperationId OperationId(string runId, string actionId, string suffix) =>
        EndpointOperationId.Parse($"{runId}-{actionId}-{suffix}");

    private sealed record EndpointWorkResultArtifact(
        string EndpointJobRoot,
        EndpointOperationId OperationId,
        EndpointWorkResult Result);
}

public sealed record ReconciliationOutcome(int SynthesizedEventCount);
