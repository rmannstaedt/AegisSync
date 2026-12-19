namespace AegisSync.Application;

// Synthesizes events into the orchestrator's per-action event log for endpoint-work outcomes the
// orchestrator did not observe directly (for example, after an endpoint wrote item state/results).
public class OrchestratorJobReconciliationService
{
    private readonly IEndpointWorkArtifactStore _artifacts;
    private readonly IClock _clock;
    private readonly EndpointJobRootMap? _configuredRoots;
    private readonly EndpointSpoolAvailability? _availability;
    private readonly EndpointPathNamespaces _endpointPaths;
    private readonly IEndpointDispatchReader? _dispatches;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _runLocks =
        new(StringComparer.Ordinal);

    public OrchestratorJobReconciliationService(
        IEndpointWorkArtifactStore artifacts,
        IClock clock, EndpointJobRootMap? configuredRoots = null, EndpointSpoolAvailability? availability = null,
        EndpointPathNamespaces? endpointPaths = null, IEndpointDispatchReader? dispatches = null)
    {
        _dispatches = dispatches;
        _artifacts = artifacts;
        _clock = clock;
        _configuredRoots = configuredRoots;
        _availability = availability;
        _endpointPaths = endpointPaths ?? EndpointPathNamespaces.Shared;
    }

    public EndpointFileWaits FileWaits { get; } = new();
    public EndpointObservations Observations { get; } = new();

