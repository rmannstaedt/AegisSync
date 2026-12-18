namespace AegisSync.Application;

// Translates approved work into role-specific endpoint batches and records observed action outcomes.
public sealed partial class EndpointCoordinatedStagedExecutor : IEndpointPreconditionedStagedPlanExecutor
{
    private readonly IEndpointExecutionWorkClient _endpointClient;
    private readonly IClock _clock;
    private readonly EndpointCoordinatedStagedExecutorOptions _options;
    private readonly IStagedExecutionScheduler _executionScheduler;
    private readonly IJobPauseController? _jobControl;
    private readonly IFileSystem? _fileSystem;
    private readonly TwoWayRunVerification? _twoWay;

    public EndpointCoordinatedStagedExecutor(
        IEndpointExecutionWorkClient endpointClient,
        IClock clock,
        EndpointCoordinatedStagedExecutorOptions? options = null,
        IJobPauseController? pauseController = null,
        IStagedExecutionScheduler? executionScheduler = null,
        IFileSystem? fileSystem = null,
        TwoWayRunVerification? twoWay = null)
    {
        _endpointClient = endpointClient;
        _clock = clock;
        _options = options ?? new EndpointCoordinatedStagedExecutorOptions();
        _jobControl = pauseController;
        _fileSystem = fileSystem;
        _twoWay = twoWay;
        _executionScheduler = executionScheduler ?? new SequentialStagedExecutionScheduler(pauseController);
    }

    public Task ExecuteAsync(
        JobHandle job,
        string endpointJobsFolder,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            job,
            endpointJobsFolder,
            new EndpointExecutionDispatchPreconditions(
                DestinationSpaceProofSatisfied: false,
                PlanSafetyProofSatisfied: false),
            cancellationToken);

    public bool NeedsCopyBatchDelivery(string runId) => _endpointClient.NeedsCopyBatchDelivery(runId);

