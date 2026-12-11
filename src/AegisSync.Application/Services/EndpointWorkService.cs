namespace AegisSync.Application;

public sealed class EndpointWorkService : IEndpointWorkProcessor
{
    private const int BatchProgressResultWindowSize = 256;
    private const int MaxItemAttempts = 3;
    private const int MaxStorageRetryExponent = 5;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, DateTimeOffset>
        _sourceStorageRetryAt = new();

    private readonly IFileSystem _fs;
    private readonly IHashCalculator _hashCalculator;
    private readonly ScanService _scanService;
    private readonly IEndpointWorkArtifactStore _artifacts;
    private readonly IEndpointWorkTrustService _trustService;
    private readonly IClock _clock;
    private readonly EndpointWorkServiceOptions _options;
    private readonly IEndpointVolumeWorkScheduler _volumeScheduler;
    private readonly EndpointFinalization _finalization;
    private readonly EndpointOperationControl _operatorControl;
    private readonly TimeProvider _time;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, EndpointOperationTiming> _timings = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, long> _lastBatchProgress = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<
        EndpointOperationId, (EndpointRequestStamp Stamp, EndpointWorkRequest AuthorizedRequest)> _waitingRequests = new();

    public EndpointWorkService(
        IFileSystem fs,
        IHashCalculator hashCalculator,
        ScanService scanService,
        IEndpointWorkArtifactStore artifacts,
        IEndpointWorkTrustService trustService,
        IClock clock,
        EndpointWorkServiceOptions? options = null,
        IEndpointVolumeWorkScheduler? volumeScheduler = null,
        TimeProvider? timeProvider = null)
    {
        _fs = fs;
        _hashCalculator = hashCalculator;
        _scanService = scanService;
        _artifacts = artifacts;
        _trustService = trustService;
        _clock = clock;
        _options = options ?? new EndpointWorkServiceOptions();
        _volumeScheduler = volumeScheduler ?? InlineEndpointVolumeWorkScheduler.Instance;
        _time = timeProvider ?? TimeProvider.System;
        _finalization = new EndpointFinalization(fs, hashCalculator, artifacts);
        _operatorControl = new EndpointOperationControl(fs, artifacts, trustService);
    }

    public async Task<ProcessOutcome?> ProcessOneAsync(
        string endpointJobsFolder,
        EndpointIdentity endpointId,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken = default)
    {
        var incoming = EndpointJobLayout.Incoming(endpointJobsFolder);
        if (!_fs.DirectoryExists(incoming))
            return null;

        var requestPath = await FindFirstRequestAsync(endpointJobsFolder, incoming, endpointId, cancellationToken);
        if (requestPath is null)
            return null;

        var operationId = OperationIdFromRequestPath(requestPath);
        string workingPath;
        try
        {
            workingPath = ClaimRequest(endpointJobsFolder, requestPath, operationId);
        }
        catch (IOException)
        {
            return null;
        }

        EndpointWorkRequest request;
        var cachedRequest = false;
        EndpointRequestStamp? stamp;
        try
        {
            stamp = _artifacts.GetRequestStamp(workingPath);
            if (stamp is not null && _waitingRequests.TryGetValue(operationId, out var saved) && stamp == saved.Stamp)
            {
                request = saved.AuthorizedRequest;
                cachedRequest = true;
            }
            else
            {
                request = (await _artifacts.ReadRequestAsync(workingPath, cancellationToken)).Validate();
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            await RecordResultAsync(
                endpointJobsFolder,
                operationId,
                endpointId,
                EndpointOperationStatus.Failed,
                ex.Message,
                failed: true,
                failureKind: EndpointFailureKind.InvalidOrUntrustedResponse,
                cancellationToken: cancellationToken);
            MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, operationId, failed: true);
            return new ProcessOutcome(EndpointOperationStatus.Failed, null, operationId.Value, ex.Message);
        }

        if (request.OperationId != operationId || request.EndpointId != endpointId)
        {
            var message = $"Work request '{request.OperationId}' for '{request.EndpointId}' does not match claim '{operationId}' for '{endpointId}'.";
            await RecordResultAsync(
                endpointJobsFolder,
                operationId,
                endpointId,
                EndpointOperationStatus.Rejected,
                message,
                failed: true,
                failureKind: EndpointFailureKind.InvalidOrUntrustedResponse,
                cancellationToken: cancellationToken);
            MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, operationId, failed: true);
            return new ProcessOutcome(EndpointOperationStatus.Rejected, null, operationId.Value, message);
        }

