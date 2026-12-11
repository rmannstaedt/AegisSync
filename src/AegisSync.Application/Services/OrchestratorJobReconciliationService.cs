namespace AegisSync.Application;

// Synthesizes events into the orchestrator's per-action event log for endpoint-work outcomes the
// orchestrator did not observe directly (for example, after an endpoint wrote item state/results).
public class OrchestratorJobReconciliationService
{
    private const int ExhaustedItemAttempts = 3;
    private readonly IEndpointWorkArtifactStore _artifacts;
    private readonly IClock _clock;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _runLocks =
        new(StringComparer.Ordinal);

    public OrchestratorJobReconciliationService(
        IEndpointWorkArtifactStore artifacts,
        IClock clock)
    {
        _artifacts = artifacts;
        _clock = clock;
    }

    internal bool HasTerminalCopyBatchArtifacts(string runId, IReadOnlyList<string> endpointJobRoots) =>
        HasTerminalArtifact(EndpointCopyBatchOperations.SourceFor(runId), endpointJobRoots) &&
        HasTerminalArtifact(EndpointCopyBatchOperations.DestinationFor(runId), endpointJobRoots);

    private bool HasTerminalArtifact(EndpointOperationId operationId, IReadOnlyList<string> endpointJobRoots) =>
        endpointJobRoots.Any(root =>
            _artifacts.ResultExists(EndpointJobLayout.CompletedEndpointWorkResultPath(root, operationId.Value)) ||
            _artifacts.ResultExists(EndpointJobLayout.FailedEndpointWorkFailurePath(root, operationId.Value)));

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
        var runLock = _runLocks.GetOrAdd(job.RunId, _ => new SemaphoreSlim(1, 1));
        await runLock.WaitAsync(cancellationToken);
        try
        {
            return await ReconcileCoreAsync(job, endpointJobRoots, cancellationToken);
        }
        finally
        {
            runLock.Release();
        }
    }

    private async Task<ReconciliationOutcome> ReconcileCoreAsync(
        JobHandle job,
        IReadOnlyList<string> endpointJobRoots,
        CancellationToken cancellationToken)
    {
        var roots = endpointJobRoots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var currentStates = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
        var stateByActionId = currentStates.ToDictionary(s => s.ActionId);
        var sourceBatchOperationId = TryFindDispatchOperationId(job, EndpointCopyBatchOperations.SourceSuffix);
        var destinationBatchOperationId = TryFindDispatchOperationId(job, EndpointCopyBatchOperations.DestinationSuffix);
        var batchResults = new Dictionary<(string Root, EndpointOperationId OperationId, bool Failed),
            IReadOnlyDictionary<string, EndpointActionEvidence>>();

        var synthesized = 0;

        foreach (var action in job.Plan.Actions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!stateByActionId.TryGetValue(action.ActionId, out var current))
                current = new ActionCurrentState { ActionId = action.ActionId, State = ActionState.Approved };

            if (ActionStates.IsTerminal(current.State))
                continue;

            var destinationEvidence = destinationBatchOperationId is null
                ? null
                : await FindBatchEvidenceAsync(
                    roots,
                    destinationBatchOperationId,
                    action.ActionId,
                    EndpointActionEvidenceStage.Destination,
                    batchResults,
                    cancellationToken);
            var destinationTarget = destinationEvidence is null
                ? null
                : TargetStateForDestinationEvidence(destinationEvidence);

            if (destinationEvidence is not null && destinationTarget is not null)
            {
                synthesized += await AppendTransitionPathAsync(
                    job,
                    action.ActionId,
                    current.State,
                    destinationTarget.Value,
                    destinationEvidence,
                    cancellationToken);
                continue;
            }

            var sourceEvidence = sourceBatchOperationId is null
                ? null
                : await FindBatchEvidenceAsync(
                    roots,
                    sourceBatchOperationId,
                    action.ActionId,
                    EndpointActionEvidenceStage.Source,
                    batchResults,
                    cancellationToken);
            var sourceTarget = sourceEvidence is null
                ? null
                : TargetStateForSourceEvidence(sourceEvidence);

            if (sourceEvidence is not null && sourceTarget is not null)
            {
                synthesized += await AppendTransitionPathAsync(
                    job,
                    action.ActionId,
                    current.State,
                    sourceTarget.Value,
                    sourceEvidence,
                    cancellationToken);
                continue;
            }

            synthesized += await ReconcileLegacyPerActionOperationAsync(
                job,
                roots,
                action.ActionId,
                current.State,
                cancellationToken);
        }

        return new ReconciliationOutcome(synthesized);
    }

    private async Task<int> ReconcileLegacyPerActionOperationAsync(
        JobHandle job,
        IReadOnlyList<string> roots,
        string actionId,
        ActionState currentState,
        CancellationToken cancellationToken)
    {
        var destinationOperationId = OperationId(job.RunId, actionId, "destination");
        var destinationFailure = await FindResultAsync(roots, destinationOperationId, failed: true, cancellationToken);
        if (destinationFailure is not null)
        {
            var result = destinationFailure.Result;
            var toState = IsDestinationVerificationFailure(result)
                ? ActionState.DestinationVerificationFailed
                : ActionState.Failed;

            return await AppendTransitionPathAsync(
                job,
                actionId,
                currentState,
                toState,
                EndpointActionEvidence.FromOperationResult(
                    EndpointActionEvidenceStage.Destination,
                    destinationFailure,
                    source: "endpoint-work-destination-failed"),
                cancellationToken);
        }

        var destinationCompleted = await FindResultAsync(roots, destinationOperationId, failed: false, cancellationToken);
        if (destinationCompleted is { Result.Status: EndpointOperationStatus.Succeeded })
        {
            return await AppendTransitionPathAsync(
                job,
                actionId,
                currentState,
                ActionState.Finalized,
                EndpointActionEvidence.FromOperationResult(
                    EndpointActionEvidenceStage.Destination,
                    destinationCompleted,
                    source: "endpoint-work-destination-completed"),
                cancellationToken);
        }

        var sourceOperationId = OperationId(job.RunId, actionId, "source");
        var sourceFailure = await FindResultAsync(roots, sourceOperationId, failed: true, cancellationToken);
        if (sourceFailure is not null)
        {
            return await AppendTransitionPathAsync(
                job,
                actionId,
                currentState,
                ActionState.Failed,
                EndpointActionEvidence.FromOperationResult(
                    EndpointActionEvidenceStage.Source,
                    sourceFailure,
                    source: "endpoint-work-source-failed"),
                cancellationToken);
        }

        var sourceCompleted = await FindResultAsync(roots, sourceOperationId, failed: false, cancellationToken);
        if (sourceCompleted is { Result.Status: EndpointOperationStatus.Succeeded })
        {
            return await AppendTransitionPathAsync(
                job,
                actionId,
                currentState,
                ActionState.CopiedToStaging,
                EndpointActionEvidence.FromOperationResult(
                    EndpointActionEvidenceStage.Source,
                    sourceCompleted,
                    source: "endpoint-work-source-completed"),
                cancellationToken);
        }

        return 0;
    }

    private async Task<EndpointActionEvidence?> FindBatchEvidenceAsync(
        IReadOnlyList<string> endpointJobRoots,
        EndpointOperationId operationId,
        string actionId,
        EndpointActionEvidenceStage stage,
        Dictionary<(string Root, EndpointOperationId OperationId, bool Failed),
            IReadOnlyDictionary<string, EndpointActionEvidence>> batchResults,
        CancellationToken cancellationToken)
    {
        foreach (var root in endpointJobRoots)
        {
            foreach (var failed in new[] { true, false })
            {
                var key = (root, operationId, failed);
                if (!batchResults.TryGetValue(key, out var itemsByActionId))
                {
                    var artifact = await TryReadResultAsync(root, operationId, failed, cancellationToken);
                    var entries = new Dictionary<string, EndpointActionEvidence>(StringComparer.Ordinal);
                    if (artifact?.Result.Items is { } items)
                    {
                        foreach (var item in items)
                            entries.TryAdd(item.ActionId, EndpointActionEvidence.FromResultItem(stage, artifact, item));
                    }
                    itemsByActionId = entries;
                    batchResults.Add(key, itemsByActionId);
                }

                if (itemsByActionId.TryGetValue(actionId, out var itemEvidence))
                    return itemEvidence;
            }

            var itemStatePath = EndpointJobLayout.EndpointWorkItemStatePath(root, operationId.Value, actionId);
            var state = await TryReadItemStateAsync(itemStatePath, cancellationToken);
            if (state is null)
                continue;

            if (!string.Equals(state.OperationId.Value, operationId.Value, StringComparison.Ordinal) ||
                !string.Equals(state.ActionId, actionId, StringComparison.Ordinal))
            {
                continue;
            }

            return EndpointActionEvidence.FromItemState(root, stage, state);
        }

        return null;
    }

    private async Task<int> AppendTransitionPathAsync(
        JobHandle job,
        string actionId,
        ActionState currentState,
        ActionState targetState,
        EndpointActionEvidence evidence,
        CancellationToken cancellationToken)
    {
        if (ActionStates.IsTerminal(currentState))
            return 0;

        var transitions = TransitionPath(currentState, targetState);
        var synthesized = 0;
        foreach (var toState in transitions)
        {
            if (toState == currentState)
                continue;

            await AppendAsync(
                job,
                actionId,
                currentState,
                toState,
                MessageFor(toState, evidence),
                DetailsFor(toState, evidence),
                cancellationToken);

            currentState = toState;
            synthesized++;
        }

        return synthesized;
    }

    private static IReadOnlyList<ActionState> TransitionPath(ActionState currentState, ActionState targetState)
    {
        if (targetState is ActionState.Failed or ActionState.DestinationVerificationFailed)
            return currentState == targetState ? [] : [targetState];

        var currentRank = Rank(currentState);
        var targetRank = Rank(targetState);
        if (targetRank is null || currentRank is null || currentRank >= targetRank)
            return [];

        return targetState switch
        {
            ActionState.CopyingToStaging => [ActionState.CopyingToStaging],
            ActionState.CopiedToStaging => [ActionState.CopiedToStaging],
            ActionState.DestinationVerifying => StepsFrom(currentRank.Value, [
                ActionState.CopiedToStaging,
                ActionState.DestinationVerifying
            ]),
            ActionState.Finalizing => StepsFrom(currentRank.Value, [
                ActionState.CopiedToStaging,
                ActionState.DestinationVerifying,
                ActionState.Finalizing
            ]),
            ActionState.Finalized => StepsFrom(currentRank.Value, [
                ActionState.CopiedToStaging,
                ActionState.DestinationVerifying,
                ActionState.Finalized
            ]),
            _ => []
        };
    }

    private static IReadOnlyList<ActionState> StepsFrom(int currentRank, IReadOnlyList<ActionState> path) =>
        path.Where(step => Rank(step) > currentRank).ToArray();

    private static int? Rank(ActionState state) =>
        state switch
        {
            ActionState.Approved => 0,
            ActionState.CopyingToStaging => 1,
            ActionState.CopiedToStaging => 2,
            ActionState.DestinationVerifying => 3,
            ActionState.Finalizing => 4,
            ActionState.Finalized => 5,
            _ => null
        };

    private static ActionState? TargetStateForSourceEvidence(EndpointActionEvidence evidence)
    {
        if (evidence.ResultItem is { } resultItem)
        {
            return resultItem.Status switch
            {
                EndpointOperationStatus.Succeeded => ActionState.CopiedToStaging,
                EndpointOperationStatus.Failed or EndpointOperationStatus.Cancelled or EndpointOperationStatus.Rejected => ActionState.Failed,
                _ => null
            };
        }

        if (evidence.ItemState is not { } itemState)
            return null;

        return itemState.Status switch
        {
            EndpointWorkItemStatus.SourceProving or EndpointWorkItemStatus.StagingPayload => ActionState.CopyingToStaging,
            EndpointWorkItemStatus.PayloadStaged or EndpointWorkItemStatus.Succeeded => ActionState.CopiedToStaging,
            EndpointWorkItemStatus.Failed when itemState.AttemptCount >= ExhaustedItemAttempts => ActionState.Failed,
            EndpointWorkItemStatus.Cancelled or EndpointWorkItemStatus.Rejected => ActionState.Failed,
            _ => null
        };
    }

    private static ActionState? TargetStateForDestinationEvidence(EndpointActionEvidence evidence)
    {
        if (evidence.ResultItem is { } resultItem)
        {
            return resultItem.Status switch
            {
                EndpointOperationStatus.Succeeded => ActionState.Finalized,
                EndpointOperationStatus.Failed when IsDestinationVerificationFailure(resultItem) =>
                    ActionState.DestinationVerificationFailed,
                EndpointOperationStatus.Failed or EndpointOperationStatus.Cancelled or EndpointOperationStatus.Rejected =>
                    ActionState.Failed,
                _ => null
            };
        }

        if (evidence.ItemState is not { } itemState)
            return null;

        return itemState.Status switch
        {
            EndpointWorkItemStatus.DestinationVerifying => ActionState.DestinationVerifying,
            EndpointWorkItemStatus.DestinationFinalizing => ActionState.Finalizing,
            EndpointWorkItemStatus.Succeeded => ActionState.Finalized,
            EndpointWorkItemStatus.DestinationVerificationFailed => ActionState.DestinationVerificationFailed,
            EndpointWorkItemStatus.Failed when itemState.AttemptCount >= ExhaustedItemAttempts => ActionState.Failed,
            EndpointWorkItemStatus.Cancelled or EndpointWorkItemStatus.Rejected => ActionState.Failed,
            _ => null
        };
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
            var result = await TryReadResultAsync(root, operationId, failed, cancellationToken);
            if (result is not null)
                return result;
        }

        return null;
    }

    private async Task<EndpointWorkResultArtifact?> TryReadResultAsync(
        string endpointJobRoot,
        EndpointOperationId operationId,
        bool failed,
        CancellationToken cancellationToken)
    {
        var path = failed
            ? EndpointJobLayout.FailedEndpointWorkFailurePath(endpointJobRoot, operationId.Value)
            : EndpointJobLayout.CompletedEndpointWorkResultPath(endpointJobRoot, operationId.Value);

        if (!_artifacts.ResultExists(path))
            return null;

        try
        {
            var result = await _artifacts.ReadResultAsync(path, cancellationToken);
            if (!string.Equals(result.OperationId.Value, operationId.Value, StringComparison.Ordinal))
                return null;

            return new EndpointWorkResultArtifact(endpointJobRoot, operationId, result);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Missing or malformed artifacts are ignored here; endpoint recovery writes
            // explicit failed results for claimed work that must affect orchestration.
            return null;
        }
    }

    private async Task<EndpointWorkItemState?> TryReadItemStateAsync(
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _artifacts.TryReadItemStateAsync(path, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsDestinationVerificationFailure(EndpointWorkResult result) =>
        !string.IsNullOrWhiteSpace(result.ExpectedChecksum) &&
        !string.IsNullOrWhiteSpace(result.ActualChecksum) &&
        !string.Equals(result.ExpectedChecksum, result.ActualChecksum, StringComparison.OrdinalIgnoreCase);

    private static bool IsDestinationVerificationFailure(EndpointWorkResultItem item) =>
        !string.IsNullOrWhiteSpace(item.ExpectedChecksum) &&
        !string.IsNullOrWhiteSpace(item.ActualChecksum) &&
        !string.Equals(item.ExpectedChecksum, item.ActualChecksum, StringComparison.OrdinalIgnoreCase);

    private static string MessageFor(ActionState toState, EndpointActionEvidence evidence) =>
        toState switch
        {
            ActionState.CopyingToStaging => "Reconciled source endpoint staging progress.",
            ActionState.CopiedToStaging => evidence.Stage == EndpointActionEvidenceStage.Source
                ? "Reconciled from endpoint-work source item state."
                : "Reconciled destination endpoint progress after source staging.",
            ActionState.DestinationVerifying => "Reconciled destination endpoint verification progress.",
            ActionState.Finalizing => "Reconciled destination endpoint finalization progress.",
            ActionState.Finalized => "Reconciled from endpoint-work destination item result.",
            ActionState.DestinationVerificationFailed => "Reconciled destination endpoint verification failure.",
            ActionState.Failed => "Reconciled endpoint-work item failure.",
            _ => "Reconciled endpoint-work item state."
        };

    private static Dictionary<string, string> DetailsFor(ActionState toState, EndpointActionEvidence evidence)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["source"] = evidence.Source,
            ["endpointJobRoot"] = evidence.EndpointJobRoot,
            ["endpointOperationId"] = evidence.OperationId.Value,
            ["endpointId"] = evidence.EndpointId.Value,
            ["stage"] = evidence.Stage.ToString()
        };

        if (evidence.ResultItem is { } item)
        {
            details["status"] = item.Status.ToString();
            details["relativePath"] = item.RelativePath;
            AddFailureDetails(details, item.FailureKind, item.Message);
            AddChecksumDetails(details, item.ExpectedChecksum, item.ActualChecksum, item.ChecksumAlgorithm);
            AddBytes(details, item.FinalSizeBytes);
        }
        else if (evidence.ItemState is { } state)
        {
            details["status"] = state.Status.ToString();
            details["relativePath"] = state.RelativePath;
            details["attemptCount"] = state.AttemptCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            AddFailureDetails(details, state.LastFailureKind, state.LastFailureMessage);
            AddChecksumDetails(details, state.ExpectedChecksum, state.ActualChecksum, state.ChecksumAlgorithm);
            AddBytes(details, state.FinalSizeBytes);
        }
        else if (evidence.OperationResult is { } result)
        {
            details["status"] = result.Status.ToString();
            AddFailureDetails(details, result.FailureKind, result.Message);
            AddChecksumDetails(details, result.ExpectedChecksum, result.ActualChecksum, result.ChecksumAlgorithm);
            AddBytes(details, result.FinalSizeBytes);
        }

        if (toState is ActionState.Failed or ActionState.DestinationVerificationFailed)
            details.TryAdd("failureKind", evidence.FailureKind?.ToString() ?? "EndpointWorkItemFailed");

        return details;
    }

    private static void AddFailureDetails(
        IDictionary<string, string> details,
        EndpointFailureKind? failureKind,
        string? message)
    {
        if (failureKind is { } kind)
            details["failureKind"] = kind.ToString();
        if (!string.IsNullOrWhiteSpace(message))
            details["message"] = message!;
    }

    private static void AddChecksumDetails(
        IDictionary<string, string> details,
        string? expected,
        string? actual,
        string? algorithm)
    {
        if (!string.IsNullOrWhiteSpace(expected))
            details["expectedHash"] = expected!;
        if (!string.IsNullOrWhiteSpace(actual))
            details["actualHash"] = actual!;
        if (!string.IsNullOrWhiteSpace(algorithm))
            details["hashAlgorithm"] = algorithm!;
    }

    private static void AddBytes(IDictionary<string, string> details, long? bytes)
    {
        if (bytes is { } value)
            details["bytes"] = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static EndpointOperationId? TryFindDispatchOperationId(JobHandle job, string suffix)
    {
        var proof = job.Metadata.ExecutionDispatchProof;
        if (proof?.EndpointOperationIds is not { Count: > 0 })
            return null;

        var operationId = proof.EndpointOperationIds
            .FirstOrDefault(id => id.EndsWith(suffix, StringComparison.Ordinal));
        return operationId is null ? null : EndpointOperationId.Parse(operationId);
    }

    private static EndpointOperationId OperationId(string runId, string actionId, string suffix) =>
        EndpointOperationId.Parse($"{runId}-{actionId}-{suffix}");

    private sealed record EndpointWorkResultArtifact(
        string EndpointJobRoot,
        EndpointOperationId OperationId,
        EndpointWorkResult Result);

    private enum EndpointActionEvidenceStage
    {
        Source,
        Destination
    }

    private sealed record EndpointActionEvidence(
        string Source,
        string EndpointJobRoot,
        EndpointOperationId OperationId,
        EndpointIdentity EndpointId,
        EndpointActionEvidenceStage Stage,
        EndpointWorkResult? OperationResult,
        EndpointWorkResultItem? ResultItem,
        EndpointWorkItemState? ItemState)
    {
        public EndpointFailureKind? FailureKind =>
            ResultItem?.FailureKind ??
            ItemState?.LastFailureKind ??
            OperationResult?.FailureKind;

        public static EndpointActionEvidence FromResultItem(
            EndpointActionEvidenceStage stage,
            EndpointWorkResultArtifact artifact,
            EndpointWorkResultItem item) =>
            new(
                stage == EndpointActionEvidenceStage.Source
                    ? "endpoint-work-source-item-result"
                    : "endpoint-work-destination-item-result",
                artifact.EndpointJobRoot,
                artifact.OperationId,
                artifact.Result.EndpointId,
                stage,
                artifact.Result,
                item,
                null);

        public static EndpointActionEvidence FromItemState(
            string endpointJobRoot,
            EndpointActionEvidenceStage stage,
            EndpointWorkItemState state) =>
            new(
                stage == EndpointActionEvidenceStage.Source
                    ? "endpoint-work-source-item-state"
                    : "endpoint-work-destination-item-state",
                endpointJobRoot,
                state.OperationId,
                state.EndpointId,
                stage,
                null,
                null,
                state);

        public static EndpointActionEvidence FromOperationResult(
            EndpointActionEvidenceStage stage,
            EndpointWorkResultArtifact artifact,
            string source) =>
            new(
                source,
                artifact.EndpointJobRoot,
                artifact.OperationId,
                artifact.Result.EndpointId,
                stage,
                artifact.Result,
                null,
                null);
    }
}

public sealed record ReconciliationOutcome(int SynthesizedEventCount);
