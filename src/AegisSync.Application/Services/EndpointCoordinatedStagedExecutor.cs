namespace AegisSync.Application;

public sealed class EndpointCoordinatedStagedExecutor : IEndpointPreconditionedStagedPlanExecutor
{
    private readonly IEndpointExecutionWorkClient _endpointClient;
    private readonly IClock _clock;
    private readonly EndpointCoordinatedStagedExecutorOptions _options;
    private readonly IStagedExecutionScheduler _executionScheduler;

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

    public async Task ExecuteAsync(
        JobHandle job,
        string endpointJobsFolder,
        EndpointExecutionDispatchPreconditions dispatchPreconditions,
        CancellationToken cancellationToken = default)
    {
        await _executionScheduler.ExecuteAsync(
            job,
            job.Plan.Actions,
            (action, ct) => ExecuteActionWithFailureBoundaryAsync(job, action, dispatchPreconditions, ct),
            cancellationToken);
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

        var sourceChecksum = sourceStatus.ActualChecksum;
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
        CancellationToken cancellationToken)
    {
        try
        {
            var deadline = _clock.UtcNow + _options.PerActionTimeout;
            var lastObservedBytes = 0L;
            while (_clock.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var status = await _endpointClient.GetExecutionStatusAsync(operationId, cancellationToken);
                if (status is not null && EndpointExecutionStatusRules.IsTerminal(status.Status))
                    return status;

                if (status is { BytesProcessed: > 0 } &&
                    status.BytesProcessed > lastObservedBytes &&
                    observeProgressAsync is not null)
                {
                    await observeProgressAsync(status);
                    lastObservedBytes = status.BytesProcessed;
                }

                await Task.Delay(_options.PollInterval, cancellationToken);
            }

            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            try { await _endpointClient.CancelExecutionAsync(operationId, CancellationToken.None); }
            catch { /* cancellation must keep propagating even if the endpoint is already gone */ }
            throw;
        }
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
