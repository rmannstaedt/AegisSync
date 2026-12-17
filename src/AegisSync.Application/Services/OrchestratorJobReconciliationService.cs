namespace AegisSync.Application;

// Synthesizes events into the orchestrator's per-action event log for endpoint-work outcomes the
// orchestrator did not observe directly (for example, after an endpoint wrote item state/results).
public class OrchestratorJobReconciliationService
{
    private const int ExhaustedItemAttempts = EndpointItemEvidence.MaxItemAttempts;
    private readonly IEndpointWorkArtifactStore _artifacts;
    private readonly IClock _clock;
    private readonly EndpointJobRootMap? _configuredRoots;
    private readonly EndpointSpoolAvailability? _availability;
    private readonly EndpointPathNamespaces _endpointPaths;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _runLocks =
        new(StringComparer.Ordinal);

    public OrchestratorJobReconciliationService(
        IEndpointWorkArtifactStore artifacts,
        IClock clock, EndpointJobRootMap? configuredRoots = null, EndpointSpoolAvailability? availability = null,
        EndpointPathNamespaces? endpointPaths = null)
    {
        _artifacts = artifacts;
        _clock = clock;
        _configuredRoots = configuredRoots;
        _availability = availability;
        _endpointPaths = endpointPaths ?? EndpointPathNamespaces.Shared;
    }

    public EndpointFileWaits FileWaits { get; } = new();

