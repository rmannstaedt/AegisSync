namespace AegisSync.Application;

public sealed class EndpointCoordinatedStagedExecutor : IEndpointPreconditionedStagedPlanExecutor
{
    private readonly IEndpointExecutionWorkClient _endpointClient;
    private readonly IClock _clock;
    private readonly EndpointCoordinatedStagedExecutorOptions _options;
    private readonly IStagedExecutionScheduler _executionScheduler;
    private readonly IJobPauseController? _jobControl;

    public EndpointCoordinatedStagedExecutor(
        IEndpointExecutionWorkClient endpointClient,
        IClock clock,
        EndpointCoordinatedStagedExecutorOptions? options = null,
        IJobPauseController? pauseController = null,
        IStagedExecutionScheduler? executionScheduler = null)
    {
        _endpointClient = endpointClient;
        _clock = clock;
        _options = options ?? new EndpointCoordinatedStagedExecutorOptions();
        _jobControl = pauseController;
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
        RequireRunnable(job.RunId);
        var copyActions = job.Plan.Actions.Where(IsRunnableCopyAction).ToArray();
        if (copyActions.Length > 0)
            await ExecuteCopyBatchWithFailureBoundaryAsync(job, copyActions, dispatchPreconditions, cancellationToken);

        var nonBatchActions = job.Plan.Actions
            .Where(action => !IsRunnableCopyAction(action))
            .ToArray();
        if (nonBatchActions.Length == 0)
            return;

        await _executionScheduler.ExecuteAsync(
            job,
            nonBatchActions,
            (action, ct) => ExecuteActionWithFailureBoundaryAsync(job, action, dispatchPreconditions, ct),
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
        CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteCopyBatchAsync(job, actions, dispatchPreconditions, cancellationToken);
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
        CancellationToken cancellationToken)
    {
        dispatchPreconditions.Validate();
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

        var sourceOperationId = EndpointCopyBatchOperations.SourceFor(job.RunId);
        var destinationOperationId = EndpointCopyBatchOperations.DestinationFor(job.RunId);
        var batchItems = actions.Select(action =>
        {
            var finalDestinationPath = CombineUnderRoot(job.Plan.RightRoot, action.RelativePath);
            var stagedPayloadPath = Path.Combine(
                DestinationVolumeStagingPaths.ResolveStagingRoot(finalDestinationPath, _options.DestinationStagingRoot),
                "incoming",
                StagedPayloadName.Generate(job.RunId, action.ActionId, action.RelativePath));
            var finalizationMode = action.Type == SyncActionType.CopyOverwrite
                ? FinalizationMode.Overwrite
                : FinalizationMode.CreateNew;
            var sourceProofPath = _endpointClient.GetSourceProofPath(
                _options.SourceEndpointId,
                sourceOperationId,
                action.ActionId);
            return new CopyBatchItemPlan(
                action,
                finalDestinationPath,
                stagedPayloadPath,
                finalizationMode,
                sourceProofPath);
        }).ToArray();

        var sourceRequest = new EndpointSourceTransferBatchRequest(
            sourceOperationId,
            _options.SourceEndpointId,
            _options.DestinationEndpointId,
            job.RunId,
            batchItems.Select(item =>
                new EndpointSourceTransferItem(
                    item.Action.ActionId,
                    item.Action.RelativePath,
                    EndpointSide.Left,
                    EndpointSide.Right,
                    CombineUnderRoot(job.Plan.LeftRoot, item.Action.RelativePath),
                    item.StagedPayloadPath,
                    item.FinalDestinationPath,
                    item.FinalizationMode,
                    new EndpointSourcePlanProof(
                        item.Action.ExpectedSizeBytes!.Value,
                        item.Action.ExpectedLastModifiedUtc!.Value,
                        item.Action.ExpectedChecksum,
                        item.Action.ExpectedChecksumAlgorithm))).ToArray(),
            dispatchPreconditions);

        var destinationItems = batchItems.Select(item =>
            new EndpointDestinationVerifyFinalizeItem(
                item.Action.ActionId,
                item.Action.RelativePath,
                EndpointSide.Left,
                EndpointSide.Right,
                item.StagedPayloadPath,
                item.FinalDestinationPath,
                item.Action.ExpectedSizeBytes!.Value,
                item.Action.ExpectedChecksum,
                item.Action.ExpectedChecksumAlgorithm ?? "SHA-256",
                item.FinalizationMode,
                item.Action.ExpectedDestinationSizeBytes,
                item.Action.ExpectedDestinationLastModifiedUtc,
                item.Action.ExpectedLastModifiedUtc!.Value,
                item.SourceProofPath)).ToArray();
        var destinationRequest = new EndpointDestinationVerifyFinalizeBatchRequest(
            destinationOperationId,
            _options.SourceEndpointId,
            _options.DestinationEndpointId,
            job.RunId,
            destinationItems);

        RequireRunnable(job.RunId);
        await _endpointClient.DeliverCopyBatchAsync(job.JobFolder, sourceRequest, destinationRequest, cancellationToken);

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
                    new Dictionary<string, string> { ["destinationEndpointId"] = _options.DestinationEndpointId.Value },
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
                "Endpoint-coordinated copy finalized.",
                new Dictionary<string, string>
                {
                    ["actualHash"] = result.ActualChecksum ?? "",
                    ["expectedHash"] = result.ExpectedChecksum ?? item.ExpectedChecksum ?? "",
                    ["destinationOperationId"] = destinationOperationId.Value
                },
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
        EndpointExecutionDispatchPreconditions dispatchPreconditions,
        CancellationToken cancellationToken)
    {
        var last = ActionState.Approved;

        try
        {
            await ExecuteSingleAsync(job, action, dispatchPreconditions, s => last = s, cancellationToken);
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

    private async Task ExecuteSingleAsync(
        JobHandle job,
        SyncAction action,
        EndpointExecutionDispatchPreconditions dispatchPreconditions,
        Action<ActionState> recordState,
        CancellationToken cancellationToken)
    {
        if (action.Approval == PlanActionApproval.Ignore)
        {
            await EmitAndTrackAsync(
                job,
                action,
                ActionState.Approved,
                ActionState.Skipped,
                "Skipped by user during plan review.",
                new Dictionary<string, string> { ["approval"] = action.Approval.ToString() },
                recordState,
                cancellationToken);
            return;
        }

        switch (action.Type)
        {
            case SyncActionType.CopyNew:
            case SyncActionType.CopyOverwrite:
                await ExecuteCopyAsync(job, action, dispatchPreconditions, recordState, cancellationToken);
                break;

            case SyncActionType.Verify:
                await EmitAndTrackAsync(
                    job,
                    action,
                    ActionState.Approved,
                    ActionState.Failed,
                    "Verify actions are not supported in endpoint-coordinated staged mode yet.",
                    null,
                    recordState,
                    cancellationToken);
                break;

            case SyncActionType.Report:
                await EmitAndTrackAsync(
                    job,
                    action,
                    ActionState.Approved,
                    ActionState.Finalized,
                    "Reported; no action taken.",
                    null,
                    recordState,
                    cancellationToken);
                break;
        }
    }

    private async Task ExecuteCopyAsync(
        JobHandle job,
        SyncAction action,
        EndpointExecutionDispatchPreconditions dispatchPreconditions,
        Action<ActionState> recordState,
        CancellationToken cancellationToken)
    {
        dispatchPreconditions.Validate();

        var sourcePath = CombineUnderRoot(job.Plan.LeftRoot, action.RelativePath);
        var finalDestinationPath = CombineUnderRoot(job.Plan.RightRoot, action.RelativePath);
        var stagedPayloadPath = Path.Combine(
            DestinationVolumeStagingPaths.ResolveStagingRoot(finalDestinationPath, _options.DestinationStagingRoot),
            "incoming",
            StagedPayloadName.Generate(job.RunId, action.ActionId, action.RelativePath));

        if (action.ExpectedSizeBytes is null || action.ExpectedLastModifiedUtc is null)
        {
            await EmitAndTrackAsync(
                job,
                action,
                ActionState.Approved,
                ActionState.Failed,
                "Source metadata proof is missing from the approved plan.",
                null,
                recordState,
                cancellationToken);
            return;
        }

        var finalizationMode = action.Type == SyncActionType.CopyOverwrite
            ? FinalizationMode.Overwrite
            : FinalizationMode.CreateNew;

        await EmitAndTrackAsync(
            job,
            action,
            ActionState.Approved,
            ActionState.CopyingToStaging,
            "Source endpoint proving and staging payload.",
            new Dictionary<string, string>
            {
                ["sourceEndpointId"] = _options.SourceEndpointId.Value,
                ["destinationEndpointId"] = _options.DestinationEndpointId.Value
            },
            recordState,
            cancellationToken);

        var sourceOperationId = OperationId(job.RunId, action.ActionId, "source");
        var sourceRequest = new EndpointSourcePushRequest(
            sourceOperationId,
            _options.SourceEndpointId,
            _options.DestinationEndpointId,
            job.RunId,
            action.ActionId,
            action.RelativePath,
            EndpointSide.Left,
            EndpointSide.Right,
            sourcePath,
            stagedPayloadPath,
            finalDestinationPath,
            finalizationMode,
            new EndpointSourcePlanProof(
                action.ExpectedSizeBytes.Value,
                action.ExpectedLastModifiedUtc.Value,
                action.ExpectedChecksum,
                action.ExpectedChecksumAlgorithm),
            dispatchPreconditions);

        await _endpointClient.SubmitSourcePushAsync(sourceRequest, cancellationToken);
        EndpointExecutionStatusSnapshot? sourceStatus;
        try
        {
            sourceStatus = await AwaitTerminalStatusAsync(
                sourceOperationId,
                status => EmitSourceProgressAsync(job, action, status, cancellationToken),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await EmitCancellationRequestedAsync(
                job,
                action,
                ActionState.CopyingToStaging,
                sourceOperationId);
            throw;
        }

        if (sourceStatus is null)
        {
            await EmitAndTrackAsync(
                job,
                action,
                ActionState.CopyingToStaging,
                ActionState.Failed,
                "Source endpoint did not return a valid execution status.",
                null,
                recordState,
                cancellationToken);
            return;
        }

        if (sourceStatus.Status == EndpointExecutionStatus.Cancelled)
            throw new OperationCanceledException(sourceStatus.Failure?.Message ?? "Source endpoint execution cancelled.");

        if (sourceStatus.Status != EndpointExecutionStatus.Succeeded)
        {
            await EmitAndTrackAsync(
                job,
                action,
                ActionState.CopyingToStaging,
                ActionState.Failed,
                $"Source endpoint failed: {sourceStatus.Failure?.Message ?? sourceStatus.Status.ToString()}.",
                FailureDetails(sourceStatus),
                recordState,
                cancellationToken);
            return;
        }

        var sourceChecksum = string.IsNullOrWhiteSpace(sourceStatus.ActualChecksum)
            ? action.ExpectedChecksum
            : sourceStatus.ActualChecksum;
        var checksumAlgorithm = sourceStatus.ChecksumAlgorithm ?? action.ExpectedChecksumAlgorithm;
        if (string.IsNullOrWhiteSpace(sourceChecksum) || string.IsNullOrWhiteSpace(checksumAlgorithm))
        {
            await EmitAndTrackAsync(
                job,
                action,
                ActionState.CopyingToStaging,
                ActionState.Failed,
                "Source endpoint returned no checksum proof.",
                FailureDetails(sourceStatus),
                recordState,
                cancellationToken);
            return;
        }

        if (!string.IsNullOrWhiteSpace(action.ExpectedChecksum) &&
            !string.IsNullOrWhiteSpace(sourceStatus.ActualChecksum) &&
            !string.Equals(action.ExpectedChecksum, sourceChecksum, StringComparison.OrdinalIgnoreCase))
        {
            await EmitAndTrackAsync(
                job,
                action,
                ActionState.CopyingToStaging,
                ActionState.Failed,
                "Source endpoint checksum did not match the approved plan.",
                FailureDetails(sourceStatus),
                recordState,
                cancellationToken);
            return;
        }

        await EmitAndTrackAsync(
            job,
            action,
            ActionState.CopyingToStaging,
            ActionState.CopiedToStaging,
            $"Source endpoint staged {sourceStatus.FinalSizeBytes ?? action.ExpectedSizeBytes.Value} bytes; hash={sourceChecksum}.",
            new Dictionary<string, string>
            {
                ["sourceEndpointId"] = _options.SourceEndpointId.Value,
                ["destinationEndpointId"] = _options.DestinationEndpointId.Value,
                ["sourceOperationId"] = sourceOperationId.Value,
                ["stagingPath"] = sourceStatus.StagedPayloadPath ?? stagedPayloadPath,
                ["stagingHash"] = sourceChecksum,
                ["bytes"] = (sourceStatus.FinalSizeBytes ?? action.ExpectedSizeBytes.Value)
                    .ToString(System.Globalization.CultureInfo.InvariantCulture)
            },
            recordState,
            cancellationToken);

        await EmitAndTrackAsync(
            job,
            action,
            ActionState.CopiedToStaging,
            ActionState.DestinationVerifying,
            "Destination endpoint verifying staged payload.",
            new Dictionary<string, string>
            {
                ["destinationEndpointId"] = _options.DestinationEndpointId.Value
            },
            recordState,
            cancellationToken);

        var destinationOperationId = OperationId(job.RunId, action.ActionId, "destination");
        var destinationRequest = new EndpointDestinationVerifyFinalizeRequest(
            destinationOperationId,
            _options.SourceEndpointId,
            _options.DestinationEndpointId,
            job.RunId,
            action.ActionId,
            action.RelativePath,
            EndpointSide.Left,
            EndpointSide.Right,
            sourceStatus.StagedPayloadPath ?? stagedPayloadPath,
            finalDestinationPath,
            sourceStatus.FinalSizeBytes ?? action.ExpectedSizeBytes.Value,
            sourceChecksum,
            checksumAlgorithm,
            finalizationMode,
            action.ExpectedDestinationSizeBytes,
            action.ExpectedDestinationLastModifiedUtc,
            action.ExpectedLastModifiedUtc.Value);

        await _endpointClient.SubmitDestinationVerifyFinalizeAsync(destinationRequest, cancellationToken);
        EndpointExecutionStatusSnapshot? destinationStatus;
        try
        {
            destinationStatus = await AwaitTerminalStatusAsync(
                destinationOperationId,
                status => EmitDestinationProgressAsync(job, action, status, cancellationToken),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await EmitCancellationRequestedAsync(
                job,
                action,
                ActionState.DestinationVerifying,
                destinationOperationId);
            throw;
        }

        if (destinationStatus is null)
        {
            await EmitAndTrackAsync(
                job,
                action,
                ActionState.DestinationVerifying,
                ActionState.Failed,
                "Destination endpoint did not return a valid execution status.",
                null,
                recordState,
                cancellationToken);
            return;
        }

        if (destinationStatus.Status == EndpointExecutionStatus.Cancelled)
            throw new OperationCanceledException(destinationStatus.Failure?.Message ?? "Destination endpoint execution cancelled.");

        if (destinationStatus.Status == EndpointExecutionStatus.DestinationVerificationFailed)
        {
            await EmitAndTrackAsync(
                job,
                action,
                ActionState.DestinationVerifying,
                ActionState.DestinationVerificationFailed,
                $"Destination endpoint verification failed: {destinationStatus.Failure?.Message ?? "checksum mismatch"}.",
                FailureDetails(destinationStatus),
                recordState,
                cancellationToken);
            return;
        }

        if (destinationStatus.Status != EndpointExecutionStatus.Succeeded)
        {
            await EmitAndTrackAsync(
                job,
                action,
                ActionState.DestinationVerifying,
                ActionState.Failed,
                $"Destination endpoint failed: {destinationStatus.Failure?.Message ?? destinationStatus.Status.ToString()}.",
                FailureDetails(destinationStatus),
                recordState,
                cancellationToken);
            return;
        }

        await EmitAndTrackAsync(
            job,
            action,
            ActionState.DestinationVerifying,
            ActionState.Finalizing,
            "Destination endpoint verified payload and finalized locally.",
            FailureDetails(destinationStatus),
            recordState,
            cancellationToken);

        await EmitAndTrackAsync(
            job,
            action,
            ActionState.Finalizing,
            ActionState.Finalized,
            "Endpoint-coordinated copy finalized.",
            new Dictionary<string, string>
            {
                ["actualHash"] = destinationStatus.ActualChecksum ?? "",
                ["expectedHash"] = destinationStatus.ExpectedChecksum ?? sourceChecksum,
                ["destinationOperationId"] = destinationOperationId.Value
            },
            recordState,
            cancellationToken);
    }

    private async Task<EndpointExecutionStatusSnapshot?> AwaitTerminalStatusAsync(
        EndpointOperationId operationId,
        Func<EndpointExecutionStatusSnapshot, Task>? observeProgressAsync,
        CancellationToken cancellationToken,
        string? runId = null)
    {
        var started = TimeProvider.System.GetTimestamp();
        var lastObservedBytes = 0L;
        string? lastObservedItemSignature = null;
        string? lastObservedActionId = null;
        while (TimeProvider.System.GetElapsedTime(started) < _options.PerActionTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (runId is not null)
                RequireRunnable(runId);
            var status = await _endpointClient.GetExecutionStatusAsync(operationId, cancellationToken);
            if (status is not null && EndpointExecutionStatusRules.IsTerminal(status.Status))
            {
                if (observeProgressAsync is not null)
                    await observeProgressAsync(status);

                return status;
            }

            if (status is not null && observeProgressAsync is not null)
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

            if (runId is not null && _options.DeferBatchObservation)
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
                    SourceResultDetails(status.OperationId, item, proofChecksum, finalSize),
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
                        new Dictionary<string, string> { ["destinationEndpointId"] = _options.DestinationEndpointId.Value },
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
                    "Endpoint-coordinated copy finalized.",
                    new Dictionary<string, string>
                    {
                        ["actualHash"] = item.ActualChecksum ?? "",
                        ["expectedHash"] = item.ExpectedChecksum ?? "",
                        ["destinationOperationId"] = status.OperationId.Value
                    },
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

    private Task EmitSourceProgressAsync(
        JobHandle job,
        SyncAction action,
        EndpointExecutionStatusSnapshot status,
        CancellationToken cancellationToken) =>
        EmitAsync(
            job,
            action,
            ActionState.CopyingToStaging,
            ActionState.CopyingToStaging,
            "Source endpoint hashed payload while staging.",
            ProgressDetails(
                status,
                bytesKey: "bytesCopied",
                totalKey: "totalBytes",
                operationKey: "sourceOperationId"),
            cancellationToken);

    private Task EmitDestinationProgressAsync(
        JobHandle job,
        SyncAction action,
        EndpointExecutionStatusSnapshot status,
        CancellationToken cancellationToken) =>
        EmitAsync(
            job,
            action,
            ActionState.DestinationVerifying,
            ActionState.DestinationVerifying,
            "Destination endpoint hashed staged payload for verification.",
            ProgressDetails(
                status,
                bytesKey: "verifyBytes",
                totalKey: "verifyTotalBytes",
                operationKey: "destinationOperationId"),
            cancellationToken);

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

    private Dictionary<string, string> SourceResultDetails(
        EndpointOperationId sourceOperationId,
        EndpointExecutionItemStatus item,
        string proofChecksum,
        long finalSize) =>
        new()
        {
            ["sourceEndpointId"] = _options.SourceEndpointId.Value,
            ["destinationEndpointId"] = _options.DestinationEndpointId.Value,
            ["sourceOperationId"] = sourceOperationId.Value,
            ["stagingPath"] = item.StagedPayloadPath ?? "",
            ["stagingHash"] = proofChecksum,
            ["bytes"] = finalSize.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

    private Task EmitCancellationRequestedAsync(
        JobHandle job,
        SyncAction action,
        ActionState currentState,
        EndpointOperationId operationId) =>
        EmitAsync(
            job,
            action,
            currentState,
            currentState,
            "Cancellation requested; endpoint cancellation requested.",
            new Dictionary<string, string>
            {
                ["endpointOperationId"] = operationId.Value,
                ["cancellation"] = "requested"
            },
            CancellationToken.None);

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

    private static EndpointOperationId OperationId(string runId, string actionId, string suffix) =>
        EndpointOperationId.Parse($"{runId}-{actionId}-{suffix}");

    private static string CombineUnderRoot(string root, RelativeFilePath relative)
    {
        var native = relative.Value.Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(root, native);
    }

    private static bool IsRunnableCopyAction(SyncAction action) =>
        action is
        {
            Type: SyncActionType.CopyNew or SyncActionType.CopyOverwrite,
            Approval: not PlanActionApproval.Ignore
        };

    private sealed record CopyBatchItemPlan(
        SyncAction Action,
        string FinalDestinationPath,
        string StagedPayloadPath,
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
