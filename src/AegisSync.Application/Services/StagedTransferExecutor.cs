namespace AegisSync.Application;

// Phase 5 executor. Runs a whole plan through the master/endpoint staged-transfer protocol.
//
// Per-action state machine emitted to the event log:
//   Approved → CopyingToStaging → CopiedToStaging → DestinationVerifying → Finalized
//                                                                         → DestinationVerificationFailed
//                                                                         → Failed
// Source drift or missing source short-circuits to Skipped; planned-checksum mismatch fails.
public sealed class StagedTransferExecutor : IStagedPlanExecutor
{
    private readonly IFileSystem _fs;
    private readonly MasterStagingService _stagingService;
    private readonly IEndpointResultReader _resultReader;
    private readonly IClock _clock;
    private readonly StagedTransferExecutorOptions _options;
    private readonly IJobPauseController? _pauseController;
    private readonly IEndpointClaimEventLog? _endpointClaimLog;

    public StagedTransferExecutor(
        IFileSystem fs,
        MasterStagingService stagingService,
        IEndpointResultReader resultReader,
        IClock clock,
        StagedTransferExecutorOptions? options = null,
        IJobPauseController? pauseController = null,
        IEndpointClaimEventLog? endpointClaimLog = null)
    {
        _fs = fs;
        _stagingService = stagingService;
        _resultReader = resultReader;
        _clock = clock;
        _options = options ?? new StagedTransferExecutorOptions();
        _pauseController = pauseController;
        _endpointClaimLog = endpointClaimLog;
    }

    public async Task ExecuteAsync(
        JobHandle job,
        string endpointJobsFolder,
        CancellationToken cancellationToken = default)
    {
        foreach (var action in job.Plan.Actions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Phase 8 (ADR-016): honor soft pause/cancel between actions.
            if (_pauseController is not null)
            {
                if (_pauseController.IsCancelRequested(job.RunId))
                    throw new OperationCanceledException("Cancelled via control channel.");
                await _pauseController.WaitWhilePausedAsync(job.RunId, cancellationToken);
                if (_pauseController.IsCancelRequested(job.RunId))
                    throw new OperationCanceledException("Cancelled via control channel.");
            }

            // Track the last state emitted so an outer-catch failure event records
            // an accurate FromState (L1).
            var last = ActionState.Approved;

            try
            {
                await ExecuteSingleAsync(job, action, endpointJobsFolder, s => last = s, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // SR-FILE-005: contained per-action error.
                await EmitAsync(job, action, last, ActionState.Failed,
                    "Unhandled error",
                    new Dictionary<string, string> { ["error"] = ex.Message },
                    cancellationToken);
            }
        }
    }

    private async Task ExecuteSingleAsync(
        JobHandle job, SyncAction action, string endpointJobs,
        Action<ActionState> recordState, CancellationToken ct)
    {
        switch (action.Type)
        {
            case SyncActionType.CopyNew:
            case SyncActionType.CopyOverwrite:
                if (action.Approval == PlanActionApproval.Ignore)
                {
                    await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.Skipped,
                        "Skipped by user during plan review.",
                        new() { ["approval"] = action.Approval.ToString() }, recordState, ct);
                    return;
                }
                await ExecuteCopyAsync(job, action, endpointJobs, recordState, ct);
                break;

            case SyncActionType.Verify:
                if (action.Approval == PlanActionApproval.Ignore)
                {
                    await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.Skipped,
                        "Skipped by user during plan review.",
                        new() { ["approval"] = action.Approval.ToString() }, recordState, ct);
                    return;
                }
                await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.Failed,
                    "Verify actions are not supported in staged mode yet.", null, recordState, ct);
                break;