    // Mirror and two-way operations also publish waits but do not feed one-way timing estimates.
    internal async Task ObserveOtherWaitsAsync(JobMetadata job, IReadOnlyList<string> roots, CancellationToken ct)
    {
        if (job.ExecutionDispatchProof is not { } proof)
            return;
        foreach (var route in EndpointDispatchRoutes.For(job.RunId, proof))
        {
            var operation = EndpointOperationId.Parse(route.OperationId);
            if (operation == EndpointCopyBatchOperations.SourceFor(job.RunId) ||
                operation == EndpointCopyBatchOperations.DestinationFor(job.RunId))
                continue;
            var endpoint = EndpointIdentity.Parse(route.EndpointId);
            var locations = RootsFor(endpoint, roots);
            var active = RequestOutstanding(operation, locations);
            if (active == false && HasTerminalArtifact(operation, locations))
            {
                FileWaits.Update(job.RunId, operation, null);
                Observations.Settled(job.RunId, operation);
                continue;
            }
            Observations.Observe(job.RunId, operation, endpoint, _clock.UtcNow, null, job.Waits, active == true);
            foreach (var root in locations.Where(CanReadRoot))
            {
                var path = Path.Combine(EndpointJobLayout.Working(root), EndpointJobLayout.EndpointWorkProgressFileName(route.OperationId));
                try
                {
                    var progress = await _artifacts.ReadProgressAsync(path, ct);
                    if (progress.OperationId == operation && progress.EndpointId == endpoint)
                    {
                        FileWaits.Update(job.RunId, operation, progress.FileWait);
                        Observations.Observe(job.RunId, operation, endpoint, _clock.UtcNow, progress, job.Waits);
                        break;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A missing progress sample says nothing about the durable outcome.
                }
            }
        }
    }

    // Unknown accessibility must neither start a timer nor erase one backed by a real request.
    private bool? RequestOutstanding(EndpointOperationId operation, IReadOnlyList<string> locations)
    {
        var name = EndpointJobLayout.EndpointWorkRequestFileName(operation.Value);
        bool? result = locations.Count == 0 ? null : false;
        foreach (var root in locations)
        {
            if (!CanReadRoot(root))
            {
                result = null;
                continue;
            }
            try
            {
                if (_artifacts.GetRequestStamp(Path.Combine(EndpointJobLayout.Incoming(root), name)) is not null ||
                    _artifacts.GetRequestStamp(Path.Combine(EndpointJobLayout.Working(root), name)) is not null)
                    return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result = null;
            }
        }
        return result;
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
        string runId, JobExecutionDispatchProof proof, IReadOnlyList<string> roots, WaitLimits waits, CancellationToken ct)
    {
        var sourceSide = proof.SourceSide;
        var actions = new HashSet<string>(StringComparer.Ordinal);
        EndpointWorkerTiming? copy = null;
        EndpointWorkerTiming? verify = null;
        foreach (var (operation, endpointId, isCopy) in new[]
        {
            (EndpointCopyBatchOperations.SourceFor(runId), ManagedEndpointRoles.ForSide(sourceSide), true),
            (EndpointCopyBatchOperations.DestinationFor(runId), ManagedEndpointRoles.ForSide(sourceSide.Opposite()), false)
        })
        {
            if (!proof.EndpointOperationIds.Contains(operation.Value))
                continue;
            var locations = RootsFor(endpointId, roots);
            var active = RequestOutstanding(operation, locations);
            var settled = active == false && HasTerminalArtifact(operation, locations);
            if (settled)
            {
                Observations.Settled(runId, operation);
                FileWaits.Update(runId, operation, null);
            }
            else
                Observations.Observe(runId, operation, endpointId, _clock.UtcNow, null, waits, active == true);
            foreach (var root in locations.Where(CanReadRoot))
            {
                var path = Path.Combine(EndpointJobLayout.Working(root), EndpointJobLayout.EndpointWorkProgressFileName(operation.Value));
                EndpointWorkProgress progress;
                try
                {
                    progress = await _artifacts.ReadProgressAsync(path, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Telemetry never proves that an endpoint has stopped.
                    continue;
                }

                if (progress.OperationId != operation || progress.EndpointId != endpointId)
                    continue;
                if (!settled)
                    Observations.Observe(runId, operation, endpointId, _clock.UtcNow, progress, waits);
                FileWaits.Update(runId, operation, settled ? null : progress.FileWait);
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
            return new ReconciliationOutcome(0, DisputedEvidence: "The endpoint path namespace or dispatch route changed.");

        var roots = endpointJobRoots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var currentStates = cachedStates ?? await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
        var stateByActionId = currentStates.ToDictionary(s => s.ActionId);
        var terminal = new Dictionary<EndpointOperationId, EndpointWorkResultArtifact>();
        var publishing = job.Metadata.PendingCompletion is not null;
        if (await ReadTerminalEvidenceAsync(job, roots, terminal, stateByActionId, !publishing && cachedStates is not null,
                cancellationToken) is { } dispute)
            return new(0, DisputedEvidence: dispute);
        // Resolve both sides before projecting any transitions. A file outcome may be durable
        // before its batch is published, even for an action the journal already finalized.
        var proofs = new ReconciledTransferProofs(job, _dispatches,
            new EndpointTransferResultReader(_artifacts, _configuredRoots ?? EndpointJobRootMap.Empty, _availability), _endpointPaths);
        var transitions = new List<CopyTransition>();
        foreach (var action in job.Plan.Actions.Where(PlanExecutionAdmission.IsApprovedCopy))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = stateByActionId.GetValueOrDefault(action.ActionId)?.State ?? ActionState.Approved;
            var side = TwoWayOperations.SourceFor(job.Plan, action);
            EndpointActionEvidence? source;
            EndpointActionEvidence? receiver;
            try
            {
                source = await ReadSideAsync(EndpointActionEvidenceStage.Source);
                receiver = await ReadSideAsync(EndpointActionEvidenceStage.Destination);
            }
            catch (InvalidDataException ex)
            {
                return new(0, DisputedEvidence: $"Invalid item evidence for {action.ActionId}. {ex.Message}");
            }
            // A peer may already have succeeded using the very proof the other endpoint
            // has parked. Neither side can establish this action until the owner settles it.
            if (Pending(source) || Pending(receiver))
            {
                if (publishing || StoppedWithPendingRow(source) || StoppedWithPendingRow(receiver))
                    return new(0, DisputedEvidence: $"Unsettled endpoint evidence for action {action.ActionId}.");
                continue;
            }

            static bool Pending(EndpointActionEvidence? evidence) =>
                evidence?.ItemState is { } state && !EndpointItemEvidence.HasSettledDisposition(state);
            bool StoppedWithPendingRow(EndpointActionEvidence? evidence) =>
                Pending(evidence) && terminal.ContainsKey(evidence!.OperationId);

            var sent = source is null ? null : TargetStateForSourceEvidence(source);
            var received = receiver is null ? null : TargetStateForDestinationEvidence(receiver);
            bool ClaimedSuccess(bool onSource) => CopyOperation(job, side, onSource) is { } id &&
                terminal.TryGetValue(id, out var batch) && batch.Result.Status == EndpointOperationStatus.Succeeded;
            // A failed batch may have succeeded on individual files. Once the sender has
            // stopped, a successful receiver needs that file's own validated sender row.
            var senderStopped = CopyOperation(job, side, true) is not { } sender || terminal.ContainsKey(sender);
            if (publishing && (current != ActionState.Finalized || sent != ActionState.CopiedToStaging ||
                received != ActionState.Finalized))
                return new(0, DisputedEvidence: $"Missing transfer confirmation for pending action {action.ActionId}.");
            if ((ClaimedSuccess(true) || senderStopped && received == ActionState.Finalized) &&
                    sent != ActionState.CopiedToStaging ||
                (ClaimedSuccess(false) || current == ActionState.Finalized) && received != ActionState.Finalized)
                return new(0, DisputedEvidence: $"Conflicting or missing endpoint proof for action {action.ActionId}.");
            try
            {
                if (sent == ActionState.CopiedToStaging && source is not null)
                    await proofs.ValidateAsync(action, source.OperationId, true, source.ResultItem, source.ItemState, cancellationToken);
                if (received == ActionState.Finalized && receiver is not null)
                    await proofs.ValidateAsync(action, receiver.OperationId, false, receiver.ResultItem, receiver.ItemState, cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
            {
                return new(0, DisputedEvidence: $"Conflicting transfer evidence for {action.ActionId}. {ex.Message}");
            }
            if (ConflictingOutcomes(current, sent, received))
                return new(0, DisputedEvidence: $"Conflicting endpoint or journal results for action {action.ActionId}.");
            if (current == ActionState.Finalized && !EndpointCompletionEvidence.MatchesFinalization(
                job, action, stateByActionId[action.ActionId].TransferProof,
                receiver?.ResultItem?.ExpectedChecksum ?? receiver?.ItemState?.ExpectedChecksum,
                receiver?.ResultItem?.ActualChecksum ?? receiver?.ItemState?.ActualChecksum))
                return new(0, DisputedEvidence: $"Journal and receiver proofs disagree for {action.ActionId}.");
            if (ActionStates.IsTerminal(current))
                continue;
            if (receiver is not null && received is { } destinationState)
                transitions.Add(new(action.ActionId, current, destinationState, receiver, side));
            else if (source is not null && sent is { } sourceState)
                transitions.Add(new(action.ActionId, current, sourceState, source, side));

            Task<EndpointActionEvidence?> ReadSideAsync(EndpointActionEvidenceStage stage) =>
                CopyOperation(job, side, stage == EndpointActionEvidenceStage.Source) is { } operation
                    ? FindBatchEvidenceAsync(roots, operation, job, action, stage, terminal, cancellationToken)
                    : Task.FromResult<EndpointActionEvidence?>(null);
        }

        // A pending revision can be checked against its writers, never extended by replay.
        if (publishing)
            return new(0);

        var recoveredDirections = new Dictionary<EndpointSide, bool>();
        var synthesized = 0;
        var resumed = false;
        foreach (var step in transitions)
        {
            if (step.Target == ActionState.Finalized && !recoveredDirections.ContainsKey(step.Side))
                recoveredDirections[step.Side] = job.Metadata.OrchestratorExecutionInterrupted ||
                    await WasCopyBatchRecoveredAsync(job, step.Side, roots, cancellationToken);
            var added = await AppendTransitionPathAsync(job, step.ActionId, step.Current, step.Target, step.Evidence,
                cancellationToken, recoveredDirections.GetValueOrDefault(step.Side), step.Side);
            synthesized += added;
            resumed |= added > 0 && step.Target is ActionState.Finalized or ActionState.CopiedToStaging &&
                IsFreshProgress(job.Metadata, step.Evidence.PerformedAt);
        }

        foreach (var group in job.Plan.Actions.Where(MirrorActions.IsApproved)
                     .GroupBy(action => (Side: TwoWayOperations.SourceFor(job.Plan, action),
                         Creates: job.Plan.SyncMode == SyncMode.TwoWay && action.Type == SyncActionType.CreateDirectory)))
        {
            var mirror = await ReconcileMirrorAsync(job, stateByActionId, group.Key.Side, group.Key.Creates,
                group.ToArray(), terminal, cancellationToken);
            synthesized += mirror.SynthesizedEventCount;
            resumed |= mirror.Resumed;
        }
        return new ReconciliationOutcome(synthesized, resumed);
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

    private async Task<ReconciliationOutcome> ReconcileMirrorAsync(JobHandle job,
        IReadOnlyDictionary<string, ActionCurrentState> states, EndpointSide sourceSide, bool creates,
        IReadOnlyList<SyncAction> actions,
        IReadOnlyDictionary<EndpointOperationId, EndpointWorkResultArtifact> terminal, CancellationToken cancellationToken)
    {
        var operation = job.Plan.SyncMode == SyncMode.TwoWay
            ? TwoWayOperations.DirectoryOrRemoval(job.RunId, sourceSide, creates, onSource: false)
            : EndpointMirrorOperations.DestinationFor(job.RunId);
        if (job.Metadata.ExecutionDispatchProof?.EndpointOperationIds.Contains(operation.Value) != true)
            return new(0);
        var approved = actions.ToDictionary(action => action.ActionId, StringComparer.Ordinal);
        if (approved.Count == 0)
            return new(0);

        var destination = ManagedEndpointRoles.ForSide(sourceSide.Opposite());
        var artifact = terminal.GetValueOrDefault(operation);
        if (artifact?.Result.EndpointId != destination || artifact.Result.Items is not { } items)
            return new(0);

        var count = 0;
        var resumed = false;
        foreach (var item in items)
        {
            if (!approved.TryGetValue(item.ActionId, out var action))
                continue;
            var state = states.GetValueOrDefault(action.ActionId)?.State ?? ActionState.Approved;
            if (ActionStates.IsTerminal(state))
                continue;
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
            resumed |= succeeded && IsFreshProgress(job.Metadata, item.PerformedAt);
            await AppendAsync(job, action.ActionId, state, succeeded ? ActionState.Finalized : ActionState.Failed,
                item.Message ?? artifact.Result.Message ?? $"{destination.Value} recorded the mirror result.",
                MirrorActions.EventDetails(job.Plan, succeeded ? item.ActualChecksum : null, item.StagedPayloadPath,
                    sourceSide: sourceSide), cancellationToken);
            count++;
        }
        return new(count, resumed);

    }

    // A valid outcome can still carry an unreliable clock. It settles the action without
    // granting a new interruption window on this Orchestrator.
    private bool IsFreshProgress(JobMetadata job, DateTimeOffset? performedAt) =>
        performedAt > job.InterruptedAt && performedAt <= _clock.UtcNow;

    private async Task<EndpointActionEvidence?> FindBatchEvidenceAsync(
        IReadOnlyList<string> endpointJobRoots,
        EndpointOperationId operationId,
        JobHandle job,
        SyncAction action,
        EndpointActionEvidenceStage stage,
        IReadOnlyDictionary<EndpointOperationId, EndpointWorkResultArtifact> terminal,
        CancellationToken cancellationToken)
    {
        var isDestination = stage == EndpointActionEvidenceStage.Destination;
        var side = TwoWayOperations.SourceFor(job.Plan, action);
        var endpointId = ManagedEndpointRoles.ForSide(isDestination ? side.Opposite() : side);
        var expectedOperation = CopyOperation(job, side, onSource: !isDestination);
        if (operationId != expectedOperation || action.ExpectedSizeBytes is null)
            return null;

        // The entire terminal batch was checked before projecting any actions. Only an
        // absent row permits item-state fallback, including on an unsuccessful batch.
        if (terminal.TryGetValue(operationId, out var artifact) && artifact.Rows.TryGetValue(action.ActionId, out var row))
            return EndpointActionEvidence.FromResultItem(stage, artifact, row);

        var destination = _endpointPaths.Resolve(endpointId,
            TwoWayOperations.TargetPath(TwoWayOperations.RootFor(job.Plan, side.Opposite()), action.RelativePath));
        foreach (var root in RootsFor(endpointId, endpointJobRoots))
        {
            // A disconnected share can make existing state appear absent. Check the
            // monitor on both sides of the read, including when it returned no row.
            _availability?.RequireAccess(root);
            var itemStatePath = EndpointJobLayout.EndpointWorkItemStatePath(root, operationId.Value, action.ActionId);
            var state = await TryReadItemStateAsync(itemStatePath, cancellationToken);
            _availability?.RequireAccess(root);
            if (state is null ||
                !EndpointCompletionEvidence.MatchesIdentity(
                    state, operationId, endpointId, job.RunId, action.ActionId, action.RelativePath.Value, side) ||
                !string.Equals(destination, state.FinalDestinationPath, StringComparison.OrdinalIgnoreCase))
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
            EndpointWorkItemStatus.Failed when EndpointItemEvidence.IsSettledFailure(itemState) => ActionState.Failed,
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
            EndpointWorkItemStatus.Failed when EndpointItemEvidence.IsSettledFailure(itemState) => ActionState.Failed,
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

    // Validate each routed result once, before projecting *any* saved row. A dispute on
    // an already-finalized action must still stop dependent operations after a restart.
    private async Task<string?> ReadTerminalEvidenceAsync(JobHandle job, IReadOnlyList<string> roots,
        Dictionary<EndpointOperationId, EndpointWorkResultArtifact> results,
        IReadOnlyDictionary<string, ActionCurrentState> states, bool partial, CancellationToken ct)
    {
        if (job.Metadata.ExecutionDispatchProof is not { } proof)
            return null;
        var actions = job.Plan.Actions.ToDictionary(a => a.ActionId, StringComparer.Ordinal);
        // Inspect both sides before projecting any progress. Arrival order is irrelevant.
        var confirmedChecks = new HashSet<string>(StringComparer.Ordinal);
        var applied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var route in EndpointDispatchRoutes.For(job.RunId, proof))
        {
            var operation = EndpointOperationId.Parse(route.OperationId);
            var endpoint = EndpointIdentity.Parse(route.EndpointId);
            foreach (var root in RootsFor(endpoint, roots))
            {
                if (!CanReadRoot(root))
                {
                    Observations.Verifying(job.RunId, true);
                    throw new EndpointWorkStillRunningException($"Waiting for access to endpoint {endpoint} before reconciling {operation}.");
                }
                try
                {
                    var result = await EndpointCessationEvidence.ReadAsync(_artifacts, root, operation, endpoint, ct);
                    _availability?.RequireAccess(root);
                    if (result is null)
                        continue;
                    if (!results.TryAdd(operation, new(root, operation, result)))
                        return $"Conflicting endpoint locations for {endpoint}/{operation}.";
                    foreach (var row in result.Items ?? [])
                    {
                        if (row.FailureKind == EndpointFailureKind.InvalidOrUntrustedResponse)
                            return $"Unverified endpoint evidence for {endpoint}/{operation}, action {row.ActionId}. {row.Message}";
                        if (!actions.TryGetValue(row.ActionId, out var action))
                        {
                            if (partial)
                                continue;
                            return $"Conflicting endpoint action {row.ActionId} for {endpoint}/{operation}.";
                        }
                        if (PlanExecutionAdmission.IsApprovedCopy(action) && !MatchesCopyRow(job, operation, endpoint, action, row))
                            return $"Conflicting endpoint evidence for {endpoint}/{operation}, action {row.ActionId}.";
                        if (MirrorActions.IsApproved(action))
                        {
                            var side = TwoWayOperations.SourceFor(job.Plan, action);
                            var source = endpoint == ManagedEndpointRoles.ForSide(side);
                            var expected = job.Plan.SyncMode == SyncMode.TwoWay
                                ? TwoWayOperations.DirectoryOrRemoval(job.RunId, side, action.Type == SyncActionType.CreateDirectory, source)
                                : source ? EndpointMirrorOperations.SourceFor(job.RunId) : EndpointMirrorOperations.DestinationFor(job.RunId);
                            if (operation != expected || row.RelativePath != action.RelativePath.Value)
                                return $"Conflicting Mirror route for {row.ActionId}.";
                            if (source && result.Status == EndpointOperationStatus.Succeeded &&
                                row.Status == EndpointOperationStatus.Succeeded)
                                confirmedChecks.Add(row.ActionId);
                            if (!source && row.Status == EndpointOperationStatus.Succeeded)
                                applied.Add(row.ActionId);
                        }
                        if (MirrorActions.IsApproved(action) && states.TryGetValue(row.ActionId, out var saved) && ActionStates.IsTerminal(saved.State) &&
                            ContradictsJournal(job.Plan, action, saved.State, endpoint, row.Status))
                            return $"Conflicting journal and endpoint results for {endpoint}/{operation}, action {row.ActionId}.";
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Observations.Verifying(job.RunId, true);
                    throw new EndpointWorkStillRunningException($"Cannot currently read {endpoint}/{operation}.", ex);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return $"Cannot reconcile endpoint result {endpoint}/{operation}. {ex.Message}";
                }
            }
        }
        // A failed source operation can have no rows at all. The receiver can only
        // succeed after this action passed a successful source batch.
        applied.ExceptWith(confirmedChecks);
        return applied.Count == 0 ? null
            : $"Conflicting Mirror source check and receiver outcome for {applied.First()}.";
    }

    // Holds an observed copy transition until every selected action has passed consistency checks.
    private sealed record CopyTransition(string ActionId, ActionState Current, ActionState Target,
        EndpointActionEvidence Evidence, EndpointSide Side);

    private static bool ConflictingOutcomes(ActionState current, ActionState? source, ActionState? receiver)
    {
        if (current == ActionState.Skipped)
            return source is not null || receiver is not null;
        if (current == ActionState.Finalized || receiver == ActionState.Finalized)
            return source == ActionState.Failed ||
                receiver is ActionState.Failed or ActionState.DestinationVerificationFailed ||
                current is ActionState.Failed or ActionState.DestinationVerificationFailed;
        return false;
    }

    private static bool ContradictsJournal(SyncPlan plan, SyncAction action, ActionState saved,
        EndpointIdentity endpoint, EndpointOperationStatus status)
    {
        if (saved == ActionState.Skipped)
            return true;
        if (status != EndpointOperationStatus.Succeeded)
            return saved == ActionState.Finalized;
        // A successful source can legitimately be followed by a failed destination.
        // Only a successful receiver contradicts a recorded transfer failure.
        var receiver = ManagedEndpointRoles.ForSide(TwoWayOperations.SourceFor(plan, action).Opposite());
        return endpoint == receiver && saved != ActionState.Finalized;
    }

    private bool MatchesCopyRow(JobHandle job, EndpointOperationId operation, EndpointIdentity endpoint,
        SyncAction action, EndpointWorkResultItem row)
    {
        var side = TwoWayOperations.SourceFor(job.Plan, action);
        var source = endpoint == ManagedEndpointRoles.ForSide(side);
        var target = _endpointPaths.Resolve(endpoint,
            TwoWayOperations.TargetPath(TwoWayOperations.RootFor(job.Plan, side.Opposite()), action.RelativePath));
        if (operation != CopyOperation(job, side, source) || row.RelativePath != action.RelativePath.Value ||
            !string.Equals(target, row.DestinationPath, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private async Task<EndpointWorkItemState?> TryReadItemStateAsync(
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _artifacts.TryReadItemStateAsync(path, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new EndpointWorkStillRunningException($"Endpoint item evidence is unavailable at {path}. {ex.Message}", ex);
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
        {
            details["destinationOperationId"] = evidence.OperationId.Value;
            details["verifiedSourceHash"] = details["expectedHash"];
            VerifiedCopyRootDetails.AddTo(details, evidence.ResultItem?.VerifiedCopyRoots ?? evidence.ItemState?.VerifiedCopyRoots);
        }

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
        EndpointWorkResult Result)
    {
        public IReadOnlyDictionary<string, EndpointWorkResultItem> Rows { get; } =
            (Result.Items ?? []).ToDictionary(row => row.ActionId, StringComparer.Ordinal);
    }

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
        DateTimeOffset? PerformedAt,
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
                item.PerformedAt,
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
                state.PerformedAt,
                null,
                state);
    }
}

// Reports whether durable endpoint evidence advanced or settled the observed job state.
public sealed record ReconciliationOutcome(int SynthesizedEventCount, bool Resumed = false, string? DisputedEvidence = null);