    // Mirror and two-way operations also publish waits but do not feed one-way timing estimates.
    internal async Task ObserveOtherWaitsAsync(JobMetadata job, IReadOnlyList<string> roots, CancellationToken ct)
    {
        if (job.ExecutionDispatchProof is not { } proof)
            return;
        foreach (var id in proof.EndpointOperationIds)
        {
            var operation = EndpointOperationId.Parse(id);
            if (operation == EndpointCopyBatchOperations.SourceFor(job.RunId) ||
                operation == EndpointCopyBatchOperations.DestinationFor(job.RunId))
                continue;
            var route = proof.EndpointRoutes.FirstOrDefault(row => row.OperationId == id);
            var endpoint = route is not null ? EndpointIdentity.Parse(route.EndpointId) :
                ManagedEndpointRoles.ForSide(operation == EndpointMirrorOperations.SourceFor(job.RunId)
                    ? proof.SourceSide : proof.SourceSide.Opposite());
            var locations = RootsFor(endpoint, roots);
            if (HasTerminalArtifact(operation, locations))
            {
                FileWaits.Update(job.RunId, operation, null);
                continue;
            }
            foreach (var root in locations.Where(CanReadRoot))
            {
                var path = Path.Combine(EndpointJobLayout.Working(root), EndpointJobLayout.EndpointWorkProgressFileName(id));
                try
                {
                    var progress = await _artifacts.ReadProgressAsync(path, ct);
                    if (progress.OperationId == operation && progress.EndpointId == endpoint)
                    {
                        FileWaits.Update(job.RunId, operation, progress.FileWait);
                        break;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // A missing progress sample says nothing about the durable outcome.
                }
            }
        }
    }

    // A hint for throttling repeated large-plan replay. Only full reconciliation can credit an action.
    internal int CountTerminalRoutes(JobExecutionDispatchProof proof, IReadOnlyList<string> roots) =>
        proof.EndpointRoutes.Count(route => HasTerminalArtifact(EndpointOperationId.Parse(route.OperationId),
            RootsFor(EndpointIdentity.Parse(route.EndpointId), roots)));

    internal bool HasTerminalCopyBatchArtifacts(string runId, EndpointSide sourceSide, IReadOnlyList<string> endpointJobRoots) =>
        HasTerminalArtifact(EndpointCopyBatchOperations.SourceFor(runId),
            RootsFor(ManagedEndpointRoles.ForSide(sourceSide), endpointJobRoots)) &&
        HasTerminalArtifact(EndpointCopyBatchOperations.DestinationFor(runId),
            RootsFor(ManagedEndpointRoles.ForSide(sourceSide.Opposite()), endpointJobRoots));

    // Keeps progress observation information together while orchestrator job reconciliation service processes it.
    internal sealed record ProgressObservation(
        IReadOnlySet<string> Actions, EndpointWorkerTiming? Copy, EndpointWorkerTiming? Verify);

    internal async Task<ProgressObservation> ReadProgressAsync(
        string runId, EndpointSide sourceSide, IReadOnlyList<string> roots, CancellationToken ct)
    {
        var actions = new HashSet<string>(StringComparer.Ordinal);
        EndpointWorkerTiming? copy = null;
        EndpointWorkerTiming? verify = null;
        foreach (var (operation, endpointId, isCopy) in new[]
        {
            (EndpointCopyBatchOperations.SourceFor(runId), ManagedEndpointRoles.ForSide(sourceSide), true),
            (EndpointCopyBatchOperations.DestinationFor(runId), ManagedEndpointRoles.ForSide(sourceSide.Opposite()), false)
        })
        {
            foreach (var root in RootsFor(endpointId, roots).Where(CanReadRoot))
            {
                var path = Path.Combine(EndpointJobLayout.Working(root), EndpointJobLayout.EndpointWorkProgressFileName(operation.Value));
                EndpointWorkProgress progress;
                try
                {
                    progress = await _artifacts.ReadProgressAsync(path, ct);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    continue;
                }

                if (progress.OperationId != operation || progress.EndpointId != endpointId)
                    continue;
                FileWaits.Update(runId, operation, progress.FileWait is not null && HasTerminalArtifact(operation, [root])
                    ? null : progress.FileWait);
                if (isCopy)
                    copy = progress.WorkerTiming;
                else
                    verify = progress.WorkerTiming;
                if (!string.IsNullOrWhiteSpace(progress.CurrentActionId))
                    actions.Add(progress.CurrentActionId);
                foreach (var item in (progress.Items ?? []).TakeLast(8))
                    actions.Add(item.ActionId);
                break;
            }
        }

        return new(actions, copy, verify);
    }

    private bool HasTerminalArtifact(EndpointOperationId operationId, IReadOnlyList<string> endpointJobRoots) =>
        endpointJobRoots.Where(CanReadRoot).Any(root =>
            _artifacts.ResultExists(EndpointJobLayout.CompletedEndpointWorkResultPath(root, operationId.Value)) ||
            _artifacts.ResultExists(EndpointJobLayout.FailedEndpointWorkFailurePath(root, operationId.Value)));

    private bool CanReadRoot(string path) => _availability?.CanAccess(path) != false;

    private IReadOnlyList<string> RootsFor(EndpointIdentity endpoint, IReadOnlyList<string> fallback) =>
        _configuredRoots is null ? fallback : [_configuredRoots.GetRequired(endpoint)];

    public async Task<ReconciliationOutcome> ReconcileAsync(
        JobHandle job,
        string endpointJobRoot,
        CancellationToken cancellationToken = default) =>
        await ReconcileAsync(job, [endpointJobRoot], cancellationToken);

    public async Task<ReconciliationOutcome> ReconcileAsync(
        JobHandle job,
        IReadOnlyList<string> endpointJobRoots,
        CancellationToken cancellationToken = default) =>
        await ReconcileAsync(job, endpointJobRoots, states: null, cancellationToken);

    internal async Task<ReconciliationOutcome> ReconcileAsync(
        JobHandle job, IReadOnlyList<string> endpointJobRoots,
        IReadOnlyList<ActionCurrentState>? states, CancellationToken cancellationToken)
    {
        var runLock = _runLocks.GetOrAdd(job.RunId, _ => new SemaphoreSlim(1, 1));
        await runLock.WaitAsync(cancellationToken);
        try
        {
            var result = await ReconcileCoreAsync(job, endpointJobRoots, states, cancellationToken);
            if (result.SynthesizedEventCount > 0)
                await job.EventLog.FlushAsync(cancellationToken);
            return result;
        }
        finally
        {
            runLock.Release();
        }
    }

    private async Task<ReconciliationOutcome> ReconcileCoreAsync(
        JobHandle job,
        IReadOnlyList<string> endpointJobRoots,
        IReadOnlyList<ActionCurrentState>? cachedStates,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(job.Plan.EndpointPathRevision, _endpointPaths.Revision, StringComparison.Ordinal) ||
            (job.Metadata.ExecutionDispatchProof is { } proof && (job.Plan.SyncMode == SyncMode.TwoWay
                ? TwoWayOperations.Routes(job.Plan).Any(route => !proof.EndpointRoutes.Contains(route))
                : proof.SourceSide != job.Plan.SourceSide)))
            return new ReconciliationOutcome(0);

        var roots = endpointJobRoots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var currentStates = cachedStates ?? await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
        var stateByActionId = currentStates.ToDictionary(s => s.ActionId);
        var batchResults = new Dictionary<(string Root, EndpointOperationId OperationId, bool Failed),
            IReadOnlyDictionary<string, EndpointActionEvidence>>();
        var recoveredDirections = new Dictionary<EndpointSide, bool>();

        var synthesized = 0;

        foreach (var action in job.Plan.Actions.Where(PlanExecutionAdmission.IsApprovedCopy))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!stateByActionId.TryGetValue(action.ActionId, out var current))
                current = new ActionCurrentState { ActionId = action.ActionId, State = ActionState.Approved };

