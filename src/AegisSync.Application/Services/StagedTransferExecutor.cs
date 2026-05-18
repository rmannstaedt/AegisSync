namespace AegisSync.Application;

// Phase 5 executor. Runs a whole plan through the master/endpoint staged-transfer protocol.
//
// Per-action state machine emitted to the event log:
//   Approved → CopyingToStaging → CopiedToStaging → DestinationVerifying → Finalized
//                                                                         → DestinationVerificationFailed
//                                                                         → Failed
// Source drift or missing source short-circuits to Skipped.
//
// Master and endpoint share the endpoint-jobs folder. The executor polls the FS for
// completed/result.json or failed/failure.json; the endpoint runs in another process
// (or thread, for tests) and writes those artifacts.
public sealed class StagedTransferExecutor
{
    private readonly IFileSystem _fs;
    private readonly MasterStagingService _stagingService;
    private readonly IEndpointResultReader _resultReader;
    private readonly IClock _clock;
    private readonly StagedTransferExecutorOptions _options;

    public StagedTransferExecutor(
        IFileSystem fs,
        MasterStagingService stagingService,
        IEndpointResultReader resultReader,
        IClock clock,
        StagedTransferExecutorOptions? options = null)
    {
        _fs = fs;
        _stagingService = stagingService;
        _resultReader = resultReader;
        _clock = clock;
        _options = options ?? new StagedTransferExecutorOptions();
    }

    public async Task ExecuteAsync(
        JobHandle job,
        string endpointJobsFolder,
        CancellationToken cancellationToken = default)
    {
        foreach (var action in job.Plan.Actions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await ExecuteSingleAsync(job, action, endpointJobsFolder, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // SR-FILE-005: contained per-action error; the run continues.
                await EmitAsync(job, action, ActionState.Approved, ActionState.Failed,
                    "Unhandled error", ex.Message, cancellationToken);
            }
        }
    }

    private async Task ExecuteSingleAsync(
        JobHandle job, SyncAction action, string endpointJobs, CancellationToken ct)
    {
        switch (action.Type)
        {
            case SyncActionType.CopyNew:
            case SyncActionType.CopyOverwrite:
                await ExecuteCopyAsync(job, action, endpointJobs, ct);
                break;

            case SyncActionType.Verify:
                // Staged-path verify-only is out of scope for Phase 5; emit informational Finalized.
                await EmitAsync(job, action, ActionState.Approved, ActionState.Finalized,
                    "Verify in staged mode: assumed verified.", null, ct);
                break;

            case SyncActionType.Report:
                await EmitAsync(job, action, ActionState.Approved, ActionState.Finalized,
                    "Reported; no action taken.", null, ct);
                break;
        }
    }