    public async Task ExecuteAsync(
        JobHandle job,
        string endpointJobsFolder,
        EndpointExecutionDispatchPreconditions dispatchPreconditions,
        CancellationToken cancellationToken = default)
    {
        if (PlanExecutionAdmission.CheckManagedBinding(job.Plan) is { } invalidBinding)
            throw new InvalidOperationException(invalidBinding.Message);
        if (!string.Equals(job.Plan.EndpointPathRevision, _options.PathNamespaces.Revision, StringComparison.Ordinal))
            throw new InvalidOperationException("Endpoint path mappings changed after the plan was reviewed.");
        dispatchPreconditions = dispatchPreconditions with
        {
            Publication = new EndpointPublicationGuard(job.Metadata, _clock, _jobControl)
        };
        if (job.Plan.SyncMode == SyncMode.TwoWay)
        {
            await ExecuteTwoWayAsync(job, dispatchPreconditions, cancellationToken);
            return;
        }
        if (job.Metadata.ExecutionDispatchProof is { } proof && proof.SourceSide != job.Plan.SourceSide)
            throw new InvalidOperationException("Endpoint dispatch direction does not match the reviewed plan.");

        var copyActions = job.Plan.Actions.Where(PlanExecutionAdmission.IsApprovedCopy).ToArray();
        var mirrorActions = job.Plan.Actions.Where(MirrorActions.IsApproved).ToArray();
        if ((copyActions.Length > 0 || mirrorActions.Length > 0) && _fileSystem is not null &&
            job.Metadata.ExecutionDispatchProof?.PathReservation is { } roots &&
            (!string.Equals(_fileSystem.ResolveStorageLocation(job.Plan.SourceRoot).CanonicalPath, roots.SourceRoot,
                StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(_fileSystem.ResolveStorageLocation(job.Plan.DestinationRoot).CanonicalPath, roots.DestinationRoot,
                StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("A reserved root changed before endpoint dispatch.");

        dispatchPreconditions.Publication.RequireOpen();
        if (copyActions.Length > 0)
            await ExecuteCopyBatchWithFailureBoundaryAsync(job, copyActions, dispatchPreconditions, cancellationToken);

        if (mirrorActions.Length > 0)
            await ExecuteMirrorBatchAsync(job, mirrorActions, dispatchPreconditions, cancellationToken);

        var nonBatchActions = job.Plan.Actions
            .Where(action => !PlanExecutionAdmission.IsApprovedCopy(action) && !MirrorActions.IsApproved(action))
            .ToArray();
        if (nonBatchActions.Length == 0)
            return;

        await _executionScheduler.ExecuteAsync(
            job,
            nonBatchActions,
            (action, ct) => ExecuteActionWithFailureBoundaryAsync(job, action, ct),
            cancellationToken);
    }

    private void RequireRunnable(string runId)
    {
        if (_jobControl?.CurrentIntent(runId) is { } intent &&
            (intent.Mode != JobControlMode.Resume || !intent.Acknowledged))
            throw new EndpointWorkStillRunningException(intent.Phase ?? "Operator control is pending.");
    }

    private async Task ExecuteCopyBatchWithFailureBoundaryAsync(
        JobHandle job,
        IReadOnlyList<SyncAction> actions,
        EndpointExecutionDispatchPreconditions dispatchPreconditions,
        CancellationToken cancellationToken,
        TwoWaySnapshot? snapshot = null)
    {
        try
        {
            await ExecuteCopyBatchAsync(job, actions, dispatchPreconditions, cancellationToken, snapshot);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (EndpointWorkStillRunningException)
        {
            throw;
        }
        catch (Exception ex)
        {
            foreach (var action in actions)
            {
                await EmitAsync(
                    job,
                    action,
                    ActionState.Approved,
                    ActionState.Failed,
                    ex.Message,
                    new Dictionary<string, string> { ["error"] = ex.Message },
                    cancellationToken);
            }
        }
    }

    private async Task ExecuteCopyBatchAsync(
        JobHandle job,
        IReadOnlyList<SyncAction> actions,
        EndpointExecutionDispatchPreconditions dispatchPreconditions,
        CancellationToken cancellationToken,
        TwoWaySnapshot? snapshot)
    {
        dispatchPreconditions.Validate();
        if (_fileSystem is not null &&
            PlanExecutionAdmission.CheckPhysicalWritePaths(_fileSystem, [job.Plan], _options.StagingRoots,
                endpointExecution: true) is { } writeConflict)
            throw new InvalidOperationException(writeConflict.Message);
        var actionsById = actions.ToDictionary(action => action.ActionId, StringComparer.Ordinal);

        foreach (var action in actions)
        {
            if (action.ExpectedSizeBytes is null || action.ExpectedLastModifiedUtc is null)
            {
                await EmitAsync(
                    job,
                    action,
                    ActionState.Approved,
                    ActionState.Failed,
                    "Source metadata proof is missing from the approved plan.",
                    null,
                    cancellationToken);
                return;
            }
        }

        var sourceSide = TwoWayOperations.SourceFor(job.Plan, actions[0]);
        var destinationSide = sourceSide.Opposite();
        var sourceOperationId = snapshot is null ? EndpointCopyBatchOperations.SourceFor(job.RunId)
            : TwoWayOperations.Copy(job.RunId, sourceSide, onSource: true);
        var destinationOperationId = snapshot is null ? EndpointCopyBatchOperations.DestinationFor(job.RunId)
            : TwoWayOperations.Copy(job.RunId, sourceSide, onSource: false);
        var sourceRoot = TwoWayOperations.RootFor(job.Plan, sourceSide);
        var destinationRoot = TwoWayOperations.RootFor(job.Plan, destinationSide);
        var sourceEndpoint = ManagedEndpointRoles.ForSide(sourceSide);
        var destinationEndpoint = ManagedEndpointRoles.ForSide(destinationSide);
        var paths = _options.PathNamespaces;
        var savedPair = job.Plan.JobDefinitionId is not null && job.Plan.ReviewedFolderPairId is not null;
        var stagingOverride = _options.StagingRoots.GetConfiguredRoot(destinationEndpoint.Value);
        var stagingRoots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var batchItems = actions.Select(action =>
        {
            var finalDestinationPath = CombineUnderRoot(destinationRoot, action.RelativePath);
            var directory = Path.GetDirectoryName(finalDestinationPath) ?? finalDestinationPath;
            if (!stagingRoots.TryGetValue(directory, out var stagingRoot))
            {
                stagingRoot = DestinationVolumeStagingPaths.ResolveStagingRoot(
                    finalDestinationPath, stagingOverride, _fileSystem);
                stagingRoots.Add(directory, stagingRoot);
            }
            var stagedPayloadPath = Path.Combine(
                stagingRoot,
                "incoming",
                StagedPayloadName.Generate(job.RunId, action.ActionId, action.RelativePath));
            var finalizationMode = action.Type == SyncActionType.CopyOverwrite
                ? FinalizationMode.Overwrite
                : FinalizationMode.CreateNew;
            var sourceProofPath = _endpointClient.GetSourceProofPath(
                sourceEndpoint,
                sourceOperationId,
                action.ActionId);
            return new CopyBatchItemPlan(
                action,
                new EndpointTransferPathView(paths.Resolve(sourceEndpoint, stagedPayloadPath),
                    paths.Resolve(sourceEndpoint, finalDestinationPath)),
                new EndpointTransferPathView(paths.Resolve(destinationEndpoint, stagedPayloadPath),
                    paths.Resolve(destinationEndpoint, finalDestinationPath)),
                finalizationMode,
                paths.Resolve(destinationEndpoint, sourceProofPath));
        }).ToArray();

        var sourceRequest = new EndpointSourceTransferBatchRequest(
            sourceOperationId,
            sourceEndpoint,
            destinationEndpoint,
            job.RunId,
            batchItems.Select(item =>
                new EndpointSourceTransferItem(
                    item.Action.ActionId,
                    item.Action.RelativePath,
                    sourceSide,
                    destinationSide,
                     paths.Resolve(sourceEndpoint, CombineUnderRoot(sourceRoot, item.Action.RelativePath)),
                     item.SourceView.StagedPayloadPath,
                     item.SourceView.DestinationPath,
                    item.FinalizationMode,
                    new EndpointSourcePlanProof(
                        item.Action.ExpectedSizeBytes!.Value,
                        item.Action.ExpectedLastModifiedUtc!.Value,
                        item.Action.ExpectedChecksum,
                        item.Action.ExpectedChecksumAlgorithm))).ToArray(),
            dispatchPreconditions)
        {
            SourceRoot = snapshot is not null || savedPair ? paths.Resolve(sourceEndpoint, sourceRoot) : null,
            ExpectedSyncRoot = snapshot is null ? null : RootObservation(snapshot, sourceSide)
        };

        var destinationItems = batchItems.Select(item =>
            new EndpointDestinationVerifyFinalizeItem(
                item.Action.ActionId,
                item.Action.RelativePath,
                sourceSide,
                destinationSide,
                 item.DestinationView.StagedPayloadPath,
                 item.DestinationView.DestinationPath,
                item.Action.ExpectedSizeBytes!.Value,
                item.Action.ExpectedChecksum,
                item.Action.ExpectedChecksumAlgorithm ?? "SHA-256",
                item.FinalizationMode,
                item.Action.ExpectedDestinationSizeBytes,
                item.Action.ExpectedDestinationLastModifiedUtc,
                item.Action.ExpectedLastModifiedUtc!.Value,
                 item.SourceProofPath,
                 item.SourceView == item.DestinationView ? null : item.SourceView,
                 snapshot is null ? null : item.Action.ExpectedDestinationChecksum,
                 MatchDestinationByMetadata: snapshot?.Metadata.ComparisonRules == ReviewComparisonRules.ModeSpecific &&
                     job.Plan.CompareMode == CompareMode.Fast && item.FinalizationMode == FinalizationMode.Overwrite &&
                     item.Action.ExpectedDestinationChecksum is null)).ToArray();
        var destinationRequest = new EndpointDestinationVerifyFinalizeBatchRequest(
            destinationOperationId,
            sourceEndpoint,
            destinationEndpoint,
            job.RunId,
            destinationItems)
        {
            DestinationRoot = snapshot is not null || savedPair ? paths.Resolve(destinationEndpoint, destinationRoot) : null,
            Publication = dispatchPreconditions.Publication,
            ExpectedSyncRoot = snapshot is null ? null : RootObservation(snapshot, destinationSide)
        };

        dispatchPreconditions.Publication!.RequireOpen();
        try
        {
            await _endpointClient.DeliverCopyBatchAsync(job.JobFolder, sourceRequest, destinationRequest, cancellationToken);
            await ObserveCopyBatchAsync(job, actionsById, sourceOperationId, destinationRequest, cancellationToken);
        }
        catch (EndpointDispatchRejectedException) { throw; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (EndpointWorkStillRunningException) { throw; }
        catch (Exception ex)
        {
            // Either endpoint can still write, even if publishing the second request threw.
            throw new EndpointWorkStillRunningException(
                $"Awaiting endpoint evidence for {sourceOperationId.Value} and {destinationOperationId.Value}: {ex.Message}", ex);
        }
    }

    private async Task ObserveCopyBatchAsync(JobHandle job, IReadOnlyDictionary<string, SyncAction> actionsById,
        EndpointOperationId sourceOperationId, EndpointDestinationVerifyFinalizeBatchRequest destination,
        CancellationToken cancellationToken)
    {
        var destinationOperationId = destination.OperationId;
        var destinationEndpoint = destination.DestinationEndpointId;
        var destinationItems = destination.Items;

        EndpointExecutionStatusSnapshot? sourceStatus;
        var sourceObservedActions = new HashSet<string>(StringComparer.Ordinal);
        var sourceResultEmittedActions = new HashSet<string>(StringComparer.Ordinal);
        sourceStatus = await AwaitTerminalStatusAsync(
            sourceOperationId,
            status => EmitBatchSourceProgressAsync(
                job,
                actionsById,
                sourceObservedActions,
                sourceResultEmittedActions,
                status,
                cancellationToken),
            cancellationToken, job.RunId);

        if (sourceStatus?.Items is not null)
        {
            foreach (var item in sourceStatus.Items)
            {
                if (!actionsById.TryGetValue(item.ActionId, out var action))
                    continue;
                if (item.Status == EndpointExecutionStatus.Succeeded)
                    continue;
                if (!sourceResultEmittedActions.Add(action.ActionId))
                    continue;

                await EmitAsync(
                    job,
                    action,
                    sourceObservedActions.Contains(action.ActionId) ? ActionState.CopyingToStaging : ActionState.Approved,
                    item.Status == EndpointExecutionStatus.DestinationVerificationFailed
                        ? ActionState.DestinationVerificationFailed
                        : ActionState.Failed,
                    $"Source endpoint failed: {item.Failure?.Message ?? item.Status.ToString()}.",
                    FailureDetails(item),
                    cancellationToken);
            }
        }

        if (sourceStatus is null)
            throw new EndpointWorkStillRunningException(
                $"Endpoint source operation '{sourceOperationId.Value}' is still running or not yet observable.");

        var interrupted = job.Metadata.OrchestratorExecutionInterrupted || sourceStatus.RecoveredInterruptedRequest;
        EndpointExecutionStatusSnapshot? destinationStatus;
        var destinationObservedActions = new HashSet<string>(StringComparer.Ordinal);
        var destinationResultEmittedActions = new HashSet<string>(StringComparer.Ordinal);
        destinationStatus = await AwaitTerminalStatusAsync(
            destinationOperationId,
            status => EmitBatchDestinationProgressAsync(
                job,
                actionsById,
                destinationObservedActions,
                destinationResultEmittedActions,
                status,
                interrupted,
                cancellationToken),
            cancellationToken, job.RunId);

        if (destinationStatus is null)
            throw new EndpointWorkStillRunningException(
                $"Endpoint destination operation '{destinationOperationId.Value}' is still running or not yet observable.");

        var destinationByActionId = (destinationStatus.Items ?? []).ToDictionary(item => item.ActionId, StringComparer.Ordinal);
        IReadOnlyDictionary<string, ActionCurrentState>? currentStates = null;
        foreach (var item in destinationItems)
        {
            var action = actionsById[item.ActionId];
            if (!destinationByActionId.TryGetValue(item.ActionId, out var result))
            {
                currentStates ??= (await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken))
                    .ToDictionary(state => state.ActionId, StringComparer.Ordinal);
                var current = currentStates[item.ActionId];
                if (ActionStates.IsTerminal(current.State))
                    continue;

                await EmitAsync(
                    job,
                    action,
                    current.State,
                    ActionState.Failed,
                    destinationStatus.Failure?.Message ?? "Destination endpoint did not return a result for this action.",
                    FailureDetails(destinationStatus),
                    cancellationToken);
                continue;
            }

            if (result.Status == EndpointExecutionStatus.DestinationVerificationFailed)
            {
                if (destinationResultEmittedActions.Add(action.ActionId))
                {
                    await EmitAsync(
                        job,
                        action,
                        destinationObservedActions.Contains(action.ActionId) ? ActionState.DestinationVerifying : ActionState.CopiedToStaging,
                        ActionState.DestinationVerificationFailed,
                        $"Destination endpoint verification failed: {result.Failure?.Message ?? "checksum mismatch"}.",
                        FailureDetails(result),
                        cancellationToken);
                }
                continue;
            }

            if (result.Status != EndpointExecutionStatus.Succeeded)
            {
                if (destinationResultEmittedActions.Add(action.ActionId))
                {
                    await EmitAsync(
                        job,
                        action,
                        destinationObservedActions.Contains(action.ActionId) ? ActionState.DestinationVerifying : ActionState.CopiedToStaging,
                        ActionState.Failed,
                        $"Destination endpoint failed: {result.Failure?.Message ?? result.Status.ToString()}.",
                        FailureDetails(result),
                        cancellationToken);
                }
                continue;
            }

            if (destinationResultEmittedActions.Contains(action.ActionId))
                continue;

            if (destinationObservedActions.Add(action.ActionId))
            {
                await EmitAsync(
                    job,
                    action,
                    ActionState.CopiedToStaging,
                    ActionState.DestinationVerifying,
                    "Destination endpoint verified staged payload.",
                    new Dictionary<string, string> { ["destinationEndpointId"] = destinationEndpoint.Value },
                    cancellationToken);
            }

            await EmitAsync(
                job,
                action,
                ActionState.DestinationVerifying,
                ActionState.Finalizing,
                "Destination endpoint verified payload and finalized locally.",
                FailureDetails(result),
                cancellationToken);

            await EmitAsync(
                job,
                action,
                ActionState.Finalizing,
                ActionState.Finalized,
                EndpointWorkInterruption.CopyCompletionMessage(interrupted || destinationStatus.RecoveredInterruptedRequest,
                    result.Message),
                FinalizedCopyDetails(result, destinationOperationId, item.ExpectedChecksum),
                cancellationToken);
        }
    }

    private async Task FailBatchAsync(
        JobHandle job,
        IReadOnlyList<SyncAction> actions,
        ActionState from,
        string message,
        CancellationToken cancellationToken)
    {
        foreach (var action in actions)
            await EmitAsync(job, action, from, ActionState.Failed, message, null, cancellationToken);
    }

    private async Task ExecuteActionWithFailureBoundaryAsync(
        JobHandle job,
        SyncAction action,
        CancellationToken cancellationToken)
    {
        var last = ActionState.Approved;

        try
        {
            await ExecuteNonBatchActionAsync(job, action, s => last = s, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            await EmitAsync(
                job,
                action,
                last,
                ActionState.Failed,
                ex.Message,
                new Dictionary<string, string> { ["error"] = ex.Message },
                cancellationToken);
        }
    }

    private Task ExecuteNonBatchActionAsync(
        JobHandle job,
        SyncAction action,
        Action<ActionState> recordState,
        CancellationToken cancellationToken)
    {
        if (action.Approval != PlanActionApproval.Ignore)
            throw new InvalidOperationException($"Action type '{action.Type}' cannot be executed outside an endpoint batch.");

        return EmitAndTrackAsync(
            job,
            action,
            ActionState.Approved,
            ActionState.Skipped,
            "Skipped in the reviewed plan.",
            new Dictionary<string, string> { ["approval"] = action.Approval.ToString() },
            recordState,
            cancellationToken);
    }

    private async Task<EndpointExecutionStatusSnapshot?> AwaitTerminalStatusAsync(
        EndpointOperationId operationId,
        Func<EndpointExecutionStatusSnapshot, Task> observeProgressAsync,
        CancellationToken cancellationToken,
        string runId)
    {
        var started = TimeProvider.System.GetTimestamp();
        var lastObservedBytes = 0L;
        string? lastObservedItemSignature = null;
        string? lastObservedActionId = null;
        while (TimeProvider.System.GetElapsedTime(started) < _options.PerActionTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequireRunnable(runId);
            var status = await _endpointClient.GetExecutionStatusAsync(operationId, cancellationToken);
            if (status is not null && (status.OperationId != operationId || status.RunId != runId ||
                status.Status == EndpointExecutionStatus.ObservationUnavailable))
                throw new EndpointWorkStillRunningException(
                    $"Awaiting evidence for {operationId.Value}: {status.Failure?.Message ?? "unexpected endpoint identity"}");
            if (status is not null && EndpointExecutionStatusRules.IsTerminal(status.Status))
            {
                await observeProgressAsync(status);
                return status;
            }

            if (status is not null)
            {
                var actionChanged = !string.IsNullOrWhiteSpace(status.CurrentActionId) &&
                                    !string.Equals(status.CurrentActionId, lastObservedActionId, StringComparison.Ordinal);
                var bytesAdvanced = status.BytesProcessed > 0 &&
                                    (actionChanged || status.BytesProcessed > lastObservedBytes);
                var itemSignature = ItemSignature(status.Items);
                var itemsChanged = itemSignature is not null &&
                                   !string.Equals(itemSignature, lastObservedItemSignature, StringComparison.Ordinal);
                if (bytesAdvanced || itemsChanged)
                {
                    await observeProgressAsync(status);
                    lastObservedActionId = status.CurrentActionId;
                    lastObservedBytes = status.BytesProcessed;
                    lastObservedItemSignature = itemSignature ?? lastObservedItemSignature;
                }
            }

            if (_options.DeferBatchObservation)
                break;
            await Task.Delay(_options.PollInterval, cancellationToken);
        }

        return null;
    }

    private async Task EmitBatchSourceProgressAsync(
        JobHandle job,
        IReadOnlyDictionary<string, SyncAction> actionsById,
        ISet<string> observedActionIds,
        ISet<string> resultEmittedActionIds,
        EndpointExecutionStatusSnapshot status,
        CancellationToken cancellationToken)
    {
        if (status.Items is not null)
        {
            foreach (var item in status.Items)
            {
                if (!actionsById.TryGetValue(item.ActionId, out var completedAction) ||
                    item.Status != EndpointExecutionStatus.Succeeded ||
                    !resultEmittedActionIds.Add(item.ActionId))
                {
                    continue;
                }

                var proofChecksum = string.IsNullOrWhiteSpace(item.ActualChecksum)
                    ? completedAction.ExpectedChecksum
                    : item.ActualChecksum;
                var proofChecksumAlgorithm = string.IsNullOrWhiteSpace(item.ChecksumAlgorithm)
                    ? completedAction.ExpectedChecksumAlgorithm
                    : item.ChecksumAlgorithm;
                if (string.IsNullOrWhiteSpace(proofChecksum) ||
                    string.IsNullOrWhiteSpace(proofChecksumAlgorithm) ||
                    (!string.IsNullOrWhiteSpace(completedAction.ExpectedChecksum) &&
                     !string.IsNullOrWhiteSpace(item.ActualChecksum) &&
                     !string.Equals(completedAction.ExpectedChecksum, item.ActualChecksum, StringComparison.OrdinalIgnoreCase)))
                {
                    resultEmittedActionIds.Remove(item.ActionId);
                    continue;
                }

                var finalSize = item.FinalSizeBytes ?? completedAction.ExpectedSizeBytes!.Value;
                await EmitAsync(
                    job,
                    completedAction,
                    observedActionIds.Contains(completedAction.ActionId) ? ActionState.CopyingToStaging : ActionState.Approved,
                    ActionState.CopiedToStaging,
                    $"Source endpoint staged {finalSize} bytes; hash={proofChecksum}.",
                    SourceResultDetails(status, item, proofChecksum, finalSize),
                    cancellationToken);
            }
        }

        var action = CurrentAction(actionsById, status);
        if (action is null)
            return;
        if (resultEmittedActionIds.Contains(action.ActionId))
            return;

        var from = observedActionIds.Add(action.ActionId)
            ? ActionState.Approved
            : ActionState.CopyingToStaging;
        await EmitAsync(
            job,
            action,
            from,
            ActionState.CopyingToStaging,
            "Source endpoint proving and staging payload.",
            ProgressDetails(
                status,
                bytesKey: "bytesCopied",
                totalKey: "totalBytes",
                operationKey: "sourceOperationId"),
            cancellationToken);
    }

    private static string? ItemSignature(IReadOnlyList<EndpointExecutionItemStatus>? items) =>
        items is { Count: > 0 }
            ? string.Join("|", items.Select(item => $"{item.ActionId}:{item.Status}:{item.UpdatedAt:O}"))
            : null;

    private async Task EmitBatchDestinationProgressAsync(
        JobHandle job,
        IReadOnlyDictionary<string, SyncAction> actionsById,
        ISet<string> observedActionIds,
        ISet<string> resultEmittedActionIds,
        EndpointExecutionStatusSnapshot status,
        bool interrupted,
        CancellationToken cancellationToken)
    {
        if (status.Items is not null)
        {
            foreach (var item in status.Items)
            {
                if (!actionsById.TryGetValue(item.ActionId, out var completedAction) ||
                    item.Status != EndpointExecutionStatus.Succeeded ||
                    !resultEmittedActionIds.Add(item.ActionId))
                {
                    continue;
                }

                if (observedActionIds.Add(completedAction.ActionId))
                {
                    await EmitAsync(
                        job,
                        completedAction,
                        ActionState.CopiedToStaging,
                        ActionState.DestinationVerifying,
                        "Destination endpoint verified staged payload.",
                        new Dictionary<string, string> { ["destinationEndpointId"] = status.DestinationEndpointId.Value },
                        cancellationToken);
                }

                await EmitAsync(
                    job,
                    completedAction,
                    ActionState.DestinationVerifying,
                    ActionState.Finalizing,
                    "Destination endpoint verified payload and finalized locally.",
                    FailureDetails(item),
                    cancellationToken);

                await EmitAsync(
                    job,
                    completedAction,
                    ActionState.Finalizing,
                    ActionState.Finalized,
                    EndpointWorkInterruption.CopyCompletionMessage(interrupted || status.RecoveredInterruptedRequest,
                        item.Message),
                    FinalizedCopyDetails(item, status.OperationId),
                    cancellationToken);
            }
        }

        var action = CurrentAction(actionsById, status);
        if (action is null)
            return;
        if (resultEmittedActionIds.Contains(action.ActionId))
            return;

        var from = observedActionIds.Add(action.ActionId)
            ? ActionState.CopiedToStaging
            : ActionState.DestinationVerifying;
        await EmitAsync(
            job,
            action,
            from,
            ActionState.DestinationVerifying,
            "Destination endpoint verifying staged payload.",
            ProgressDetails(
                status,
                bytesKey: "verifyBytes",
                totalKey: "verifyTotalBytes",
                operationKey: "destinationOperationId"),
            cancellationToken);
    }

    private static SyncAction? CurrentAction(
        IReadOnlyDictionary<string, SyncAction> actionsById,
        EndpointExecutionStatusSnapshot status)
    {
        if (!string.IsNullOrWhiteSpace(status.CurrentActionId) &&
            actionsById.TryGetValue(status.CurrentActionId, out var action))
        {
            return action;
        }

        if (status.CurrentRelativePath is not { } currentPath)
            return null;

        return actionsById.Values.FirstOrDefault(action =>
            string.Equals(action.RelativePath.Value, currentPath.Value, StringComparison.OrdinalIgnoreCase));
    }

    private static Dictionary<string, string> ProgressDetails(
        EndpointExecutionStatusSnapshot status,
        string bytesKey,
        string totalKey,
        string operationKey)
    {
        var details = new Dictionary<string, string>
        {
            [operationKey] = status.OperationId.Value,
            [bytesKey] = status.BytesProcessed.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

        if (status.TotalBytesExpected is { } totalBytes && totalBytes > 0)
            details[totalKey] = totalBytes.ToString(System.Globalization.CultureInfo.InvariantCulture);

        return details;
    }

    private static Dictionary<string, string> FinalizedCopyDetails(
        EndpointExecutionItemStatus item, EndpointOperationId operation, string? approvedChecksum = null)
    {
        var details = new Dictionary<string, string>
        {
            ["actualHash"] = item.ActualChecksum ?? "",
            ["expectedHash"] = item.ExpectedChecksum ?? approvedChecksum ?? "",
            ["destinationOperationId"] = operation.Value
        };
        VerifiedCopyRootDetails.AddTo(details, item.VerifiedCopyRoots);
        return details;
    }

    private static Dictionary<string, string> SourceResultDetails(
        EndpointExecutionStatusSnapshot status,
        EndpointExecutionItemStatus item,
        string proofChecksum,
        long finalSize) =>
        new()
        {
            ["sourceEndpointId"] = status.SourceEndpointId.Value,
            ["destinationEndpointId"] = status.DestinationEndpointId.Value,
            ["sourceOperationId"] = status.OperationId.Value,
            ["stagingPath"] = item.StagedPayloadPath ?? "",
            ["stagingHash"] = proofChecksum,
            ["bytes"] = finalSize.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

    private async Task EmitAndTrackAsync(
        JobHandle job,
        SyncAction action,
        ActionState from,
        ActionState to,
        string? message,
        Dictionary<string, string>? details,
        Action<ActionState> recordState,
        CancellationToken cancellationToken)
    {
        recordState(to);
        await EmitAsync(job, action, from, to, message, details, cancellationToken);
    }

    private async Task EmitAsync(
        JobHandle job,
        SyncAction action,
        ActionState from,
        ActionState to,
        string? message,
        IReadOnlyDictionary<string, string>? details,
        CancellationToken cancellationToken)
    {
        if (action.TwoWayReview?.SourceSide is { } side)
        {
            var roles = details is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(details, StringComparer.Ordinal);
            roles["sourceEndpointId"] = ManagedEndpointRoles.ForSide(side).Value;
            roles["destinationEndpointId"] = ManagedEndpointRoles.ForSide(side.Opposite()).Value;
            details = roles;
        }
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = action.ActionId,
            Timestamp = _clock.UtcNow,
            FromState = from,
            ToState = to,
            Message = message,
            Details = details
        }, cancellationToken);
    }

    private static string CombineUnderRoot(string root, RelativeFilePath relative)
    {
        var native = relative.Value.Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(root, native);
    }


    // Keeps the approved row, both endpoint path views, and source proof address together during dispatch.
    private sealed record CopyBatchItemPlan(
        SyncAction Action,
        EndpointTransferPathView SourceView,
        EndpointTransferPathView DestinationView,
        FinalizationMode FinalizationMode,
        string SourceProofPath);

    private static Dictionary<string, string> FailureDetails(EndpointExecutionItemStatus status)
    {
        var details = new Dictionary<string, string>
        {
            ["status"] = status.Status.ToString()
        };

        if (status.Failure is not null)
        {
            details["failureKind"] = status.Failure.Kind.ToString();
            details["message"] = status.Failure.Message;
        }

        if (!string.IsNullOrWhiteSpace(status.ExpectedChecksum))
            details["expectedHash"] = status.ExpectedChecksum;
        if (!string.IsNullOrWhiteSpace(status.ActualChecksum))
            details["actualHash"] = status.ActualChecksum;
        if (!string.IsNullOrWhiteSpace(status.StagedPayloadPath))
            details["stagingPath"] = status.StagedPayloadPath;
        if (!string.IsNullOrWhiteSpace(status.FailedPayloadPath))
            details["failedPayloadPath"] = status.FailedPayloadPath;

        return details;
    }

    private static Dictionary<string, string> FailureDetails(EndpointExecutionStatusSnapshot status)
    {
        var details = new Dictionary<string, string>
        {
            ["status"] = status.Status.ToString()
        };

        if (status.Failure is not null)
        {
            details["failureKind"] = status.Failure.Kind.ToString();
            details["message"] = status.Failure.Message;
        }

        if (!string.IsNullOrWhiteSpace(status.ExpectedChecksum))
            details["expectedHash"] = status.ExpectedChecksum;
        if (!string.IsNullOrWhiteSpace(status.ActualChecksum))
            details["actualHash"] = status.ActualChecksum;
        if (!string.IsNullOrWhiteSpace(status.StagedPayloadPath))
            details["stagingPath"] = status.StagedPayloadPath;

        return details;
    }
}