            case SyncActionType.Report:
                await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.Finalized,
                    "Reported; no action taken.", null, recordState, ct);
                break;
        }
    }

    private async Task ExecuteCopyAsync(
        JobHandle job, SyncAction action, string endpointJobs,
        Action<ActionState> recordState, CancellationToken ct)
    {
        var sourcePath = CombineUnderRoot(job.Plan.LeftRoot, action.RelativePath);
        var finalDestPath = CombineUnderRoot(job.Plan.RightRoot, action.RelativePath);

        var meta = _fs.TryGetMetadata(sourcePath);
        if (meta is null)
        {
            await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.Skipped,
                "Source missing at execution time.",
                new() { ["sourcePath"] = sourcePath }, recordState, ct);
            return;
        }
        if (HasDrifted(action, meta))
        {
            await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.Skipped,
                "Source drifted from plan (size or mtime changed).",
                new() { ["sourcePath"] = sourcePath }, recordState, ct);
            return;
        }

        await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.CopyingToStaging,
            "Streaming source to destination-volume staging.", null, recordState, ct);

        StageOutcome stage;
        try
        {
            var progress = new LatestCopyProgress();
            var stageTask = _stagingService.StageFileAsync(
                sourcePath: sourcePath,
                finalDestinationPath: finalDestPath,
                endpointJobsFolder: endpointJobs,
                relativePath: action.RelativePath,            // M2: preserve subpath
                runId: job.RunId,
                actionId: action.ActionId,
                finalizationMode: action.Type == SyncActionType.CopyOverwrite
                    ? FinalizationMode.Overwrite
                    : FinalizationMode.CreateNew,
                expectedDestinationSizeBytes: action.ExpectedDestinationSizeBytes,
                expectedDestinationLastModifiedUtc: action.ExpectedDestinationLastModifiedUtc,
                expectedSourceChecksum: action.ExpectedChecksum,
                expectedSourceChecksumAlgorithm: action.ExpectedChecksumAlgorithm,
                cancellationToken: ct,
                copyProgress: progress);
            stage = await AwaitStageWithProgressAsync(job, action, stageTask, progress, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PlannedSourceChecksumMismatchException ex)
        {
            await EmitAndTrackAsync(job, action, ActionState.CopyingToStaging, ActionState.Failed,
                "Source checksum no longer matches the approved plan.",
                new()
                {
                    ["expectedHash"] = ex.ExpectedChecksum,
                    ["actualHash"] = ex.ActualChecksum ?? "",
                    ["expectedHashAlgorithm"] = ex.ExpectedAlgorithm,
                    ["actualHashAlgorithm"] = ex.ActualAlgorithm ?? ""
                },
                recordState, ct);
            return;
        }
        catch (Exception ex)
        {
            await EmitAndTrackAsync(job, action, ActionState.CopyingToStaging, ActionState.Failed,
                $"Staging failed: {ex.Message}",
                new() { ["error"] = ex.Message }, recordState, ct);
            return;
        }

        await EmitAndTrackAsync(job, action, ActionState.CopyingToStaging, ActionState.CopiedToStaging,
            $"Staged {stage.Marker.ExpectedSizeBytes} bytes; hash={stage.Marker.ExpectedChecksum}.",
            new()
            {
                ["stagingPath"] = stage.StagedPayloadPath,
                ["stagingHash"] = stage.Marker.ExpectedChecksum,
                ["bytes"] = stage.Marker.ExpectedSizeBytes.ToString()
            },
            recordState, ct);

        if (_options.AfterStageAsync is not null)
            await _options.AfterStageAsync(stage, ct);

        await EmitAndTrackAsync(job, action, ActionState.CopiedToStaging, ActionState.DestinationVerifying,
            "Awaiting endpoint result.",
            new() { ["markerPath"] = stage.MarkerPath }, recordState, ct);

        var pollOutcome = await PollForResultAsync(endpointJobs, job, action, ct);

        switch (pollOutcome.Kind)
        {
            case PollResultKind.Succeeded:
                await EmitAndTrackAsync(job, action,
                    ActionState.DestinationVerifying, ActionState.Finalized,
                    "Endpoint finalized.",
                    new()
                    {
                        ["actualHash"] = pollOutcome.Result?.ActualChecksum ?? "",
                        ["expectedHash"] = pollOutcome.Result?.ExpectedChecksum ?? ""
                    }, recordState, ct);
                break;

            case PollResultKind.HashMismatch:
                {
                    var fp = EndpointJobLayout.FailedPayloadPath(endpointJobs, job.RunId, action.ActionId);
                    await EmitAndTrackAsync(job, action,
                        ActionState.DestinationVerifying, ActionState.DestinationVerificationFailed,
                        $"Endpoint hash mismatch: expected {pollOutcome.Failure?.ExpectedChecksum}, got {pollOutcome.Failure?.ActualChecksum}.",
                        new()
                        {
                            ["failedPayloadPath"] = fp,
                            ["actualHash"] = pollOutcome.Failure?.ActualChecksum ?? "",
                            ["expectedHash"] = pollOutcome.Failure?.ExpectedChecksum ?? ""
                        }, recordState, ct);
                    break;
                }

            case PollResultKind.Rejected:
                await EmitAndTrackAsync(job, action,
                    ActionState.DestinationVerifying, ActionState.Failed,
                    "Endpoint rejected by policy.",
                    new() { ["message"] = pollOutcome.Failure?.Message ?? "" }, recordState, ct);
                break;

            case PollResultKind.OtherFailure:
                await EmitAndTrackAsync(job, action,
                    ActionState.DestinationVerifying, ActionState.Failed,
                    $"Endpoint failure: {pollOutcome.Failure?.FailureStage}.",
                    new()
                    {
                        ["failureStage"] = pollOutcome.Failure?.FailureStage ?? "",
                        ["message"] = pollOutcome.Failure?.Message ?? ""
                    }, recordState, ct);
                break;

            case PollResultKind.Timeout:
                await EmitAndTrackAsync(job, action,
                    ActionState.DestinationVerifying, ActionState.Failed,
                    "Timed out waiting for endpoint result.", null, recordState, ct);
                break;
        }
    }

    private enum PollResultKind { Succeeded, HashMismatch, Rejected, OtherFailure, Timeout }

    private sealed record PollResult(
        PollResultKind Kind,
        EndpointResult? Result,
        EndpointFailure? Failure);

    private async Task<PollResult> PollForResultAsync(
        string endpointJobs, JobHandle job, SyncAction action, CancellationToken ct)
    {
        var runId = job.RunId;
        var actionId = action.ActionId;
        var completedPath = EndpointJobLayout.CompletedResultPath(endpointJobs, runId, actionId);
        var failurePath = EndpointJobLayout.FailedFailurePath(endpointJobs, runId, actionId);
        var deadline = _clock.UtcNow + _options.PerActionTimeout;
        long lastReportedVerifyBytes = 0;

        while (_clock.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            lastReportedVerifyBytes = await MirrorEndpointVerificationProgressAsync(
                endpointJobs, job, action, lastReportedVerifyBytes, ct);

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
                        "EndpointPolicyRejected" => new PollResult(PollResultKind.Rejected, null, failure),
                        "EndpointHashMismatch" => new PollResult(PollResultKind.HashMismatch, null, failure),
                        _ => new PollResult(PollResultKind.OtherFailure, null, failure)
                    };
                }
            }

            await Task.Delay(_options.PollInterval, ct);
        }

        return new PollResult(PollResultKind.Timeout, null, null);
    }

    private async Task<long> MirrorEndpointVerificationProgressAsync(
        string endpointJobs,
        JobHandle job,
        SyncAction action,
        long lastReportedBytes,
        CancellationToken ct)
    {
        if (_endpointClaimLog is null)
            return lastReportedBytes;

        var latest = await TryReadLatestEndpointHashProgressAsync(endpointJobs, job.RunId, action.ActionId, ct);
        if (latest is null || latest.BytesHashed <= lastReportedBytes)
            return lastReportedBytes;

        await EmitVerificationProgressAsync(job, action, latest, ct);
        return latest.BytesHashed;
    }

    private async Task<HashProgress?> TryReadLatestEndpointHashProgressAsync(
        string endpointJobs,
        string runId,
        string actionId,
        CancellationToken ct)
    {
        if (_endpointClaimLog is null)
            return null;

        HashProgress? latest = null;
        foreach (var logPath in EndpointClaimLogCandidatePaths(endpointJobs, runId, actionId))
        {
            if (!_endpointClaimLog.Exists(logPath))
                continue;

            await foreach (var ev in _endpointClaimLog.ReadAllAsync(logPath, ct))
            {
                if (ev.Kind != EndpointEventKind.HashingProgress ||
                    !string.Equals(ev.RunId, runId, StringComparison.Ordinal) ||
                    !string.Equals(ev.ActionId, actionId, StringComparison.Ordinal))
                {
                    continue;
                }

                var sample = ReadHashProgressSample(ev);
                if (sample is not null &&
                    (latest is null || sample.BytesHashed > latest.BytesHashed))
                {
                    latest = sample;
                }
            }
        }

        return latest;
    }

    private static IEnumerable<string> EndpointClaimLogCandidatePaths(
        string endpointJobs,
        string runId,
        string actionId)
    {
        var fileName = EndpointJobLayout.ClaimEventLogFileName(runId, actionId);
        yield return Path.Combine(EndpointJobLayout.Working(endpointJobs), fileName);
        yield return Path.Combine(EndpointJobLayout.Completed(endpointJobs, runId, actionId), fileName);
        yield return Path.Combine(EndpointJobLayout.Failed(endpointJobs, runId, actionId), fileName);
    }

    private static HashProgress? ReadHashProgressSample(EndpointClaimEvent ev)
    {
        if (ev.Details is null ||
            !ev.Details.TryGetValue("bytesHashed", out var rawBytes) ||
            !long.TryParse(
                rawBytes,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var bytesHashed) ||
            bytesHashed <= 0)
        {
            return null;
        }

        long? totalBytes = null;
        if (ev.Details.TryGetValue("totalBytes", out var rawTotal) &&
            long.TryParse(
                rawTotal,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsedTotal) &&
            parsedTotal > 0)
        {
            totalBytes = parsedTotal;
        }

        return new HashProgress(bytesHashed, totalBytes);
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

    private async Task EmitAndTrackAsync(
        JobHandle job, SyncAction action,
        ActionState from, ActionState to,
        string? message, Dictionary<string, string>? details,
        Action<ActionState> recordState, CancellationToken ct)
    {
        recordState(to);
        await EmitAsync(job, action, from, to, message, details, ct);
    }

    private async Task EmitAsync(
        JobHandle job, SyncAction action,
        ActionState from, ActionState to,
        string? message, IReadOnlyDictionary<string, string>? details,
        CancellationToken ct)
    {
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = action.ActionId,
            Timestamp = _clock.UtcNow,
            FromState = from,
            ToState = to,
            Message = message,
            Details = details
        }, ct);
    }

    private async Task<StageOutcome> AwaitStageWithProgressAsync(
        JobHandle job,
        SyncAction action,
        Task<StageOutcome> stageTask,
        LatestCopyProgress progress,
        CancellationToken ct)
    {
        while (true)
        {
            var delay = _options.CopyProgressSampleInterval <= TimeSpan.Zero
                ? TimeSpan.FromMilliseconds(1)
                : _options.CopyProgressSampleInterval;
            var completed = await Task.WhenAny(stageTask, Task.Delay(delay, ct));
            if (completed == stageTask)
                return await stageTask;

            ct.ThrowIfCancellationRequested();
            if (progress.TryGetChanged(out var sample))
                await EmitCopyProgressAsync(job, action, sample, ct);
        }
    }

    private async Task EmitCopyProgressAsync(
        JobHandle job,
        SyncAction action,
        CopyProgress sample,
        CancellationToken ct)
    {
        if (sample.BytesCopied <= 0)
            return;

        var totalBytes = sample.TotalBytes ?? action.ExpectedSizeBytes ?? sample.BytesCopied;
        await EmitAsync(
            job,
            action,
            ActionState.CopyingToStaging,
            ActionState.CopyingToStaging,
            $"Copy progress: {FormatBytes(sample.BytesCopied)} of {FormatBytes(totalBytes)} staged.",
            new Dictionary<string, string>
            {
                ["bytesCopied"] = sample.BytesCopied.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["totalBytes"] = totalBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)
            },
            ct);
    }

    private async Task EmitVerificationProgressAsync(
        JobHandle job,
        SyncAction action,
        HashProgress sample,
        CancellationToken ct)
    {
        if (sample.BytesHashed <= 0)
            return;

        var totalBytes = sample.TotalBytes ?? action.ExpectedSizeBytes ?? sample.BytesHashed;
        await EmitAsync(
            job,
            action,
            ActionState.DestinationVerifying,
            ActionState.DestinationVerifying,
            $"Verification progress: {FormatBytes(sample.BytesHashed)} of {FormatBytes(totalBytes)} checked.",
            new Dictionary<string, string>
            {
                ["verifyBytes"] = sample.BytesHashed.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["verifyTotalBytes"] = totalBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)
            },
            ct);
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes:N0} {units[unit]}"
            : $"{value:N1} {units[unit]}";
    }

    private sealed class LatestCopyProgress : IProgress<CopyProgress>
    {
        private readonly object _gate = new();
        private CopyProgress? _latest;
        private long _lastReportedBytes;

        public void Report(CopyProgress value)
        {
            lock (_gate)
            {
                _latest = value;
            }
        }

        public bool TryGetChanged(out CopyProgress sample)
        {
            lock (_gate)
            {
                if (_latest is { } latest && latest.BytesCopied > _lastReportedBytes)
                {
                    _lastReportedBytes = latest.BytesCopied;
                    sample = latest;
                    return true;
                }
            }

            sample = new CopyProgress(0, null);
            return false;
        }
    }
}