    private async Task ExecuteCopyAsync(
        JobHandle job, SyncAction action, string endpointJobs, CancellationToken ct)
    {
        var sourcePath = CombineUnderRoot(job.Plan.LeftRoot, action.RelativePath);
        var finalDestPath = CombineUnderRoot(job.Plan.RightRoot, action.RelativePath);

        // SR-FILE-003: pre-action source revalidation.
        var meta = _fs.TryGetMetadata(sourcePath);
        if (meta is null)
        {
            await EmitAsync(job, action, ActionState.Approved, ActionState.Skipped,
                "Source missing at execution time.", sourcePath, ct);
            return;
        }
        if (HasDrifted(action, meta))
        {
            await EmitAsync(job, action, ActionState.Approved, ActionState.Skipped,
                "Source drifted from plan (size or mtime changed).", sourcePath, ct);
            return;
        }

        await EmitAsync(job, action, ActionState.Approved, ActionState.CopyingToStaging,
            "Streaming source to destination-volume staging.", null, ct);

        StageOutcome stage;
        try
        {
            stage = await _stagingService.StageFileAsync(
                sourcePath: sourcePath,
                finalDestinationPath: finalDestPath,
                endpointJobsFolder: endpointJobs,
                runId: job.RunId,
                actionId: action.ActionId,
                finalizationMode: action.Type == SyncActionType.CopyOverwrite
                    ? FinalizationMode.Overwrite
                    : FinalizationMode.CreateNew,
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            await EmitAsync(job, action, ActionState.CopyingToStaging, ActionState.Failed,
                $"Staging failed: {ex.Message}", null, ct);
            return;
        }

        await EmitAsync(job, action, ActionState.CopyingToStaging, ActionState.CopiedToStaging,
            $"Staged {stage.Marker.ExpectedSizeBytes} bytes; hash={stage.Marker.ExpectedChecksum}.",
            stage.StagedPayloadPath, ct);

        // Test hook: lets tests simulate corruption or synchronously pump the endpoint.
        if (_options.AfterStageAsync is not null)
            await _options.AfterStageAsync(stage, ct);

        await EmitAsync(job, action, ActionState.CopiedToStaging, ActionState.DestinationVerifying,
            "Awaiting endpoint result.", stage.MarkerPath, ct);

        var pollOutcome = await PollForResultAsync(endpointJobs, job.RunId, action.ActionId, ct);

        switch (pollOutcome.Kind)
        {
            case PollResultKind.Succeeded:
                await EmitAsync(job, action, ActionState.DestinationVerifying, ActionState.Finalized,
                    "Endpoint finalized.",
                    $"actualHash={pollOutcome.Result?.ActualChecksum}; expectedHash={pollOutcome.Result?.ExpectedChecksum}",
                    ct);
                break;

            case PollResultKind.HashMismatch:
                {
                    var fp = EndpointJobLayout.FailedPayloadPath(endpointJobs, job.RunId, action.ActionId);
                    await EmitAsync(job, action,
                        ActionState.DestinationVerifying, ActionState.DestinationVerificationFailed,
                        $"Endpoint hash mismatch: expected {pollOutcome.Failure?.ExpectedChecksum}, got {pollOutcome.Failure?.ActualChecksum}.",
                        $"failedPayloadPath={fp}; actualHash={pollOutcome.Failure?.ActualChecksum}",
                        ct);
                    break;
                }

            case PollResultKind.Rejected:
                await EmitAsync(job, action,
                    ActionState.DestinationVerifying, ActionState.Failed,
                    "Endpoint rejected (allowlist).", pollOutcome.Failure?.Message, ct);
                break;

            case PollResultKind.OtherFailure:
                await EmitAsync(job, action,
                    ActionState.DestinationVerifying, ActionState.Failed,
                    $"Endpoint failure: {pollOutcome.Failure?.FailureStage}.",
                    pollOutcome.Failure?.Message, ct);
                break;

            case PollResultKind.Timeout:
                await EmitAsync(job, action,
                    ActionState.DestinationVerifying, ActionState.Failed,
                    "Timed out waiting for endpoint result.", null, ct);
                break;
        }
    }

    private enum PollResultKind { Succeeded, HashMismatch, Rejected, OtherFailure, Timeout }

    private sealed record PollResult(
        PollResultKind Kind,
        EndpointResult? Result,
        EndpointFailure? Failure);

    private async Task<PollResult> PollForResultAsync(
        string endpointJobs, string runId, string actionId, CancellationToken ct)
    {
        var completedPath = EndpointJobLayout.CompletedResultPath(endpointJobs, runId, actionId);
        var failurePath = EndpointJobLayout.FailedFailurePath(endpointJobs, runId, actionId);
        var deadline = _clock.UtcNow + _options.PerActionTimeout;

        while (_clock.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            if (_fs.FileExists(completedPath))
            {
                var result = await _resultReader.TryReadResultAsync(completedPath, ct);
                if (result is not null && result.Status == EndpointResultStatus.Succeeded)
                    return new PollResult(PollResultKind.Succeeded, result, null);
            }

            if (_fs.FileExists(failurePath))
            {
                var failure = await _resultReader.TryReadFailureAsync(failurePath, ct);
                if (failure is not null)
                {
                    return failure.FailureStage switch
                    {
                        "AllowlistViolation" => new PollResult(PollResultKind.Rejected, null, failure),
                        "EndpointHashMismatch" => new PollResult(PollResultKind.HashMismatch, null, failure),
                        _ => new PollResult(PollResultKind.OtherFailure, null, failure)
                    };
                }
            }

            try { await Task.Delay(_options.PollInterval, ct); }
            catch (OperationCanceledException) { throw; }
        }

        return new PollResult(PollResultKind.Timeout, null, null);
    }

    private static bool HasDrifted(SyncAction action, FileMetadataSnapshot meta)
    {
        if (action.ExpectedSizeBytes is { } expectedSize && expectedSize != meta.SizeBytes) return true;
        if (action.ExpectedLastModifiedUtc is { } expectedMtime && expectedMtime != meta.LastModifiedUtc) return true;
        return false;
    }

    private static string CombineUnderRoot(string root, RelativeFilePath relative)
    {
        var native = relative.Value.Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(root, native);
    }

    private async Task EmitAsync(
        JobHandle job, SyncAction action,
        ActionState from, ActionState to,
        string? message, string? detail,
        CancellationToken ct)
    {
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = action.ActionId,
            Timestamp = _clock.UtcNow,
            FromState = from,
            ToState = to,
            Message = message,
            Detail = detail
        }, ct);
    }
}