            if (ActionStates.IsTerminal(current.State))
                continue;

            var sourceSide = TwoWayOperations.SourceFor(job.Plan, action);
            var sourceBatchOperationId = CopyOperation(job, sourceSide, onSource: true);
            var destinationBatchOperationId = CopyOperation(job, sourceSide, onSource: false);
            var destinationEvidence = destinationBatchOperationId is null
                ? null
                : await FindBatchEvidenceAsync(
                    roots,
                    destinationBatchOperationId,
                    job,
                    action,
                    EndpointActionEvidenceStage.Destination,
                    batchResults,
                    cancellationToken);
            var destinationTarget = destinationEvidence is null
                ? null
                : TargetStateForDestinationEvidence(destinationEvidence);

            if (destinationEvidence is not null && destinationTarget is not null)
            {
                if (destinationTarget == ActionState.Finalized && !recoveredDirections.ContainsKey(sourceSide))
                {
                    // Reconciliation runs during normal execution too. Read restart evidence once per batch.
                    recoveredDirections[sourceSide] = job.Metadata.OrchestratorExecutionInterrupted ||
                        await WasCopyBatchRecoveredAsync(job, sourceSide, roots, cancellationToken);
                }

                synthesized += await AppendTransitionPathAsync(
                    job,
                    action.ActionId,
                    current.State,
                    destinationTarget.Value,
                    destinationEvidence,
                    cancellationToken,
                    recoveredDirections.GetValueOrDefault(sourceSide), sourceSide);
                continue;
            }