        var trust = cachedRequest ? EndpointWorkTrustValidation.Authorized : _trustService.Validate(request);
        if (!trust.IsAuthorized)
        {
            var message = trust.Message ?? "Endpoint work request is not signed by a trusted orchestrator.";
            await RecordResultAsync(
                endpointJobsFolder,
                request.OperationId,
                endpointId,
                EndpointOperationStatus.Rejected,
                message,
                failed: true,
                failureKind: EndpointFailureKind.InvalidOrUntrustedResponse,
                cancellationToken: cancellationToken);
            MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: true);
            return new ProcessOutcome(EndpointOperationStatus.Rejected, null, request.OperationId.Value, message);
        }

        if (!cachedRequest && stamp is not null && request.OperationKind == EndpointOperationKind.DestinationVerifyFinalizeBatch)
        {
            if (_waitingRequests.Count >= 16)
                _waitingRequests.Clear();
            _waitingRequests[operationId] = (stamp, request);
        }

        using var watchStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var workStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        EndpointWorkRequest? observedStop = null;
        var watch = Task.CompletedTask;
        if (request.OperationKind is not (EndpointOperationKind.SourceTransferBatch or EndpointOperationKind.DestinationVerifyFinalizeBatch))
            await WriteProgressAsync(endpointJobsFolder, request, EndpointOperationStatus.Running,
                sequence: 1, cancellationToken: cancellationToken);

        try
        {
            var existing = await TrySettlePublishedResultAsync(endpointJobsFolder, workingPath, request, cancellationToken);
            if (existing is not null)
                return existing;

            if (request.OperationKind is EndpointOperationKind.SourceTransferBatch or
                EndpointOperationKind.DestinationVerifyFinalizeBatch or EndpointOperationKind.EnumerateAndHash)
            {
                var control = await _operatorControl.ObserveAsync(endpointJobsFolder, request, cancellationToken);
                if (control is not null && EndpointOperationControl.StopsWork(control, request))
                    return await SettleOperatorControlAsync(endpointJobsFolder, workingPath, request, control, cancellationToken);

                watch = _operatorControl.WatchAsync(endpointJobsFolder, request, stopping =>
                {
                    Volatile.Write(ref observedStop, stopping);
                    workStop.Cancel();
                }, watchStop.Token);
            }
            var workToken = workStop.Token;
            return request.OperationKind switch
            {
                EndpointOperationKind.FileStats =>
                    await ProcessFileStatsAsync(endpointJobsFolder, request, workingPath, pathPolicy, cancellationToken),
                EndpointOperationKind.EnumerateAndHash =>
                    await ProcessEnumerateAndHashAsync(endpointJobsFolder, request, workingPath, pathPolicy, workToken),
                EndpointOperationKind.SourceTransfer =>
                    await ProcessSourceTransferAsync(endpointJobsFolder, request, workingPath, pathPolicy, cancellationToken),
                EndpointOperationKind.SourceTransferBatch =>
                    await ProcessSourceTransferBatchAsync(endpointJobsFolder, request, workingPath, pathPolicy, workToken),
                EndpointOperationKind.DestinationVerifyFinalize =>
                    await ProcessDestinationVerifyFinalizeAsync(endpointJobsFolder, request, workingPath, pathPolicy, cancellationToken),
                EndpointOperationKind.DestinationVerifyFinalizeBatch =>
                    await ProcessDestinationVerifyFinalizeBatchAsync(endpointJobsFolder, request, workingPath, pathPolicy, workToken),
                EndpointOperationKind.CancelOperation =>
                    await ProcessCancelAsync(endpointJobsFolder, request, workingPath, cancellationToken),
                _ => await RejectUnsupportedAsync(endpointJobsFolder, request, workingPath, cancellationToken)
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
                                                 Volatile.Read(ref observedStop) is not null)
        {
            return await SettleOperatorControlAsync(endpointJobsFolder, workingPath, request, observedStop!, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (IOException ex) when (request.OperationKind is
            EndpointOperationKind.DestinationVerifyFinalize or EndpointOperationKind.DestinationVerifyFinalizeBatch)
        {
            // A rename or result write may already have committed. Reconcile from durable evidence.
            ReleaseRequestToIncoming(endpointJobsFolder, workingPath, request.OperationId);
            return new ProcessOutcome(EndpointOperationStatus.Running, null, request.OperationId.Value, ex.Message);
        }
        catch (Exception ex)
        {
            await RecordResultAsync(
                endpointJobsFolder,
                request.OperationId,
                request.EndpointId,
                EndpointOperationStatus.Failed,
                ex.Message,
                failed: true,
                failureKind: EndpointFailureKind.EndpointReturnedError,
                cancellationToken: cancellationToken);
            MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: true);
            return new ProcessOutcome(EndpointOperationStatus.Failed, null, request.OperationId.Value, ex.Message);
        }
        finally
        {
            await watchStop.CancelAsync();
            await watch;
        }
    }

    private async Task<ProcessOutcome> SettleOperatorControlAsync(
        string jobsRoot, string workingPath, EndpointWorkRequest request, EndpointWorkRequest control,
        CancellationToken cancellationToken)
    {
        ProcessOutcome outcome;
        if (control.ControlMode == JobControlMode.Cancel &&
            await TrySettlePublishedResultAsync(jobsRoot, workingPath, request, cancellationToken) is { } existing)
            return existing;

        if (control.ControlMode == JobControlMode.Cancel && request.OperationKind == EndpointOperationKind.EnumerateAndHash)
        {
            const string message = "Endpoint preparation cancellation acknowledged.";
            await RecordResultAsync(jobsRoot, request.OperationId, request.EndpointId, EndpointOperationStatus.Cancelled,
                message, failed: false, failureKind: null, cancellationToken);
            MoveRequestToTerminalFolder(jobsRoot, workingPath, request.OperationId, failed: false);
            outcome = new ProcessOutcome(EndpointOperationStatus.Cancelled, request.RunId, request.OperationId.Value, message);
        }
        else if (control.ControlMode == JobControlMode.Cancel)
        {
            var rows = new List<EndpointWorkResultItem>(request.Items!.Count);
            foreach (var item in request.Items)
            {
                var state = await _artifacts.TryReadItemStateAsync(ItemStatePath(jobsRoot, request, item), cancellationToken);
                rows.Add(state is { Status: EndpointWorkItemStatus.Succeeded or EndpointWorkItemStatus.Rejected or EndpointWorkItemStatus.Cancelled } or
                    { Status: EndpointWorkItemStatus.Failed, AttemptCount: >= MaxItemAttempts }
                    ? ItemFromState(item, state)
                    : CancelledItem(item, "Operator cancellation acknowledged before another file was started."));
            }
            outcome = await CompleteBatchAsync(jobsRoot, request, workingPath, rows,
                "Operator cancellation acknowledged.", cancellationToken);
        }
        else
        {
            ReleaseRequestToIncoming(jobsRoot, workingPath, request.OperationId);
            outcome = new ProcessOutcome(EndpointOperationStatus.Running, request.RunId,
                request.OperationId.Value, "Operator pause acknowledged.");
        }

        await RecordResultAsync(jobsRoot, control.OperationId, control.EndpointId, EndpointOperationStatus.Succeeded,
            outcome.Message, failed: false, failureKind: null, cancellationToken);
        return outcome;
    }

    private async Task<ProcessOutcome?> TrySettlePublishedResultAsync(
        string jobsRoot, string workingPath, EndpointWorkRequest request, CancellationToken cancellationToken)
    {
        var path = EndpointJobLayout.CompletedEndpointWorkResultPath(jobsRoot, request.OperationId.Value);
        var failed = false;
        if (!_artifacts.ResultExists(path))
        {
            failed = true;
            path = EndpointJobLayout.FailedEndpointWorkFailurePath(jobsRoot, request.OperationId.Value);
            if (!_artifacts.ResultExists(path))
                return null;
        }

        var result = await _artifacts.ReadResultAsync(path, cancellationToken);
        if (result.OperationId != request.OperationId || result.EndpointId != request.EndpointId)
            throw new InvalidDataException("A previous endpoint result does not belong to this operation.");

        MoveRequestToTerminalFolder(jobsRoot, workingPath, request.OperationId, failed);
        return new ProcessOutcome(result.Status, null, request.OperationId.Value, result.Message ?? result.Status.ToString());
    }

    private async Task<ProcessOutcome> ProcessFileStatsAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        if (!pathPolicy.IsAllowed(request.RootPath!))
        {
            return await RejectAsync(
                endpointJobsFolder,
                request,
                workingPath,
                "Root path is outside endpoint path policy.",
                EndpointFailureKind.PathPolicyRejected,
                cancellationToken);
        }

        return await RunScheduledAsync(
            request,
            request.RootPath!,
            EndpointVolumeWorkLaneKind.MetadataEnumeration,
            async scheduledToken =>
            {
                if (!_fs.DirectoryExists(request.RootPath!))
                {
                    if (!request.AllowMissingAsEmpty)
                    {
                        return await FailAsync(
                            endpointJobsFolder,
                            request,
                            workingPath,
                            "Root path was missing and cannot be treated as empty.",
                            actualChecksum: null,
                            actualSize: null,
                            movePayload: false,
                            scheduledToken);
                    }

                    await RecordResultAsync(
                        endpointJobsFolder,
                        request.OperationId,
                        request.EndpointId,
                        EndpointOperationStatus.Succeeded,
                        "Root path was missing and treated as empty.",
                        failed: false,
                        failureKind: null,
                        cancellationToken: scheduledToken,
                        fileCount: 0,
                        errorCount: 0,
                        totalBytes: 0);
                    MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: false);
                    return new ProcessOutcome(EndpointOperationStatus.Succeeded, null, request.OperationId.Value, "File stats complete.");
                }

                var summary = await _scanService.EstimateWorkAsync(request.RootPath!, scheduledToken);
                await RecordResultAsync(
                    endpointJobsFolder,
                    request.OperationId,
                    request.EndpointId,
                    EndpointOperationStatus.Succeeded,
                    "File stats complete.",
                    failed: false,
                    failureKind: null,
                    cancellationToken: scheduledToken,
                    fileCount: summary.FileCount,
                    errorCount: summary.ErrorCount,
                    totalBytes: summary.TotalBytes);
                MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: false);
                return new ProcessOutcome(EndpointOperationStatus.Succeeded, null, request.OperationId.Value, "File stats complete.");
            },
            cancellationToken);
    }

    private async Task<ProcessOutcome> ProcessEnumerateAndHashAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        if (!pathPolicy.IsAllowed(request.RootPath!))
        {
            return await RejectAsync(
                endpointJobsFolder,
                request,
                workingPath,
                "Root path is outside endpoint path policy.",
                EndpointFailureKind.PathPolicyRejected,
                cancellationToken);
        }

        return await RunScheduledAsync(
            request,
            request.RootPath!,
            PreparationLaneKind(request),
            async scheduledToken =>
            {
                var manifestPath = EndpointJobLayout.CompletedEndpointWorkManifestPath(
                    endpointJobsFolder,
                    request.OperationId.Value);
                ScanSummary summary;
                if (!_fs.DirectoryExists(request.RootPath!))
                {
                    if (!request.AllowMissingAsEmpty)
                    {
                        return await FailAsync(
                            endpointJobsFolder,
                            request,
                            workingPath,
                            "Root path was missing and cannot be treated as empty.",
                            actualChecksum: null,
                            actualSize: null,
                            movePayload: false,
                            scheduledToken);
                    }

                    summary = await _scanService.WriteEmptyManifestAsync(
                        ScanRequestFor(request, manifestPath),
                        scheduledToken);
                }
                else
                {
                    var progress = new ScanToEndpointWorkProgressAdapter(
                        endpointJobsFolder,
                        request,
                        _artifacts,
                        _clock,
                        _time,
                        scheduledToken);
                    summary = await _scanService.ScanAsync(
                        ScanRequestFor(request, manifestPath),
                        scheduledToken,
                        progress);
                    progress.Complete();
                }

                await RecordResultAsync(
                    endpointJobsFolder,
                    request.OperationId,
                    request.EndpointId,
                    EndpointOperationStatus.Succeeded,
                    "Endpoint manifest prepared.",
                    failed: false,
                    failureKind: null,
                    cancellationToken: scheduledToken,
                    manifestPath: manifestPath,
                    fileCount: summary.FileCount,
                    errorCount: summary.ErrorCount,
                    totalBytes: summary.TotalBytes);
                MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: false);
                return new ProcessOutcome(EndpointOperationStatus.Succeeded, null, request.OperationId.Value, "Endpoint manifest prepared.");
            },
            cancellationToken);
    }

    private static ScanRequest ScanRequestFor(EndpointWorkRequest request, string manifestPath) =>
        new(
            RootPath: request.RootPath!,
            OutputPath: manifestPath,
            FolderPairId: request.FolderPairId!,
            RunId: request.OperationId.Value,
            ComputeHash: request.ComputeHash,
            HashRelativePaths: request.HashRelativePaths);

    private Task<ProcessOutcome> RunScheduledAsync(
        EndpointWorkRequest request,
        string localPath,
        EndpointVolumeWorkLaneKind laneKind,
        Func<CancellationToken, Task<ProcessOutcome>> work,
        CancellationToken cancellationToken) =>
        _volumeScheduler.RunAsync(
            new EndpointVolumeWorkItem(request.OperationId, request.OperationKind, localPath, laneKind),
            work,
            cancellationToken);

    private Task<T> RunScheduledItemAsync<T>(
        EndpointWorkRequest request,
        string localPath,
        EndpointVolumeWorkLaneKind laneKind,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken) =>
        _volumeScheduler.RunAsync(
            new EndpointVolumeWorkItem(request.OperationId, request.OperationKind, localPath, laneKind),
            work,
            cancellationToken);

    private static EndpointVolumeWorkLaneKind PreparationLaneKind(EndpointWorkRequest request) =>
        request.ComputeHash || request.HashRelativePaths is { Count: > 0 }
            ? EndpointVolumeWorkLaneKind.ContentHash
            : EndpointVolumeWorkLaneKind.MetadataEnumeration;

    private async Task<ProcessOutcome> ProcessSourceTransferAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        if (!pathPolicy.IsAllowed(request.SourcePath!))
        {
            return await RejectAsync(
                endpointJobsFolder,
                request,
                workingPath,
                "Source path is outside endpoint path policy.",
                EndpointFailureKind.PathPolicyRejected,
                cancellationToken);
        }

        var stagingRoot = DestinationVolumeStagingPaths.ResolveStagingRoot(
            request.DestinationPath!,
            _options.DestinationStagingRoot);
        if (!new PathAllowlist([stagingRoot]).IsAllowed(request.StagedPayloadPath!))
        {
            return await RejectAsync(
                endpointJobsFolder,
                request,
                workingPath,
                $"Staged payload is outside expected staging root '{stagingRoot}'.",
                EndpointFailureKind.PathPolicyRejected,
                cancellationToken);
        }
        if (pathPolicy.RestrictedModeEnabled && !pathPolicy.IsAllowed(request.StagedPayloadPath!))
        {
            return await RejectAsync(
                endpointJobsFolder,
                request,
                workingPath,
                "Staged payload is outside endpoint path policy.",
                EndpointFailureKind.PathPolicyRejected,
                cancellationToken);
        }

        return await RunScheduledAsync(
            request,
            request.SourcePath!,
            EndpointVolumeWorkLaneKind.ContentHash,
            async scheduledToken =>
            {
                var meta = _fs.TryGetMetadata(request.SourcePath!);
                if (meta is null ||
                    meta.SizeBytes != request.ExpectedSizeBytes ||
                    meta.LastModifiedUtc != request.ExpectedLastModifiedUtc)
                {
                    return await FailAsync(
                        endpointJobsFolder,
                        request,
                        workingPath,
                        "Source metadata changed since the approved plan.",
                        actualChecksum: null,
                        actualSize: meta?.SizeBytes,
                        movePayload: false,
                        scheduledToken);
                }

                _fs.EnsureEndpointPayloadDirectory(request.StagedPayloadPath!);
                var shouldHashWhileStaging = string.IsNullOrWhiteSpace(request.ExpectedChecksum);
                var copyProgress = new EndpointByteProgressPublisher<CopyProgress>(
                    snapshot => WriteProgressAsync(
                        endpointJobsFolder,
                        request,
                        EndpointOperationStatus.Running,
                        snapshot.Sequence,
                        scheduledToken,
                        filesDiscovered: 1,
                        filesProcessed: 0,
                        bytesProcessed: snapshot.BytesProcessed,
                        totalBytesExpected: snapshot.TotalBytesExpected,
                        message: shouldHashWhileStaging
                            ? "Source payload hashed while staging."
                            : "Source payload staged using approved preflight hash."));
                var copy = shouldHashWhileStaging
                    ? await _fs.CopyWithHashAsync(
                        request.SourcePath!,
                        request.StagedPayloadPath!,
                        scheduledToken,
                        copyProgress)
                    : await _fs.CopyAsync(
                        request.SourcePath!,
                        request.StagedPayloadPath!,
                        scheduledToken,
                        copyProgress);

                if (copy.Status != FileStatus.Ok ||
                    (shouldHashWhileStaging && string.IsNullOrWhiteSpace(copy.Hash)))
                {
                    TryDelete(request.StagedPayloadPath!);
                    return await FailAsync(
                        endpointJobsFolder,
                        request,
                        workingPath,
                        copy.Status == FileStatus.Ok
                            ? "Source endpoint checksum did not match the approved plan."
                            : "Source file was unstable during endpoint source transfer.",
                        copy.Hash,
                        copy.SizeBytes,
                        movePayload: false,
                        scheduledToken);
                }

                await RecordResultAsync(
                    endpointJobsFolder,
                    request.OperationId,
                    request.EndpointId,
                    EndpointOperationStatus.Succeeded,
                    "Source payload staged.",
                    failed: false,
                    failureKind: null,
                    cancellationToken: scheduledToken,
                    expectedChecksum: request.ExpectedChecksum,
                    actualChecksum: shouldHashWhileStaging ? copy.Hash : null,
                    checksumAlgorithm: request.ExpectedChecksumAlgorithm,
                    finalSizeBytes: copy.SizeBytes);
                MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: false);
                return new ProcessOutcome(EndpointOperationStatus.Succeeded, null, request.OperationId.Value, "Source payload staged.");
            },
            cancellationToken);
    }

    private async Task<ProcessOutcome> ProcessSourceTransferBatchAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        var timing = GetTiming(request);
        timing.BeginPass(seed: null);
        var items = new List<EndpointWorkResultItem>(request.Items!.Count);
        foreach (var item in request.Items!)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await IsAuthorizedCancelRequestedAsync(endpointJobsFolder, request, cancellationToken))
            {
                items.Add(CancelledItem(item, "Endpoint cancellation request was observed before source transfer."));
                AddCancelledItemsForRemaining(request.Items!, items, "Endpoint cancellation request was observed before source transfer.");
                break;
            }

            var result = await ProcessSourceTransferItemWithStateAsync(
                endpointJobsFolder,
                request,
                item,
                items,
                pathPolicy,
                cancellationToken);
            if (result is null)
            {
                const string message = "Source transfer is waiting for storage.";
                await WriteBatchProgressAsync(endpointJobsFolder, request, items, message, cancellationToken);
                ReleaseRequestToIncoming(endpointJobsFolder, workingPath, request.OperationId);
                return new ProcessOutcome(EndpointOperationStatus.Running, request.RunId, request.OperationId.Value, message);
            }
            items.Add(result);
            timing.RecordOutcome(item.ExpectedSizeBytes ?? 0, result.Status == EndpointOperationStatus.Succeeded);
            await WriteBatchProgressAsync(
                endpointJobsFolder,
                request,
                items,
                "Source transfer batch progress.",
                cancellationToken);
        }

        return await CompleteBatchAsync(
            endpointJobsFolder,
            request,
            workingPath,
            items,
            "Source transfer batch complete.",
            cancellationToken);
    }

    private async Task<ProcessOutcome> ProcessDestinationVerifyFinalizeAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        if (!pathPolicy.IsAllowed(request.DestinationPath!))
        {
            return await RejectAsync(
                endpointJobsFolder,
                request,
                workingPath,
                "Destination path is outside endpoint path policy.",
                EndpointFailureKind.PathPolicyRejected,
                cancellationToken);
        }

        var stagingRoot = DestinationVolumeStagingPaths.ResolveStagingRoot(
            request.DestinationPath!,
            _options.DestinationStagingRoot);
        if (!new PathAllowlist([stagingRoot]).IsAllowed(request.StagedPayloadPath!))
        {
            return await RejectAsync(
                endpointJobsFolder,
                request,
                workingPath,
                $"Staged payload is outside expected staging root '{stagingRoot}'.",
                EndpointFailureKind.PathPolicyRejected,
                cancellationToken);
        }
        if (pathPolicy.RestrictedModeEnabled && !pathPolicy.IsAllowed(request.StagedPayloadPath!))
        {
            return await RejectAsync(
                endpointJobsFolder,
                request,
                workingPath,
                "Staged payload is outside endpoint path policy.",
                EndpointFailureKind.PathPolicyRejected,
                cancellationToken);
        }

        return await RunScheduledAsync(
            request,
            request.DestinationPath!,
            EndpointVolumeWorkLaneKind.ContentHash,
            async scheduledToken =>
            {
                var intent = await _finalization.ReadAsync(endpointJobsFolder, request, null, scheduledToken);
                var recovered = await _finalization.RecoverAsync(intent, request, null, 0, scheduledToken);
                if (recovered is not null)
                {
                    if (recovered.Error is { } problem)
                        return await RejectAsync(endpointJobsFolder, request, workingPath, problem,
                            EndpointFailureKind.FinalizationAmbiguous, scheduledToken);

                    return await FinishDestinationRequestAsync(endpointJobsFolder, request, workingPath, scheduledToken);
                }

                var stagedMeta = _fs.TryGetMetadata(request.StagedPayloadPath!);
                var verifiedIdentity = _fs.TryGetFileIdentity(request.StagedPayloadPath!);
                if (stagedMeta is null)
                {
                    return await FailAsync(
                        endpointJobsFolder,
                        request,
                        workingPath,
                        "Staged payload was missing.",
                        actualChecksum: null,
                        actualSize: null,
                        movePayload: false,
                        scheduledToken);
                }

                if (stagedMeta.SizeBytes != request.ExpectedSizeBytes)
                {
                    return await FailAsync(
                        endpointJobsFolder,
                        request,
                        workingPath,
                        "Staged payload size did not match expected size.",
                        actualChecksum: null,
                        actualSize: stagedMeta.SizeBytes,
                        movePayload: true,
                        scheduledToken);
                }

                if (await IsAuthorizedCancelRequestedAsync(endpointJobsFolder, request, scheduledToken))
                {
                    return await CancelOriginalOperationAsync(
                        endpointJobsFolder,
                        request,
                        workingPath,
                        "Endpoint cancellation request was observed before destination finalization.",
                        scheduledToken);
                }

                var hashProgress = new EndpointByteProgressPublisher<HashProgress>(
                    snapshot => WriteProgressAsync(
                        endpointJobsFolder,
                        request,
                        EndpointOperationStatus.Running,
                        snapshot.Sequence,
                        scheduledToken,
                        filesDiscovered: 1,
                        filesProcessed: 0,
                        bytesProcessed: snapshot.BytesProcessed,
                        totalBytesExpected: snapshot.TotalBytesExpected,
                        message: "Destination payload verified locally."));
                var hash = await _hashCalculator.ComputeAsync(
                    request.StagedPayloadPath!,
                    scheduledToken,
                    hashProgress);
                scheduledToken.ThrowIfCancellationRequested();
                if (hash.Status != FileStatus.Ok ||
                    string.IsNullOrWhiteSpace(hash.Hash) ||
                    !string.Equals(hash.Hash, request.ExpectedChecksum, StringComparison.OrdinalIgnoreCase))
                {
                    return await FailAsync(
                        endpointJobsFolder,
                        request,
                        workingPath,
                        hash.Status == FileStatus.Ok
                            ? "Endpoint-local hash did not match expected."
                            : "Staged payload was unstable during endpoint-local hash.",
                        hash.Hash,
                        stagedMeta.SizeBytes,
                        movePayload: true,
                        scheduledToken);
                }

                var precondition = CheckDestinationPrecondition(request);
                if (precondition is not null)
                {
                    return await FailAsync(
                        endpointJobsFolder,
                        request,
                        workingPath,
                        precondition,
                        hash.Hash,
                        stagedMeta.SizeBytes,
                        movePayload: false,
                        scheduledToken);
                }

                _fs.EnsureEndpointPayloadDirectory(request.DestinationPath!);
                scheduledToken.ThrowIfCancellationRequested();
                if (await IsAuthorizedCancelRequestedAsync(endpointJobsFolder, request, scheduledToken))
                {
                    return await CancelOriginalOperationAsync(
                        endpointJobsFolder,
                        request,
                        workingPath,
                        "Endpoint cancellation request was observed before destination finalization.",
                        scheduledToken);
                }

                var commitError = await _finalization.CommitAsync(endpointJobsFolder, request, null, 0,
                    verifiedIdentity, stagedMeta, intent, pathPolicy, scheduledToken);
                if (commitError is not null)
                    return await RejectAsync(endpointJobsFolder, request, workingPath, commitError,
                        EndpointFailureKind.FinalizationAmbiguous, scheduledToken);

                return await FinishDestinationRequestAsync(endpointJobsFolder, request, workingPath, scheduledToken);
            },
            cancellationToken);
    }

    private async Task<ProcessOutcome> FinishDestinationRequestAsync(
        string endpointJobsFolder, EndpointWorkRequest request, string workingPath, CancellationToken cancellationToken)
    {
        const string message = "Destination payload verified and finalized.";
        await RecordResultAsync(endpointJobsFolder, request.OperationId, request.EndpointId,
            EndpointOperationStatus.Succeeded, message, failed: false, failureKind: null, cancellationToken: cancellationToken,
            expectedChecksum: request.ExpectedChecksum, actualChecksum: request.ExpectedChecksum,
            checksumAlgorithm: request.ExpectedChecksumAlgorithm, finalSizeBytes: request.ExpectedSizeBytes);
        MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: false);
        return new ProcessOutcome(EndpointOperationStatus.Succeeded, null, request.OperationId.Value, message);
    }

    private async Task<ProcessOutcome> ProcessDestinationVerifyFinalizeBatchAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        var all = request.Items!;
        var cursorPath = Path.Combine(EndpointJobLayout.Working(endpointJobsFolder),
            request.OperationId.Value + ".destination-cursor.json");
        var cursor = await _artifacts.ReadDestinationCursorAsync(cursorPath, cancellationToken);
        var first = cursor is { NextItem: >= 0 } && cursor.NextItem <= all.Count &&
            cursor.OperationId == request.OperationId.Value && cursor.Signature == request.Authorization?.Signature
            ? cursor.NextItem : 0;
        var timing = GetTiming(request);
        timing.BeginPass(first > 0 ? cursor?.Work : null);
        var newOutcomes = new List<EndpointWorkResultItem>();
        var sourceFailures = new EndpointSourceFailureReader(_artifacts);
        var cancelled = false;
        for (var index = first; index < all.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await IsAuthorizedCancelRequestedAsync(endpointJobsFolder, request, cancellationToken))
            {
                cancelled = true;
                break;
            }

            var item = all[index];
            var result = await ProcessDestinationVerifyFinalizeItemWithStateAsync(
                endpointJobsFolder,
                request,
                item,
                newOutcomes,
                sourceFailures,
                pathPolicy,
                cancellationToken);
            if (result is null)
            {
                if (cursor is null || index != first)
                {
                    await _artifacts.WriteDestinationCursorAsync(
                        new(request.OperationId.Value, request.Authorization?.Signature, index, timing.Tally()),
                        cursorPath, cancellationToken);
                    await WriteProgressAsync(endpointJobsFolder, request, EndpointOperationStatus.Running,
                        index + 1, cancellationToken, filesDiscovered: all.Count, filesProcessed: index,
                        currentActionId: item.ActionId, currentPath: item.RelativePath,
                        items: newOutcomes, message: "Destination batch is waiting for source proof.");
                }
                ReleaseRequestToIncoming(endpointJobsFolder, workingPath, request.OperationId);
                return new ProcessOutcome(EndpointOperationStatus.Running, request.RunId, request.OperationId.Value,
                    "Destination batch is waiting for source proof.");
            }

            newOutcomes.Add(result);
            timing.RecordOutcome(item.ExpectedSizeBytes ?? 0, result.Status == EndpointOperationStatus.Succeeded);
            if (newOutcomes.Count >= BatchProgressResultWindowSize)
                newOutcomes.RemoveRange(0, BatchProgressResultWindowSize / 2);
            await WriteBatchProgressAsync(endpointJobsFolder, request, newOutcomes,
                "Destination verification and finalization batch progress.", cancellationToken, filesProcessed: index + 1);
        }

        var items = new List<EndpointWorkResultItem>(all.Count);
        foreach (var item in all)
        {
            var state = await _artifacts.TryReadItemStateAsync(ItemStatePath(endpointJobsFolder, request, item), cancellationToken);
            if (state is { Status: EndpointWorkItemStatus.Succeeded or EndpointWorkItemStatus.Rejected or EndpointWorkItemStatus.Cancelled } or
                { Status: EndpointWorkItemStatus.Failed, AttemptCount: >= MaxItemAttempts })
            {
                items.Add(ItemFromState(item, state));
            }
            else if (cancelled)
            {
                items.Add(CancelledItem(item, "Endpoint cancellation was observed before destination finalization."));
            }
            else
            {
                await _artifacts.WriteDestinationCursorAsync(
                    new(request.OperationId.Value, request.Authorization?.Signature, 0), cursorPath, cancellationToken);
                ReleaseRequestToIncoming(endpointJobsFolder, workingPath, request.OperationId);
                return new ProcessOutcome(EndpointOperationStatus.Running, request.RunId, request.OperationId.Value,
                    "Destination batch will rebuild its cursor from durable outcomes.");
            }
        }

        return await CompleteBatchAsync(
            endpointJobsFolder,
            request,
            workingPath,
            items,
            "Destination verification and finalization batch complete.",
            cancellationToken);
    }

    private async Task<EndpointWorkResultItem?> ProcessSourceTransferItemWithStateAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        EndpointWorkItem item,
        IReadOnlyList<EndpointWorkResultItem> completedBatchItems,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        var statePath = ItemStatePath(endpointJobsFolder, request, item);
        var proofPath = SourceProofPath(endpointJobsFolder, request, item);
        var state = await _artifacts.TryReadItemStateAsync(statePath, cancellationToken);
        if (state is { Status: EndpointWorkItemStatus.Succeeded })
        {
            var proof = await _artifacts.TryReadSourceProofAsync(proofPath, cancellationToken);
            if (proof is not null && SourceProofMatches(request, item, proof))
                return SucceededItemFromProof(item, proof, "Source payload already staged.") with { AttemptCount = state.AttemptCount };
        }
        else if (state is { Status: EndpointWorkItemStatus.Rejected or EndpointWorkItemStatus.Cancelled } terminalState)
        {
            return ItemFromState(item, terminalState);
        }
        else if (state is { Status: EndpointWorkItemStatus.Failed, AttemptCount: >= MaxItemAttempts } failedState)
        {
            return ItemFromState(item, failedState);
        }

        if (state?.RetryAfterUtc is { } retryAt && retryAt > _clock.UtcNow)
        {
            _sourceStorageRetryAt[request.OperationId] = retryAt;
            return null;
        }

        var attemptCount = state?.AttemptCount ?? 0;
        var storageRetryCount = state?.StorageRetryCount ?? 0;
        while (true)
        {
            await WriteItemStateAsync(
                endpointJobsFolder,
                request,
                item,
                EndpointWorkItemStatus.StagingPayload,
                attemptCount,
                cancellationToken,
                sourceProofPath: proofPath,
                storageRetryCount: storageRetryCount);

            EndpointWorkResultItem result;
            try
            {
                result = await ProcessSourceTransferItemAsync(
                    endpointJobsFolder, request, item, completedBatchItems, pathPolicy, cancellationToken);
            }
            catch (FileStorageUnavailableException ex)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var exponent = Math.Min(storageRetryCount, MaxStorageRetryExponent);
                var nextRetry = _clock.UtcNow.AddSeconds(1 << exponent);
                await WriteItemStateAsync(
                    endpointJobsFolder, request, item, EndpointWorkItemStatus.WaitingForStorage,
                    attemptCount, cancellationToken, sourceProofPath: proofPath,
                    result: FailedItem(item, ex.Message, EndpointFailureKind.EndpointUnavailable, null, null),
                    storageRetryCount: exponent + 1, retryAfterUtc: nextRetry);
                _sourceStorageRetryAt[request.OperationId] = nextRetry;
                return null;
            }

            if (result.Status == EndpointOperationStatus.Succeeded)
            {
                var proof = SourceProofFromResult(request, item, result);
                await _artifacts.WriteSourceProofAsync(proof, proofPath, cancellationToken);
                await WriteItemStateAsync(
                    endpointJobsFolder,
                    request,
                    item,
                    EndpointWorkItemStatus.Succeeded,
                    attemptCount,
                    cancellationToken,
                    sourceProofPath: proofPath,
                    result: result);
                GetTiming(request).CommitMeasurement();
                return result with { AttemptCount = attemptCount };
            }

            if (result.Status == EndpointOperationStatus.Rejected)
            {
                await WriteItemStateAsync(
                    endpointJobsFolder,
                    request,
                    item,
                    EndpointWorkItemStatus.Rejected,
                    attemptCount,
                    cancellationToken,
                    sourceProofPath: proofPath,
                    result: result);
                return result with { AttemptCount = attemptCount };
            }

            if (result.Status == EndpointOperationStatus.Cancelled)
            {
                await WriteItemStateAsync(
                    endpointJobsFolder,
                    request,
                    item,
                    EndpointWorkItemStatus.Cancelled,
                    attemptCount,
                    cancellationToken,
                    sourceProofPath: proofPath,
                    result: result);
                return result with { AttemptCount = attemptCount };
            }

            attemptCount++;
            var exhausted = attemptCount >= MaxItemAttempts;
            await WriteItemStateAsync(
                endpointJobsFolder,
                request,
                item,
                exhausted ? EndpointWorkItemStatus.Failed : EndpointWorkItemStatus.Queued,
                attemptCount,
                cancellationToken,
                sourceProofPath: proofPath,
                result: result);

            if (exhausted)
                return result with { AttemptCount = attemptCount };
        }
    }

    private async Task<EndpointWorkResultItem> ProcessSourceTransferItemAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        EndpointWorkItem item,
        IReadOnlyList<EndpointWorkResultItem> completedBatchItems,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        if (!pathPolicy.IsAllowed(item.SourcePath!))
            return RejectedItem(item, "Source path is outside endpoint path policy.", EndpointFailureKind.PathPolicyRejected);

        var stagingRoot = DestinationVolumeStagingPaths.ResolveStagingRoot(
            item.DestinationPath!,
            _options.DestinationStagingRoot);
        if (!new PathAllowlist([stagingRoot]).IsAllowed(item.StagedPayloadPath!))
        {
            return RejectedItem(
                item,
                $"Staged payload is outside expected staging root '{stagingRoot}'.",
                EndpointFailureKind.PathPolicyRejected);
        }

        if (pathPolicy.RestrictedModeEnabled && !pathPolicy.IsAllowed(item.StagedPayloadPath!))
            return RejectedItem(item, "Staged payload is outside endpoint path policy.", EndpointFailureKind.PathPolicyRejected);

        return await RunScheduledItemAsync(
            request,
            item.SourcePath!,
            EndpointVolumeWorkLaneKind.ContentHash,
            async scheduledToken =>
            {
                var timing = StartTiming(request, item);
                var meta = _fs.TryGetMetadata(item.SourcePath!);
                if (meta is null ||
                    meta.SizeBytes != item.ExpectedSizeBytes ||
                    meta.LastModifiedUtc != item.ExpectedLastModifiedUtc)
                {
                    return FailedItem(
                        item,
                        "Source metadata changed since the approved plan.",
                        EndpointFailureKind.EndpointReturnedError,
                        actualChecksum: null,
                        actualSize: meta?.SizeBytes);
                }

                _fs.EnsureEndpointPayloadDirectory(item.StagedPayloadPath!);
                var shouldHashWhileStaging = string.IsNullOrWhiteSpace(item.ExpectedChecksum);
                var copyProgress = new EndpointByteProgressPublisher<CopyProgress>(
                    snapshot => timing.ReportAsync(() => WriteProgressAsync(
                        endpointJobsFolder,
                        request,
                        EndpointOperationStatus.Running,
                        snapshot.Sequence,
                        scheduledToken,
                        filesDiscovered: request.Items!.Count,
                        filesProcessed: 0,
                        bytesProcessed: snapshot.BytesProcessed,
                        totalBytesExpected: snapshot.TotalBytesExpected,
                        currentActionId: item.ActionId,
                        currentPath: item.RelativePath,
                        items: completedBatchItems,
                        message: shouldHashWhileStaging
                            ? "Source payload hashed while staging."
                            : "Source payload staged using approved preflight hash.",
                        timingAttempt: timing)));
                timing.StartStream();
                var copy = shouldHashWhileStaging
                    ? await _fs.CopyWithHashAsync(
                        item.SourcePath!,
                        item.StagedPayloadPath!,
                        scheduledToken,
                        copyProgress)
                    : await _fs.CopyAsync(
                        item.SourcePath!,
                        item.StagedPayloadPath!,
                        scheduledToken,
                        copyProgress);
                timing.EndStream();

                if (copy.Status != FileStatus.Ok ||
                    (shouldHashWhileStaging && string.IsNullOrWhiteSpace(copy.Hash)))
                {
                    TryDelete(item.StagedPayloadPath!);
                    return FailedItem(
                        item,
                        copy.Status == FileStatus.Ok
                            ? "Source endpoint checksum did not match the approved plan."
                            : "Source file was unstable during endpoint source transfer.",
                        EndpointFailureKind.EndpointReturnedError,
                        copy.Hash,
                        copy.SizeBytes);
                }

                timing.Finish();
                return SucceededItem(
                    item,
                    "Source payload staged.",
                    item.ExpectedChecksum,
                    shouldHashWhileStaging ? copy.Hash : null,
                    item.ExpectedChecksumAlgorithm ?? "SHA-256",
                    copy.SizeBytes);
            },
            cancellationToken);
    }

    private async Task<EndpointWorkResultItem?> ProcessDestinationVerifyFinalizeItemWithStateAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        EndpointWorkItem item,
        IReadOnlyList<EndpointWorkResultItem> completedBatchItems,
        EndpointSourceFailureReader sourceFailures,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        var statePath = ItemStatePath(endpointJobsFolder, request, item);
        var state = await _artifacts.TryReadItemStateAsync(statePath, cancellationToken);
        if (state is { Status: EndpointWorkItemStatus.Succeeded } succeededState)
            return ItemFromState(item, succeededState);
        if (state is { Status: EndpointWorkItemStatus.Rejected or EndpointWorkItemStatus.Cancelled } terminalState)
            return ItemFromState(item, terminalState);
        if (state is { Status: EndpointWorkItemStatus.Failed, AttemptCount: >= MaxItemAttempts } failedState)
            return ItemFromState(item, failedState);

        if (!string.IsNullOrWhiteSpace(item.SourceProofPath))
        {
            var proof = await _artifacts.TryReadSourceProofAsync(item.SourceProofPath!, cancellationToken);
            if (proof is null)
            {
                var sourceFailure = await sourceFailures.ReadAsync(request, item, cancellationToken);
                if (sourceFailure is not null)
                {
                    var failureStatus = sourceFailure.Status switch
                    {
                        EndpointOperationStatus.Cancelled => EndpointWorkItemStatus.Cancelled,
                        EndpointOperationStatus.Rejected => EndpointWorkItemStatus.Rejected,
                        _ => EndpointWorkItemStatus.Failed
                    };
                    await WriteItemStateAsync(endpointJobsFolder, request, item, failureStatus,
                        sourceFailure.AttemptCount ?? 0, cancellationToken, sourceProofPath: item.SourceProofPath,
                        result: sourceFailure);
                    return sourceFailure;
                }

                if (state?.Status != EndpointWorkItemStatus.WaitingForSourceProof)
                    await WriteItemStateAsync(
                    endpointJobsFolder,
                    request,
                    item,
                    EndpointWorkItemStatus.WaitingForSourceProof,
                    state?.AttemptCount ?? 0,
                    cancellationToken,
                    sourceProofPath: item.SourceProofPath);
                return null;
            }

            if (!SourceProofMatches(request, item, proof))
            {
                var rejected = RejectedItem(
                    item,
                    "Source proof did not match destination work item.",
                    EndpointFailureKind.InvalidOrUntrustedResponse);
                await WriteItemStateAsync(
                    endpointJobsFolder,
                    request,
                    item,
                    EndpointWorkItemStatus.Rejected,
                    state?.AttemptCount ?? 0,
                    cancellationToken,
                    sourceProofPath: item.SourceProofPath,
                    result: rejected);
                return rejected;
            }

            item = item with
            {
                ExpectedSizeBytes = proof.FinalSizeBytes,
                ExpectedChecksum = proof.Checksum,
                ExpectedChecksumAlgorithm = proof.ChecksumAlgorithm,
                FinalizationMode = proof.FinalizationMode
            };
        }

        var attemptCount = state?.AttemptCount ?? 0;
        while (true)
        {
            await WriteItemStateAsync(
                endpointJobsFolder,
                request,
                item,
                EndpointWorkItemStatus.DestinationVerifying,
                attemptCount,
                cancellationToken,
                sourceProofPath: item.SourceProofPath);

            var result = await ProcessDestinationVerifyFinalizeItemAsync(
                endpointJobsFolder,
                request,
                item,
                completedBatchItems,
                attemptCount,
                pathPolicy,
                cancellationToken);

            if (result.Status == EndpointOperationStatus.Succeeded)
            {
                await WriteItemStateAsync(
                    endpointJobsFolder,
                    request,
                    item,
                    EndpointWorkItemStatus.Succeeded,
                    attemptCount,
                    CancellationToken.None,
                    sourceProofPath: item.SourceProofPath,
                    result: result);
                GetTiming(request).CommitMeasurement();
                return result with { AttemptCount = attemptCount };
            }

            if (result.Status == EndpointOperationStatus.Rejected)
            {
                await WriteItemStateAsync(
                    endpointJobsFolder,
                    request,
                    item,
                    EndpointWorkItemStatus.Rejected,
                    attemptCount,
                    cancellationToken,
                    sourceProofPath: item.SourceProofPath,
                    result: result);
                return result with { AttemptCount = attemptCount };
            }

            if (result.Status == EndpointOperationStatus.Cancelled)
            {
                await WriteItemStateAsync(
                    endpointJobsFolder,
                    request,
                    item,
                    EndpointWorkItemStatus.Cancelled,
                    attemptCount,
                    cancellationToken,
                    sourceProofPath: item.SourceProofPath,
                    result: result);
                return result with { AttemptCount = attemptCount };
            }

            attemptCount++;
            var exhausted = attemptCount >= MaxItemAttempts;
            await WriteItemStateAsync(
                endpointJobsFolder,
                request,
                item,
                exhausted ? EndpointWorkItemStatus.Failed : EndpointWorkItemStatus.Queued,
                attemptCount,
                cancellationToken,
                sourceProofPath: item.SourceProofPath,
                result: result);

            if (exhausted)
                return result with { AttemptCount = attemptCount };
        }
    }

    private async Task<EndpointWorkResultItem> ProcessDestinationVerifyFinalizeItemAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        EndpointWorkItem item,
        IReadOnlyList<EndpointWorkResultItem> completedBatchItems,
        int attemptCount,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        if (!pathPolicy.IsAllowed(item.DestinationPath!))
            return RejectedItem(item, "Destination path is outside endpoint path policy.", EndpointFailureKind.PathPolicyRejected);

        var stagingRoot = DestinationVolumeStagingPaths.ResolveStagingRoot(
            item.DestinationPath!,
            _options.DestinationStagingRoot);
        if (!new PathAllowlist([stagingRoot]).IsAllowed(item.StagedPayloadPath!))
        {
            return RejectedItem(
                item,
                $"Staged payload is outside expected staging root '{stagingRoot}'.",
                EndpointFailureKind.PathPolicyRejected);
        }

        if (pathPolicy.RestrictedModeEnabled && !pathPolicy.IsAllowed(item.StagedPayloadPath!))
            return RejectedItem(item, "Staged payload is outside endpoint path policy.", EndpointFailureKind.PathPolicyRejected);

        return await RunScheduledItemAsync(
            request,
            item.DestinationPath!,
            EndpointVolumeWorkLaneKind.ContentHash,
            async scheduledToken =>
            {
                var timing = StartTiming(request, item);
                var work = ItemRequest(request, item);
                var intent = await _finalization.ReadAsync(endpointJobsFolder, work, item.ActionId, scheduledToken);
                var recovered = await _finalization.RecoverAsync(intent, work, item.ActionId, attemptCount, scheduledToken);
                if (recovered is not null)
                {
                    return recovered.Error is { } problem
                        ? RejectedItem(item, problem, EndpointFailureKind.FinalizationAmbiguous)
                        : SucceededItem(item, "Recovered verified destination rename.", item.ExpectedChecksum,
                            item.ExpectedChecksum, item.ExpectedChecksumAlgorithm, item.ExpectedSizeBytes);
                }

                var stagedMeta = _fs.TryGetMetadata(item.StagedPayloadPath!);
                var verifiedIdentity = _fs.TryGetFileIdentity(item.StagedPayloadPath!);
                if (stagedMeta is null)
                {
                    return FailedItem(
                        item,
                        "Staged payload was missing.",
                        EndpointFailureKind.EndpointReturnedError,
                        actualChecksum: null,
                        actualSize: null);
                }

                if (stagedMeta.SizeBytes != item.ExpectedSizeBytes)
                {
                    MoveFailedPayload(endpointJobsFolder, request.OperationId, item);
                    return FailedItem(
                        item,
                        "Staged payload size did not match expected size.",
                        EndpointFailureKind.EndpointReturnedError,
                        actualChecksum: null,
                        actualSize: stagedMeta.SizeBytes);
                }

                if (await IsAuthorizedCancelRequestedAsync(endpointJobsFolder, request, scheduledToken))
                    return CancelledItem(item, "Endpoint cancellation request was observed before destination finalization.");

                var hashProgress = new EndpointByteProgressPublisher<HashProgress>(
                    snapshot => timing.ReportAsync(() => WriteProgressAsync(
                        endpointJobsFolder,
                        request,
                        EndpointOperationStatus.Running,
                        snapshot.Sequence,
                        scheduledToken,
                        filesDiscovered: request.Items!.Count,
                        filesProcessed: 0,
                        bytesProcessed: snapshot.BytesProcessed,
                        totalBytesExpected: snapshot.TotalBytesExpected,
                        currentActionId: item.ActionId,
                        currentPath: item.RelativePath,
                        items: completedBatchItems,
                        message: "Destination payload verified locally.",
                        timingAttempt: timing)));
                timing.StartStream();
                var hash = await _hashCalculator.ComputeAsync(
                    item.StagedPayloadPath!,
                    scheduledToken,
                    hashProgress);
                timing.EndStream();
                scheduledToken.ThrowIfCancellationRequested();
                if (hash.Status != FileStatus.Ok ||
                    string.IsNullOrWhiteSpace(hash.Hash) ||
                    !string.Equals(hash.Hash, item.ExpectedChecksum, StringComparison.OrdinalIgnoreCase))
                {
                    MoveFailedPayload(endpointJobsFolder, request.OperationId, item);
                    return FailedItem(
                        item,
                        hash.Status == FileStatus.Ok
                            ? "Endpoint-local hash did not match expected."
                            : "Staged payload was unstable during endpoint-local hash.",
                        EndpointFailureKind.EndpointReturnedError,
                        hash.Hash,
                        stagedMeta.SizeBytes);
                }

                var precondition = CheckDestinationPrecondition(work);
                if (precondition is not null)
                {
                    return FailedItem(
                        item,
                        precondition,
                        EndpointFailureKind.EndpointReturnedError,
                        hash.Hash,
                        stagedMeta.SizeBytes);
                }

                _fs.EnsureEndpointPayloadDirectory(item.DestinationPath!);
                scheduledToken.ThrowIfCancellationRequested();
                if (await IsAuthorizedCancelRequestedAsync(endpointJobsFolder, request, scheduledToken))
                    return CancelledItem(item, "Endpoint cancellation request was observed before destination finalization.");

                var commitError = await _finalization.CommitAsync(endpointJobsFolder, work, item.ActionId,
                    attemptCount, verifiedIdentity, stagedMeta, intent, pathPolicy, scheduledToken);
                if (commitError is not null)
                    return RejectedItem(item, commitError, EndpointFailureKind.FinalizationAmbiguous);

                timing.Finish();
                return SucceededItem(
                    item,
                    "Destination payload verified and finalized.",
                    item.ExpectedChecksum,
                    hash.Hash,
                    item.ExpectedChecksumAlgorithm,
                    stagedMeta.SizeBytes);
            },
            cancellationToken);
    }

    private async Task<ProcessOutcome> CompleteBatchAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        IReadOnlyList<EndpointWorkResultItem> items,
        string successMessage,
        CancellationToken cancellationToken)
    {
        var status = AggregateBatchStatus(items);
        var failed = status is EndpointOperationStatus.Failed or EndpointOperationStatus.Rejected;
        var firstProblem = items.FirstOrDefault(item => item.Status != EndpointOperationStatus.Succeeded);
        var problemCount = items.Count(item => item.Status != EndpointOperationStatus.Succeeded);
        var message = firstProblem is null
            ? successMessage
            : problemCount == 1 && !string.IsNullOrWhiteSpace(firstProblem.Message)
                ? firstProblem.Message!
                : $"{problemCount} batch item(s) did not complete successfully.";

        var path = failed
            ? EndpointJobLayout.FailedEndpointWorkFailurePath(endpointJobsFolder, request.OperationId.Value)
            : EndpointJobLayout.CompletedEndpointWorkResultPath(endpointJobsFolder, request.OperationId.Value);
        await _artifacts.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = request.OperationId,
            EndpointId = request.EndpointId,
            Status = status,
            CompletedAt = _clock.UtcNow,
            FailureKind = failed ? firstProblem?.FailureKind ?? EndpointFailureKind.EndpointReturnedError : null,
            Message = message,
            FileCount = items.Count,
            ErrorCount = items.Count(item => item.Status != EndpointOperationStatus.Succeeded),
            TotalBytes = items.Sum(item => item.FinalSizeBytes ?? 0),
            Items = items
        }, path, cancellationToken);

        MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed);
        return new ProcessOutcome(status, null, request.OperationId.Value, message);
    }

    private static EndpointOperationStatus AggregateBatchStatus(IReadOnlyList<EndpointWorkResultItem> items)
    {
        if (items.Any(item => item.Status == EndpointOperationStatus.Failed))
            return EndpointOperationStatus.Failed;
        if (items.Any(item => item.Status == EndpointOperationStatus.Rejected))
            return EndpointOperationStatus.Rejected;
        if (items.Any(item => item.Status == EndpointOperationStatus.Cancelled))
            return EndpointOperationStatus.Cancelled;
        return EndpointOperationStatus.Succeeded;
    }

    private static EndpointWorkResultItem SucceededItem(
        EndpointWorkItem item,
        string message,
        string? expectedChecksum,
        string? actualChecksum,
        string? checksumAlgorithm,
        long? finalSizeBytes) =>
        new()
        {
            ActionId = item.ActionId,
            RelativePath = item.RelativePath,
            Status = EndpointOperationStatus.Succeeded,
            Message = message,
            StagedPayloadPath = item.StagedPayloadPath,
            DestinationPath = item.DestinationPath,
            ExpectedChecksum = expectedChecksum,
            ActualChecksum = actualChecksum,
            ChecksumAlgorithm = checksumAlgorithm,
            FinalSizeBytes = finalSizeBytes
        };

    private static EndpointWorkResultItem FailedItem(
        EndpointWorkItem item,
        string message,
        EndpointFailureKind failureKind,
        string? actualChecksum,
        long? actualSize) =>
        new()
        {
            ActionId = item.ActionId,
            RelativePath = item.RelativePath,
            Status = EndpointOperationStatus.Failed,
            FailureKind = failureKind,
            Message = message,
            StagedPayloadPath = item.StagedPayloadPath,
            DestinationPath = item.DestinationPath,
            ExpectedChecksum = item.ExpectedChecksum,
            ActualChecksum = actualChecksum,
            ChecksumAlgorithm = item.ExpectedChecksumAlgorithm,
            FinalSizeBytes = actualSize
        };

    private static EndpointWorkResultItem RejectedItem(
        EndpointWorkItem item,
        string message,
        EndpointFailureKind failureKind) =>
        new()
        {
            ActionId = item.ActionId,
            RelativePath = item.RelativePath,
            Status = EndpointOperationStatus.Rejected,
            FailureKind = failureKind,
            Message = message,
            StagedPayloadPath = item.StagedPayloadPath,
            DestinationPath = item.DestinationPath,
            ExpectedChecksum = item.ExpectedChecksum,
            ChecksumAlgorithm = item.ExpectedChecksumAlgorithm
        };

    private static EndpointWorkResultItem CancelledItem(EndpointWorkItem item, string message) =>
        new()
        {
            ActionId = item.ActionId,
            RelativePath = item.RelativePath,
            Status = EndpointOperationStatus.Cancelled,
            Message = message,
            StagedPayloadPath = item.StagedPayloadPath,
            DestinationPath = item.DestinationPath,
            ExpectedChecksum = item.ExpectedChecksum,
            ChecksumAlgorithm = item.ExpectedChecksumAlgorithm
        };

    private async Task WriteItemStateAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        EndpointWorkItem item,
        EndpointWorkItemStatus status,
        int attemptCount,
        CancellationToken cancellationToken,
        string? sourceProofPath = null,
        EndpointWorkResultItem? result = null,
        int storageRetryCount = 0,
        DateTimeOffset? retryAfterUtc = null)
    {
        var expectedChecksum = result?.ExpectedChecksum ?? item.ExpectedChecksum;
        var actualChecksum = result?.ActualChecksum;
        var checksumAlgorithm = string.IsNullOrWhiteSpace(expectedChecksum) &&
                                string.IsNullOrWhiteSpace(actualChecksum)
            ? null
            : result?.ChecksumAlgorithm ?? item.ExpectedChecksumAlgorithm;
        var state = new EndpointWorkItemState
        {
            OperationId = request.OperationId,
            EndpointId = request.EndpointId,
            RunId = request.RunId!,
            ActionId = item.ActionId,
            RelativePath = item.RelativePath,
            SourceSide = item.SourceSide!.Value,
            DestinationSide = item.DestinationSide!.Value,
            Status = status,
            AttemptCount = attemptCount,
            StorageRetryCount = storageRetryCount,
            RetryAfterUtc = retryAfterUtc,
            LastFailureKind = result?.Status is EndpointOperationStatus.Failed or EndpointOperationStatus.Rejected
                ? result.FailureKind
                : null,
            LastFailureMessage = result?.Status is EndpointOperationStatus.Failed or EndpointOperationStatus.Rejected
                ? result.Message
                : null,
            SourceProofPath = sourceProofPath,
            StagedPayloadPath = result?.StagedPayloadPath ?? item.StagedPayloadPath,
            FinalDestinationPath = result?.DestinationPath ?? item.DestinationPath,
            ExpectedChecksum = expectedChecksum,
            ActualChecksum = actualChecksum,
            ChecksumAlgorithm = checksumAlgorithm,
            FinalSizeBytes = result?.FinalSizeBytes,
            UpdatedAt = _clock.UtcNow
        };
        await _artifacts.WriteItemStateAsync(state, ItemStatePath(endpointJobsFolder, request, item), cancellationToken);
    }

    private static EndpointWorkResultItem ItemFromState(EndpointWorkItem item, EndpointWorkItemState state) =>
        new()
        {
            ActionId = item.ActionId,
            RelativePath = item.RelativePath,
            Status = state.Status switch
            {
                EndpointWorkItemStatus.Succeeded => EndpointOperationStatus.Succeeded,
                EndpointWorkItemStatus.Rejected => EndpointOperationStatus.Rejected,
                EndpointWorkItemStatus.Cancelled => EndpointOperationStatus.Cancelled,
                _ => EndpointOperationStatus.Failed
            },
            AttemptCount = state.AttemptCount,
            FailureKind = state.LastFailureKind,
            Message = state.LastFailureMessage ?? state.Status switch
            {
                EndpointWorkItemStatus.Succeeded => "Endpoint item already completed.",
                EndpointWorkItemStatus.Rejected => "Endpoint item was previously rejected.",
                EndpointWorkItemStatus.Cancelled => "Endpoint item was previously cancelled.",
                _ => "Endpoint item previously exhausted retry attempts."
            },
            StagedPayloadPath = state.StagedPayloadPath ?? item.StagedPayloadPath,
            DestinationPath = state.FinalDestinationPath ?? item.DestinationPath,
            ExpectedChecksum = state.ExpectedChecksum ?? item.ExpectedChecksum,
            ActualChecksum = state.ActualChecksum,
            ChecksumAlgorithm = state.ChecksumAlgorithm ?? item.ExpectedChecksumAlgorithm,
            FinalSizeBytes = state.FinalSizeBytes
        };

    private EndpointSourceProof SourceProofFromResult(
        EndpointWorkRequest request,
        EndpointWorkItem item,
        EndpointWorkResultItem result)
    {
        var checksum = result.ActualChecksum ?? result.ExpectedChecksum ?? item.ExpectedChecksum;
        if (string.IsNullOrWhiteSpace(checksum))
            throw new InvalidOperationException("Source proof cannot be written without a checksum.");

        return new EndpointSourceProof
        {
            OperationId = request.OperationId,
            RunId = request.RunId!,
            ActionId = item.ActionId,
            RelativePath = item.RelativePath,
            SourceSide = item.SourceSide!.Value,
            DestinationSide = item.DestinationSide!.Value,
            SourceEndpointId = request.SourceEndpointId!,
            DestinationEndpointId = request.DestinationEndpointId!,
            StagedPayloadPath = item.StagedPayloadPath!,
            FinalDestinationPath = item.DestinationPath!,
            FinalSizeBytes = result.FinalSizeBytes ?? item.ExpectedSizeBytes!.Value,
            Checksum = checksum,
            ChecksumAlgorithm = result.ChecksumAlgorithm ?? item.ExpectedChecksumAlgorithm,
            ExpectedSourceSizeBytes = item.ExpectedSizeBytes!.Value,
            ExpectedSourceLastModifiedUtc = item.ExpectedLastModifiedUtc!.Value,
            FinalizationMode = item.FinalizationMode!.Value,
            CreatedAt = _clock.UtcNow
        }.Validate();
    }

    private static EndpointWorkResultItem SucceededItemFromProof(
        EndpointWorkItem item,
        EndpointSourceProof proof,
        string message) =>
        SucceededItem(
            item,
            message,
            proof.Checksum,
            proof.Checksum,
            proof.ChecksumAlgorithm,
            proof.FinalSizeBytes);

    private static bool SourceProofMatches(
        EndpointWorkRequest request,
        EndpointWorkItem item,
        EndpointSourceProof proof) =>
        proof.ActionId == item.ActionId &&
        (item.SourceProofPath is null
            ? proof.OperationId == request.OperationId
            : EndpointJobLayout.IsSafeSegment(proof.OperationId.Value) &&
              string.Equals(Path.GetFileName(item.SourceProofPath),
                  EndpointJobLayout.EndpointSourceProofFileName(proof.OperationId.Value, item.ActionId),
                  StringComparison.OrdinalIgnoreCase)) &&
        string.Equals(proof.RunId, request.RunId, StringComparison.Ordinal) &&
        string.Equals(proof.RelativePath, item.RelativePath, StringComparison.Ordinal) &&
        proof.SourceSide == item.SourceSide &&
        proof.DestinationSide == item.DestinationSide &&
        Equals(proof.SourceEndpointId, request.SourceEndpointId) &&
        Equals(proof.DestinationEndpointId, request.DestinationEndpointId) &&
        string.Equals(proof.StagedPayloadPath, item.StagedPayloadPath, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(proof.FinalDestinationPath, item.DestinationPath, StringComparison.OrdinalIgnoreCase) &&
        proof.FinalSizeBytes == item.ExpectedSizeBytes &&
        (string.IsNullOrWhiteSpace(item.ExpectedChecksum) ||
         string.Equals(proof.Checksum, item.ExpectedChecksum, StringComparison.OrdinalIgnoreCase)) &&
        string.Equals(proof.ChecksumAlgorithm, item.ExpectedChecksumAlgorithm, StringComparison.OrdinalIgnoreCase) &&
        proof.ExpectedSourceSizeBytes == item.ExpectedSizeBytes &&
        proof.ExpectedSourceLastModifiedUtc == item.ExpectedLastModifiedUtc &&
        proof.FinalizationMode == item.FinalizationMode;

    private static string ItemStatePath(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        EndpointWorkItem item) =>
        EndpointJobLayout.EndpointWorkItemStatePath(endpointJobsFolder, request.OperationId.Value, item.ActionId);

    private static string SourceProofPath(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        EndpointWorkItem item) =>
        EndpointJobLayout.EndpointSourceProofPath(endpointJobsFolder, request.OperationId.Value, item.ActionId);

    private static void AddCancelledItemsForRemaining(
        IReadOnlyList<EndpointWorkItem> allItems,
        List<EndpointWorkResultItem> completedItems,
        string message)
    {
        for (var index = completedItems.Count; index < allItems.Count; index++)
            completedItems.Add(CancelledItem(allItems[index], message));
    }

    private EndpointWorkRequest ItemRequest(EndpointWorkRequest request, EndpointWorkItem item) =>
        request with
        {
            DestinationPath = item.DestinationPath,
            StagedPayloadPath = item.StagedPayloadPath,
            ExpectedSizeBytes = item.ExpectedSizeBytes,
            ExpectedLastModifiedUtc = item.ExpectedLastModifiedUtc,
            ExpectedChecksum = item.ExpectedChecksum,
            ExpectedChecksumAlgorithm = item.ExpectedChecksumAlgorithm,
            FinalizationMode = item.FinalizationMode,
            SourceEndpointId = request.SourceEndpointId,
            DestinationEndpointId = request.DestinationEndpointId,
            SourceSide = item.SourceSide,
            DestinationSide = item.DestinationSide,
            ExpectedDestinationSizeBytes = item.ExpectedDestinationSizeBytes,
            ExpectedDestinationLastModifiedUtc = item.ExpectedDestinationLastModifiedUtc
        };

    private void MoveFailedPayload(
        string endpointJobsFolder,
        EndpointOperationId operationId,
        EndpointWorkItem item)
    {
        if (!_fs.FileExists(item.StagedPayloadPath!))
            return;

        var failedPayloadPath = Path.Combine(
            endpointJobsFolder,
            EndpointJobLayout.FailedDir,
            operationId.Value,
            item.ActionId + ".payload.aegissync-failed");
        _fs.EnsureDirectoryFor(failedPayloadPath);
        _fs.PreserveFailedEndpointPayload(item.StagedPayloadPath!, failedPayloadPath);
    }

    private async Task<ProcessOutcome> ProcessCancelAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        CancellationToken cancellationToken)
    {
        await RecordResultAsync(
            endpointJobsFolder,
            request.OperationId,
            request.EndpointId,
            EndpointOperationStatus.Succeeded,
            "Cancellation request recorded.",
            failed: false,
            failureKind: null,
            cancellationToken: cancellationToken);
        MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: false);
        return new ProcessOutcome(EndpointOperationStatus.Succeeded, null, request.OperationId.Value, "Cancellation request recorded.");
    }

    private async Task<bool> IsAuthorizedCancelRequestedAsync(
        string endpointJobsFolder,
        EndpointWorkRequest originalRequest,
        CancellationToken cancellationToken)
    {
        var cancelOperationId = EndpointOperationId.Parse(originalRequest.OperationId.Value + "-cancel");
        var cancelPath = Path.Combine(
            EndpointJobLayout.Incoming(endpointJobsFolder),
            EndpointJobLayout.EndpointWorkRequestFileName(cancelOperationId.Value));
        if (!_fs.FileExists(cancelPath))
            return false;

        EndpointWorkRequest cancelRequest;
        try
        {
            cancelRequest = (await _artifacts.ReadRequestAsync(cancelPath, cancellationToken)).Validate();
        }
        catch
        {
            return false;
        }

        if (cancelRequest.OperationKind != EndpointOperationKind.CancelOperation ||
            !string.Equals(cancelRequest.EndpointId.Value, originalRequest.EndpointId.Value, StringComparison.Ordinal))
        {
            return false;
        }

        return _trustService.Validate(cancelRequest).IsAuthorized;
    }

    private async Task<ProcessOutcome> CancelOriginalOperationAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        string message,
        CancellationToken cancellationToken)
    {
        await RecordResultAsync(
            endpointJobsFolder,
            request.OperationId,
            request.EndpointId,
            EndpointOperationStatus.Cancelled,
            message,
            failed: false,
            failureKind: null,
            cancellationToken: cancellationToken);
        MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: false);
        return new ProcessOutcome(EndpointOperationStatus.Cancelled, null, request.OperationId.Value, message);
    }

    private async Task<ProcessOutcome> RejectUnsupportedAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        CancellationToken cancellationToken) =>
        await RejectAsync(
            endpointJobsFolder,
            request,
            workingPath,
            "Endpoint operation kind is not supported by this processor.",
            EndpointFailureKind.UnsupportedOperation,
            cancellationToken);

    private async Task<ProcessOutcome> RejectAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        string message,
        EndpointFailureKind failureKind,
        CancellationToken cancellationToken)
    {
        await RecordResultAsync(
            endpointJobsFolder,
            request.OperationId,
            request.EndpointId,
            EndpointOperationStatus.Rejected,
            message,
            failed: true,
            failureKind: failureKind,
            cancellationToken: cancellationToken);
        MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: true);
        return new ProcessOutcome(EndpointOperationStatus.Rejected, null, request.OperationId.Value, message);
    }

    private async Task<ProcessOutcome> FailAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        string message,
        string? actualChecksum,
        long? actualSize,
        bool movePayload,
        CancellationToken cancellationToken)
    {
        await RecordResultAsync(
            endpointJobsFolder,
            request.OperationId,
            request.EndpointId,
            EndpointOperationStatus.Failed,
            message,
            failed: true,
            failureKind: EndpointFailureKind.EndpointReturnedError,
            cancellationToken: cancellationToken,
            expectedChecksum: request.ExpectedChecksum,
            actualChecksum: actualChecksum,
            checksumAlgorithm: request.ExpectedChecksumAlgorithm,
            finalSizeBytes: actualSize);

        if (movePayload && _fs.FileExists(request.StagedPayloadPath!))
        {
            var failedPayloadPath = Path.Combine(
                endpointJobsFolder,
                EndpointJobLayout.FailedDir,
                request.OperationId.Value,
                "payload.aegissync-failed");
            _fs.EnsureDirectoryFor(failedPayloadPath);
            _fs.PreserveFailedEndpointPayload(request.StagedPayloadPath!, failedPayloadPath);
        }

        MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: true);
        return new ProcessOutcome(EndpointOperationStatus.Failed, null, request.OperationId.Value, message);
    }

    private string? CheckDestinationPrecondition(EndpointWorkRequest request)
    {
        var destExists = _fs.FileExists(request.DestinationPath!);
        if (request.FinalizationMode == FinalizationMode.CreateNew && destExists)
            return "Final destination already exists and endpoint requested CreateNew.";
        if (request.FinalizationMode != FinalizationMode.Overwrite)
            return null;
        if (request.ExpectedDestinationSizeBytes is null or < 0 || request.ExpectedDestinationLastModifiedUtc is null)
            return "Planned destination size and timestamp are required for Overwrite.";

        var meta = _fs.TryGetMetadata(request.DestinationPath!);
        if (meta is null)
            return "Final destination is missing and endpoint requested Overwrite.";
        if (request.ExpectedDestinationSizeBytes != meta.SizeBytes)
            return "Final destination changed since planning (size differs).";
        if (request.ExpectedDestinationLastModifiedUtc != meta.LastModifiedUtc)
            return "Final destination changed since planning (mtime differs).";

        return null;
    }

    private async Task WriteProgressAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        EndpointOperationStatus status,
        long sequence,
        CancellationToken cancellationToken,
        long filesDiscovered = 0,
        long filesProcessed = 0,
        long bytesProcessed = 0,
        long? totalBytesExpected = null,
        string? currentActionId = null,
        string? currentPath = null,
        string? message = null,
        IReadOnlyList<EndpointWorkResultItem>? items = null,
        EndpointOperationTiming.Attempt? timingAttempt = null)
    {
        if (status == EndpointOperationStatus.Running && request.OperationKind is
            EndpointOperationKind.SourceTransferBatch or EndpointOperationKind.DestinationVerifyFinalizeBatch)
        {
            var now = _time.GetTimestamp();
            if (filesProcessed != request.Items?.Count &&
                _lastBatchProgress.TryGetValue(request.OperationId, out var last) &&
                _time.GetElapsedTime(last, now) < TimeSpan.FromSeconds(2))
                return;
            _lastBatchProgress[request.OperationId] = now;
        }

        var path = Path.Combine(
            EndpointJobLayout.Working(endpointJobsFolder),
            EndpointJobLayout.EndpointWorkProgressFileName(request.OperationId.Value));
        try
        {
            await _artifacts.WriteProgressAsync(new EndpointWorkProgress
            {
                OperationId = request.OperationId,
                EndpointId = request.EndpointId,
                Status = status,
                SequenceNumber = sequence,
                FilesDiscovered = filesDiscovered,
                FilesProcessed = filesProcessed,
                BytesProcessed = bytesProcessed,
                TotalBytesExpected = totalBytesExpected,
                CurrentActionId = currentActionId,
                CurrentPath = currentPath,
                Message = message,
                Items = items is null ? null : RecentBatchItems(items),
                UpdatedAt = _clock.UtcNow,
                WorkerTiming = _timings.TryGetValue(request.OperationId, out var timing)
                    ? timing.Capture(timingAttempt, bytesProcessed)
                    : null
            }, path, cancellationToken);
        }
        catch (Exception ex) when (IsProgressArtifactAccessError(ex))
        {
            // Progress artifacts are observational only; terminal result artifacts remain authoritative.
        }
    }

    private EndpointOperationTiming.Attempt StartTiming(EndpointWorkRequest request, EndpointWorkItem item) =>
        GetTiming(request).Start(item.ActionId, Math.Max(0, item.ExpectedSizeBytes ?? 0));

    private EndpointOperationTiming GetTiming(EndpointWorkRequest request) =>
        _timings.GetOrAdd(request.OperationId, _ => new EndpointOperationTiming(_time));

    private Task WriteBatchProgressAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        IReadOnlyList<EndpointWorkResultItem> items,
        string message,
        CancellationToken cancellationToken,
        int? filesProcessed = null)
    {
        var currentItem = items.Count > 0 ? items[^1] : null;
        return WriteProgressAsync(
            endpointJobsFolder,
            request,
            EndpointOperationStatus.Running,
            filesProcessed ?? items.Count,
            cancellationToken,
            filesDiscovered: request.Items?.Count ?? items.Count,
            filesProcessed: filesProcessed ?? items.Count,
            bytesProcessed: currentItem?.FinalSizeBytes ?? 0,
            totalBytesExpected: currentItem?.FinalSizeBytes,
            currentActionId: currentItem?.ActionId,
            currentPath: currentItem?.RelativePath,
            items: items,
            message: message);
    }

    private static EndpointWorkResultItem[]? RecentBatchItems(IReadOnlyList<EndpointWorkResultItem> items)
    {
        if (items.Count == 0)
            return null;

        if (items.Count <= BatchProgressResultWindowSize)
            return items.ToArray();

        return items
            .Skip(items.Count - BatchProgressResultWindowSize)
            .ToArray();
    }

    private async Task RecordResultAsync(
        string endpointJobsFolder,
        EndpointOperationId operationId,
        EndpointIdentity endpointId,
        EndpointOperationStatus status,
        string message,
        bool failed,
        EndpointFailureKind? failureKind,
        CancellationToken cancellationToken,
        string? expectedChecksum = null,
        string? actualChecksum = null,
        string? checksumAlgorithm = null,
        long? finalSizeBytes = null,
        string? manifestPath = null,
        int? fileCount = null,
        int? errorCount = null,
        long? totalBytes = null)
    {
        var path = failed
            ? EndpointJobLayout.FailedEndpointWorkFailurePath(endpointJobsFolder, operationId.Value)
            : EndpointJobLayout.CompletedEndpointWorkResultPath(endpointJobsFolder, operationId.Value);
        await _artifacts.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = operationId,
            EndpointId = endpointId,
            Status = status,
            CompletedAt = _clock.UtcNow,
            FailureKind = failed ? failureKind ?? EndpointFailureKind.EndpointReturnedError : null,
            Message = message,
            ManifestPath = manifestPath,
            FileCount = fileCount,
            ErrorCount = errorCount,
            TotalBytes = totalBytes,
            ExpectedChecksum = expectedChecksum,
            ActualChecksum = actualChecksum,
            ChecksumAlgorithm = checksumAlgorithm,
            FinalSizeBytes = finalSizeBytes
        }, path, cancellationToken);
    }

    private sealed class EndpointByteProgressPublisher<T>(
        Func<EndpointByteProgressSnapshot, Task> writeAsync) : IProgress<T>
    {
        private long _lastReportedBytes;
        private long _lastSampleAt;
        private long _sequence = 1;

        public void Report(T value)
        {
            var (bytesProcessed, totalBytesExpected) = value switch
            {
                CopyProgress copy => (copy.BytesCopied, copy.TotalBytes),
                HashProgress hash => (hash.BytesHashed, hash.TotalBytes),
                _ => (0L, null)
            };

            if (bytesProcessed <= 0)
                return;

            var tick = TimeProvider.System.GetTimestamp();
            if (bytesProcessed != totalBytesExpected && _lastReportedBytes > 0 &&
                TimeProvider.System.GetElapsedTime(_lastSampleAt, tick) < TimeSpan.FromSeconds(2))
            {
                return;
            }

            _lastReportedBytes = bytesProcessed;
            _lastSampleAt = tick;
            var sequence = Interlocked.Increment(ref _sequence);
            writeAsync(new EndpointByteProgressSnapshot(sequence, bytesProcessed, totalBytesExpected))
                .GetAwaiter()
                .GetResult();
        }
    }

    private sealed record EndpointByteProgressSnapshot(
        long Sequence,
        long BytesProcessed,
        long? TotalBytesExpected);

    private string ClaimRequest(string endpointJobsFolder, string requestPath, EndpointOperationId operationId)
    {
        var workingPath = Path.Combine(
            EndpointJobLayout.Working(endpointJobsFolder),
            EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value));
        _fs.EnsureDirectoryFor(workingPath);
        _fs.Move(requestPath, workingPath, overwrite: false);
        return workingPath;
    }

    private void ReleaseRequestToIncoming(
        string endpointJobsFolder,
        string workingPath,
        EndpointOperationId operationId)
    {
        if (!_fs.FileExists(workingPath))
            return;

        var incomingPath = Path.Combine(
            EndpointJobLayout.Incoming(endpointJobsFolder),
            EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value));
        _fs.EnsureDirectoryFor(incomingPath);
        _fs.Move(workingPath, incomingPath, overwrite: true);
    }

    private void MoveRequestToTerminalFolder(
        string endpointJobsFolder,
        string requestPath,
        EndpointOperationId operationId,
        bool failed)
    {
        _waitingRequests.TryRemove(operationId, out _);
        _sourceStorageRetryAt.TryRemove(operationId, out _);
        _lastBatchProgress.TryRemove(operationId, out _);
        _timings.TryRemove(operationId, out _);
        if (!_fs.FileExists(requestPath))
            return;

        var terminalDirectory = failed
            ? Path.Combine(endpointJobsFolder, EndpointJobLayout.FailedDir, operationId.Value)
            : Path.Combine(endpointJobsFolder, EndpointJobLayout.CompletedDir, operationId.Value);
        _fs.EnsureDirectory(terminalDirectory);
        _fs.Move(
            requestPath,
            Path.Combine(terminalDirectory, EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value)),
            overwrite: true);
    }

    private async Task<string?> FindFirstRequestAsync(
        string jobsRoot, string incomingDir, EndpointIdentity endpoint, CancellationToken cancellationToken)
    {
        foreach (var path in _fs.EnumerateFiles(incomingDir, "*.endpoint-work.json"))
        {
            var operation = OperationIdFromRequestPath(path);
            var control = await _operatorControl.ReadAsync(jobsRoot, operation, endpoint, cancellationToken);
            if (control?.ControlMode == JobControlMode.Pause && _artifacts.ResultExists(
                    EndpointJobLayout.CompletedEndpointWorkResultPath(jobsRoot, control.OperationId.Value)))
                continue;
            if (control?.ControlMode is not (JobControlMode.Pause or JobControlMode.Cancel) &&
                _sourceStorageRetryAt.TryGetValue(operation, out var retryAt) && retryAt > _clock.UtcNow)
                continue;
            if (path.EndsWith(".endpoint-work.json", StringComparison.Ordinal))
                return path;
        }

        return null;
    }

    private static EndpointOperationId OperationIdFromRequestPath(string requestPath)
    {
        var fileName = Path.GetFileName(requestPath);
        const string suffix = ".endpoint-work.json";
        var value = fileName.EndsWith(suffix, StringComparison.Ordinal)
            ? fileName[..^suffix.Length]
            : Path.GetFileNameWithoutExtension(fileName);

        return EndpointJobLayout.IsSafeSegment(value)
            ? EndpointOperationId.Parse(value)
            : EndpointOperationId.Parse("_malformed");
    }

    private void TryDelete(string path)
    {
        try
        {
            if (_fs.FileExists(path))
                _fs.Delete(path);
        }
        catch
        {
            // Failure result remains the durable evidence.
        }
    }

    private sealed class ScanToEndpointWorkProgressAdapter : IProgress<ScanProgress>
    {
        private const int ActivityBatchSize = 128;
        private static readonly TimeSpan PublishInterval = TimeSpan.FromMilliseconds(500);
        private readonly object _gate = new();
        private readonly EndpointWorkRequest _request;
        private readonly IEndpointWorkArtifactStore _artifacts;
        private readonly IClock _clock;
        private readonly TimeProvider _time;
        private readonly CancellationToken _cancellationToken;
        private readonly string _progressPath;
        private readonly string _activityPath;
        private readonly HashSet<string>? _hashRelativePaths;
        private readonly List<EndpointWorkActivity> _pendingActivity = new(ActivityBatchSize);
        private long _sequence = 1;
        private long _activitySequence;
        private string? _currentPath;
        private int _lastCheckedFileCount;
        private long? _lastPublish;
        private ScanProgress? _latest;

        public ScanToEndpointWorkProgressAdapter(
            string endpointJobsFolder,
            EndpointWorkRequest request,
            IEndpointWorkArtifactStore artifacts,
            IClock clock,
            TimeProvider time,
            CancellationToken cancellationToken)
        {
            _request = request;
            _artifacts = artifacts;
            _clock = clock;
            _time = time;
            _cancellationToken = cancellationToken;
            var working = EndpointJobLayout.Working(endpointJobsFolder);
            _progressPath = Path.Combine(working, EndpointJobLayout.EndpointWorkProgressFileName(request.OperationId.Value));
            _activityPath = Path.Combine(working, EndpointJobLayout.EndpointWorkActivityFileName(request.OperationId.Value));
            _hashRelativePaths = request.HashRelativePaths is null
                ? null
                : new HashSet<string>(request.HashRelativePaths, StringComparer.OrdinalIgnoreCase);
        }

        public void Report(ScanProgress value)
        {
            lock (_gate)
            {
                // A concurrent metadata estimate can arrive after a newer scan callback.
                if (value.FilesProcessed < _latest?.FilesProcessed)
                    return;

                _latest = value;
                if (value.CurrentPath is { Length: > 0 } path &&
                    (_request.ComputeHash || _hashRelativePaths?.Contains(path) == true))
                {
                    if (!string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
                    {
                        _currentPath = path;
                        AddActivity(path, "Hashing", "Endpoint-local deep verification hashing.");
                    }

                    if (value.CurrentItemBytesProcessed == 0 && value.CurrentItemTotalBytes is null &&
                        value.FilesProcessed > _lastCheckedFileCount)
                    {
                        _lastCheckedFileCount = value.FilesProcessed;
                        AddActivity(path, "Checked", "Endpoint-local deep verification checked.");
                    }
                }

                if (_lastPublish is null || _time.GetElapsedTime(_lastPublish.Value) >= PublishInterval)
                    Publish();
            }
        }

        public void Complete()
        {
            lock (_gate)
                Publish();
        }

        private void Publish()
        {
            _lastPublish = _time.GetTimestamp();
            FlushActivity();
            if (_latest is not { } value)
                return;

            try
            {
                _artifacts.WriteProgressAsync(new EndpointWorkProgress
                {
                    OperationId = _request.OperationId,
                    EndpointId = _request.EndpointId,
                    Status = EndpointOperationStatus.Running,
                    SequenceNumber = ++_sequence,
                    FilesDiscovered = value.TotalFilesExpected ?? value.FilesProcessed,
                    FilesProcessed = value.FilesProcessed,
                    BytesProcessed = value.BytesProcessed,
                    TotalBytesExpected = value.TotalBytesExpected,
                    CurrentPath = value.CurrentPath,
                    Message = value.Stage,
                    UpdatedAt = _clock.UtcNow
                }, _progressPath, _cancellationToken).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (IsProgressArtifactAccessError(ex))
            {
                // Terminal results and manifests remain authoritative.
            }
        }

        private void AddActivity(string path, string state, string message)
        {
            _pendingActivity.Add(new EndpointWorkActivity
            {
                OperationId = _request.OperationId,
                EndpointId = _request.EndpointId,
                SequenceNumber = ++_activitySequence,
                RelativePath = path,
                State = state,
                Message = message,
                Timestamp = _clock.UtcNow
            });
            if (_pendingActivity.Count == ActivityBatchSize)
                FlushActivity();
        }

        private void FlushActivity()
        {
            if (_pendingActivity.Count == 0)
                return;

            try
            {
                _artifacts.AppendActivityAsync(_pendingActivity, _activityPath, _cancellationToken).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (IsProgressArtifactAccessError(ex))
            {
                // Activity is best-effort. Keep hashing when the journal cannot be written.
            }
            finally
            {
                _pendingActivity.Clear();
            }
        }
    }

    private static bool IsProgressArtifactAccessError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException;
}