            var sourceEvidence = sourceBatchOperationId is null
                ? null
                : await FindBatchEvidenceAsync(
                    roots,
                    sourceBatchOperationId,
                    job,
                    action,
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
                    cancellationToken, sourceSide: sourceSide);
                continue;
            }

        }

        foreach (var group in job.Plan.Actions.Where(MirrorActions.IsApproved)
                     .GroupBy(action => (Side: TwoWayOperations.SourceFor(job.Plan, action),
                         Creates: job.Plan.SyncMode == SyncMode.TwoWay && action.Type == SyncActionType.CreateDirectory)))
            synthesized += await ReconcileMirrorAsync(job, roots, stateByActionId, group.Key.Side, group.Key.Creates,
                group.ToArray(), cancellationToken);
        return new ReconciliationOutcome(synthesized);
    }

    private async Task<bool> WasCopyBatchRecoveredAsync(JobHandle job, EndpointSide side, IReadOnlyList<string> endpointJobRoots,
        CancellationToken cancellationToken)
    {
        var batches = new[]
        {
            (ManagedEndpointRoles.ForSide(side), CopyOperation(job, side, onSource: true)),
            (ManagedEndpointRoles.ForSide(side.Opposite()), CopyOperation(job, side, onSource: false))
        };
        foreach (var (endpoint, operation) in batches)
        {
            if (operation is null)
                continue;
            foreach (var root in RootsFor(endpoint, endpointJobRoots).Where(CanReadRoot))
            {
                if (await EndpointWorkInterruption.WasRecoveredAsync(_artifacts, root, operation, endpoint, job.RunId,
                    cancellationToken))
                    return true;
            }
        }

        return false;
    }

    private async Task<int> ReconcileMirrorAsync(JobHandle job, IReadOnlyList<string> endpointJobRoots,
        IReadOnlyDictionary<string, ActionCurrentState> states, EndpointSide sourceSide, bool creates,
        IReadOnlyList<SyncAction> actions, CancellationToken cancellationToken)
    {
        var operation = job.Plan.SyncMode == SyncMode.TwoWay
            ? TwoWayOperations.DirectoryOrRemoval(job.RunId, sourceSide, creates, onSource: false)
            : EndpointMirrorOperations.DestinationFor(job.RunId);
        if (job.Metadata.ExecutionDispatchProof?.EndpointOperationIds.Contains(operation.Value) != true)
            return 0;
        var approved = actions.ToDictionary(action => action.ActionId, StringComparer.Ordinal);
        if (approved.Count == 0)
            return 0;

        var destination = ManagedEndpointRoles.ForSide(sourceSide.Opposite());
        foreach (var root in RootsFor(destination, endpointJobRoots).Where(CanReadRoot))
        {
            var artifact = await TryReadResultAsync(root, operation, failed: false, cancellationToken)
                ?? await TryReadResultAsync(root, operation, failed: true, cancellationToken);
            if (artifact?.Result.EndpointId != destination || artifact.Result.Items is not { } items)
                continue;

            var count = 0;
            foreach (var group in items.GroupBy(item => item.ActionId, StringComparer.Ordinal))
            {
                if (!approved.TryGetValue(group.Key, out var action) || group.Count() != 1)
                    continue;
                var state = states.GetValueOrDefault(action.ActionId)?.State ?? ActionState.Approved;
                if (ActionStates.IsTerminal(state))
                    continue;
                var item = group.Single();
                if (!string.Equals(item.RelativePath, action.RelativePath.Value, StringComparison.Ordinal))
                    continue;
                if (item.Status == EndpointOperationStatus.Succeeded)
                {
                    var target = _endpointPaths.Resolve(destination,
                        TwoWayOperations.TargetPath(TwoWayOperations.RootFor(job.Plan, sourceSide.Opposite()), action.RelativePath));
                    if (!string.Equals(item.DestinationPath, target, StringComparison.OrdinalIgnoreCase) ||
                        (action.Type == SyncActionType.Delete &&
                         !MirrorActions.MatchesRemovalResult(job.Plan, action, item.ActualChecksum, item.StagedPayloadPath)))
                        continue;
                }

                var succeeded = item.Status == EndpointOperationStatus.Succeeded;
                await AppendAsync(job, action.ActionId, state, succeeded ? ActionState.Finalized : ActionState.Failed,
                    item.Message ?? artifact.Result.Message ?? $"{destination.Value} recorded the mirror result.",
                    MirrorActions.EventDetails(job.Plan, succeeded ? item.ActualChecksum : null, item.StagedPayloadPath,
                        sourceSide: sourceSide), cancellationToken);
                count++;
            }
            return count;
        }
        return 0;
    }

    private async Task<EndpointActionEvidence?> FindBatchEvidenceAsync(
        IReadOnlyList<string> endpointJobRoots,
        EndpointOperationId operationId,
        JobHandle job,
        SyncAction action,
        EndpointActionEvidenceStage stage,
        Dictionary<(string Root, EndpointOperationId OperationId, bool Failed),
            IReadOnlyDictionary<string, EndpointActionEvidence>> batchResults,
        CancellationToken cancellationToken)
    {
        var isDestination = stage == EndpointActionEvidenceStage.Destination;
        var side = TwoWayOperations.SourceFor(job.Plan, action);
        var endpointId = ManagedEndpointRoles.ForSide(isDestination ? side.Opposite() : side);
        var expectedOperation = CopyOperation(job, side, onSource: !isDestination);
        if (operationId != expectedOperation || action.ExpectedSizeBytes is not { } expectedSize)
            return null;

        var destination = _endpointPaths.Resolve(endpointId,
            TwoWayOperations.TargetPath(TwoWayOperations.RootFor(job.Plan, side.Opposite()), action.RelativePath));
        var algorithm = action.ExpectedChecksumAlgorithm ?? "SHA-256";
        foreach (var root in RootsFor(endpointId, endpointJobRoots).Where(CanReadRoot))
        {
            foreach (var failed in new[] { true, false })
            {
                var key = (root, operationId, failed);
                if (!batchResults.TryGetValue(key, out var itemsByActionId))
                {
                    var artifact = await TryReadResultAsync(root, operationId, failed, cancellationToken);
                    itemsByActionId = artifact?.Result.EndpointId == endpointId && artifact.Result.Items is { } items
                        ? items.GroupBy(item => item.ActionId, StringComparer.Ordinal)
                            .Where(group => group.Count() == 1)
                            .ToDictionary(group => group.Key, group => EndpointActionEvidence.FromResultItem(stage, artifact, group.Single()),
                                StringComparer.Ordinal)
                        : new Dictionary<string, EndpointActionEvidence>(StringComparer.Ordinal);
                    batchResults.Add(key, itemsByActionId);
                }

                if (itemsByActionId.TryGetValue(action.ActionId, out var itemEvidence) &&
                    itemEvidence.ResultItem is { } item && item.RelativePath == action.RelativePath.Value &&
                    string.Equals(destination, item.DestinationPath, StringComparison.OrdinalIgnoreCase) &&
                    (item.Status != EndpointOperationStatus.Succeeded ||
                     item.AttemptCount is >= 0 and < ExhaustedItemAttempts &&
                     (isDestination
                         ? EndpointCompletionEvidence.MatchesDestination(destination, expectedSize, action.ExpectedChecksum, algorithm,
                             item.DestinationPath, item.FinalSizeBytes, item.ExpectedChecksum, item.ActualChecksum, item.ChecksumAlgorithm)
                         : item.FinalSizeBytes == expectedSize)))
                    return itemEvidence;
            }

            var itemStatePath = EndpointJobLayout.EndpointWorkItemStatePath(root, operationId.Value, action.ActionId);
            var state = await TryReadItemStateAsync(itemStatePath, cancellationToken);
            if (state is null ||
                !EndpointCompletionEvidence.MatchesIdentity(
                    state, operationId, endpointId, job.RunId, action.ActionId, action.RelativePath.Value, side) ||
                !string.Equals(destination, state.FinalDestinationPath, StringComparison.OrdinalIgnoreCase))
                continue;

            if (state.Status is EndpointWorkItemStatus.Succeeded or EndpointWorkItemStatus.PayloadStaged &&
                (state.AttemptCount >= ExhaustedItemAttempts ||
                 (isDestination
                     ? !EndpointCompletionEvidence.MatchesDestination(destination, expectedSize, action.ExpectedChecksum, algorithm,
                         state.FinalDestinationPath, state.FinalSizeBytes, state.ExpectedChecksum, state.ActualChecksum, state.ChecksumAlgorithm)
                     : state.FinalSizeBytes != expectedSize)))
                continue;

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
        CancellationToken cancellationToken,
        bool interrupted = false,
        EndpointSide? sourceSide = null)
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
                MessageFor(toState, evidence, interrupted),
                DetailsFor(toState, evidence, job.Plan, sourceSide),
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
            EndpointWorkItemStatus.Failed when itemState.AttemptCount >= ExhaustedItemAttempts ||
                itemState.LastFailureKind == EndpointFailureKind.FileLocked => ActionState.Failed,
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
            EndpointWorkItemStatus.Failed when itemState.AttemptCount >= ExhaustedItemAttempts ||
                itemState.LastFailureKind == EndpointFailureKind.FileLocked => ActionState.Failed,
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

    private static bool IsDestinationVerificationFailure(EndpointWorkResultItem item) =>
        item.FailureKind == EndpointFailureKind.PayloadVerificationFailed ||
        !string.IsNullOrWhiteSpace(item.ExpectedChecksum) &&
        !string.IsNullOrWhiteSpace(item.ActualChecksum) &&
        !string.Equals(item.ExpectedChecksum, item.ActualChecksum, StringComparison.OrdinalIgnoreCase);

    private static string MessageFor(ActionState toState, EndpointActionEvidence evidence, bool interrupted) =>
        toState switch
        {
            ActionState.CopyingToStaging => "Reconciled source endpoint staging progress.",
            ActionState.CopiedToStaging => evidence.Stage == EndpointActionEvidenceStage.Source
                ? "Reconciled from endpoint-work source item state."
                : "Reconciled destination endpoint progress after source staging.",
            ActionState.DestinationVerifying => "Reconciled destination endpoint verification progress.",
            ActionState.Finalizing => "Reconciled destination endpoint finalization progress.",
            ActionState.Finalized => EndpointWorkInterruption.CopyCompletionMessage(interrupted,
                evidence.ItemState?.CompletionMessage ?? evidence.ResultItem?.Message),
            ActionState.DestinationVerificationFailed => evidence.ResultItem?.Message ?? evidence.ItemState?.LastFailureMessage ??
                "Reconciled destination endpoint verification failure.",
            ActionState.Failed => "Reconciled endpoint-work item failure.",
            _ => "Reconciled endpoint-work item state."
        };

    private static Dictionary<string, string> DetailsFor(ActionState toState, EndpointActionEvidence evidence, SyncPlan plan,
        EndpointSide? sourceSide)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["source"] = evidence.Source,
            ["endpointJobRoot"] = evidence.EndpointJobRoot,
            ["endpointOperationId"] = evidence.OperationId.Value,
            ["endpointId"] = evidence.EndpointId.Value,
            ["sourceEndpointId"] = sourceSide is null ? plan.SourceEndpointId : ManagedEndpointRoles.ForSide(sourceSide.Value).Value,
            ["destinationEndpointId"] = sourceSide is null ? plan.DestinationEndpointId : ManagedEndpointRoles.ForSide(sourceSide.Value.Opposite()).Value,
            ["stage"] = evidence.Stage.ToString()
        };

        if (evidence.ResultItem is { } item)
        {
            details["status"] = item.Status.ToString();
            details["relativePath"] = item.RelativePath;
            if (item.AttemptCount is { } attemptCount)
                details["attemptCount"] = attemptCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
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
        var failedPath = evidence.ResultItem?.FailedPayloadPath ?? evidence.ItemState?.FailedPayloadPath;
        if (!string.IsNullOrWhiteSpace(failedPath))
            details["failedPayloadPath"] = failedPath;
        if (toState is ActionState.Failed or ActionState.DestinationVerificationFailed)
            details.TryAdd("failureKind", evidence.FailureKind?.ToString() ?? "EndpointWorkItemFailed");
        if (toState == ActionState.Finalized)
            VerifiedCopyRootDetails.AddTo(details, evidence.ResultItem?.VerifiedCopyRoots ?? evidence.ItemState?.VerifiedCopyRoots);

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

    private static EndpointOperationId? CopyOperation(JobHandle job, EndpointSide side, bool onSource)
    {
        var operation = job.Plan.SyncMode == SyncMode.TwoWay ? TwoWayOperations.Copy(job.RunId, side, onSource) :
            onSource ? EndpointCopyBatchOperations.SourceFor(job.RunId) : EndpointCopyBatchOperations.DestinationFor(job.RunId);
        return job.Metadata.ExecutionDispatchProof?.EndpointOperationIds.Contains(operation.Value) == true ? operation : null;
    }

    // Associates terminal endpoint evidence with its durable location.
    private sealed record EndpointWorkResultArtifact(
        string EndpointJobRoot,
        EndpointOperationId OperationId,
        EndpointWorkResult Result);

    // Defines the endpoint action evidence stage choices understood by the workflow.
    private enum EndpointActionEvidenceStage
    {
        Source,
        Destination
    }

    // Carries endpoint proof that can advance a specific action during reconciliation.
    private sealed record EndpointActionEvidence(
        string Source,
        string EndpointJobRoot,
        EndpointOperationId OperationId,
        EndpointIdentity EndpointId,
        EndpointActionEvidenceStage Stage,
        EndpointWorkResultItem? ResultItem,
        EndpointWorkItemState? ItemState)
    {
        public EndpointFailureKind? FailureKind =>
            ResultItem?.FailureKind ??
            ItemState?.LastFailureKind;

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
                state);
    }
}

// Reports whether durable endpoint evidence advanced or settled the observed job state.
public sealed record ReconciliationOutcome(int SynthesizedEventCount);
