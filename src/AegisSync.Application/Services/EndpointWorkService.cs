namespace AegisSync.Application;

// Claims, authorizes, and settles endpoint work under the spool's exclusive owner.
public sealed partial class EndpointWorkService : IEndpointWorkProcessor
{
    private const int BatchProgressResultWindowSize = 256;
    private const int MaxItemAttempts = EndpointItemEvidence.MaxItemAttempts;
    private const int MaxStorageRetryExponent = 5;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, DateTimeOffset>
        _storageRetryAt = new();

    private readonly IFileSystem _fs;
    private readonly IHashCalculator _hashCalculator;
    private readonly EndpointPreparationWork _preparation;
    private readonly IEndpointWorkArtifactStore _artifacts;
    private readonly IEndpointWorkTrustService _trustService;
    private readonly EndpointItemEvidence _evidence;
    private readonly IClock _clock;
    private readonly EndpointWorkServiceOptions _options;
    private readonly IEndpointVolumeWorkScheduler _volumeScheduler;
    private readonly EndpointFinalization _finalization;
    private readonly EndpointMirrorWork _mirror;
    private readonly EndpointOperationControl _operatorControl;
    private readonly TimeProvider _time;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, EndpointOperationTiming> _timings = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, long> _lastBatchProgress = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, byte> _activeClaims = new();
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
        _artifacts = artifacts;
        _evidence = new(artifacts, fs);
        _trustService = trustService;
        _clock = clock;
        _options = options ?? new EndpointWorkServiceOptions();
        _volumeScheduler = volumeScheduler ?? InlineEndpointVolumeWorkScheduler.Instance;
        _time = timeProvider ?? TimeProvider.System;
        _preparation = new EndpointPreparationWork(fs, scanService, artifacts, clock, _time);
        _finalization = new EndpointFinalization(fs, hashCalculator, artifacts);
        _mirror = new EndpointMirrorWork(fs, hashCalculator, artifacts, _options.StagingRoots);
        _operatorControl = new EndpointOperationControl(fs, artifacts, trustService);
    }

    // Retain moved claims for a later poll. Startup recovery owns them after process loss.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId,
        (string? WorkingPath, DateTimeOffset Due)> _deferredClaims = new();

    public async Task<ProcessOutcome?> ProcessOneAsync(
        string endpointJobsFolder,
        EndpointIdentity endpointId,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken = default)
    {
        var incoming = EndpointJobLayout.Incoming(endpointJobsFolder);

        var requestPath = await FindFirstRequestAsync(endpointJobsFolder, incoming, endpointId, cancellationToken);
        if (requestPath is null)
            return null;

        var operationId = OperationIdFromRequestPath(requestPath);
        if (!_activeClaims.TryAdd(operationId, 0))
            return null;

        try
        {
            return await ProcessClaimAsync(endpointJobsFolder, requestPath, operationId, endpointId, pathPolicy, cancellationToken);
        }
        finally
        {
            _activeClaims.TryRemove(operationId, out _);
        }
    }

    private async Task<ProcessOutcome?> ProcessClaimAsync(
        string endpointJobsFolder, string requestPath, EndpointOperationId operationId, EndpointIdentity endpointId,
        IPathAllowlist pathPolicy, CancellationToken cancellationToken)
    {
        string workingPath;
        if (_deferredClaims.TryRemove(operationId, out var retry) && retry.WorkingPath is { } claimed)
            workingPath = claimed;
        else
        {
            try
            {
                workingPath = ClaimRequest(endpointJobsFolder, requestPath, operationId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (ex is not FileNotFoundException and not DirectoryNotFoundException)
                    _deferredClaims[operationId] = (null, _clock.UtcNow.AddSeconds(1));
                return null;
            }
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _deferredClaims[operationId] = (workingPath, _clock.UtcNow.AddSeconds(1));
            return null;
        }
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

            if ((request.TrackSyncRoot || request.ExpectedSyncRoot is not null) &&
                (!pathPolicy.IsAllowed(request.RootPath!) || OverlapsWorkSpool(request.RootPath!, endpointJobsFolder)))
                return await RejectAsync(endpointJobsFolder, request, workingPath,
                    "The two-way root is outside endpoint policy or overlaps endpoint work artifacts.",
                    EndpointFailureKind.PathPolicyRejected, cancellationToken);

            if (request.OperationKind is EndpointOperationKind.SourceTransferBatch or
                EndpointOperationKind.DestinationVerifyFinalizeBatch or EndpointOperationKind.EnumerateAndHash or
                EndpointOperationKind.MirrorSourceCheck or EndpointOperationKind.MirrorDestinationApply)
            {
                var control = await _operatorControl.ObserveAsync(endpointJobsFolder, request, cancellationToken);
                if (control is not null && EndpointOperationControl.StopsWork(control, request))
                    return await SettleOperatorControlAsync(endpointJobsFolder, workingPath, request, control, pathPolicy, cancellationToken);

                watch = _operatorControl.WatchAsync(endpointJobsFolder, request, stopping =>
                {
                    Volatile.Write(ref observedStop, stopping);
                    workStop.Cancel();
                }, watchStop.Token);
            }
            var workToken = workStop.Token;
            return request.OperationKind switch
            {
                EndpointOperationKind.FileStats or EndpointOperationKind.EnumerateAndHash =>
                    await ProcessPreparationAsync(endpointJobsFolder, request, workingPath, pathPolicy, workToken),
                EndpointOperationKind.SourceTransfer =>
                    await ProcessSourceTransferAsync(endpointJobsFolder, request, workingPath, pathPolicy, cancellationToken),
                EndpointOperationKind.SourceTransferBatch =>
                    await ProcessSourceTransferBatchAsync(endpointJobsFolder, request, workingPath, pathPolicy, workToken),
                EndpointOperationKind.DestinationVerifyFinalize =>
                    await ProcessDestinationVerifyFinalizeAsync(endpointJobsFolder, request, workingPath, pathPolicy, cancellationToken),
                EndpointOperationKind.DestinationVerifyFinalizeBatch =>
                    await ProcessDestinationVerifyFinalizeBatchAsync(endpointJobsFolder, request, workingPath, pathPolicy, workToken),
                EndpointOperationKind.MirrorSourceCheck or EndpointOperationKind.MirrorDestinationApply =>
                    await ProcessMirrorBatchAsync(endpointJobsFolder, request, workingPath, pathPolicy, workToken),
                EndpointOperationKind.CancelOperation =>
                    await ProcessCancelAsync(endpointJobsFolder, request, workingPath, cancellationToken),
                _ => await RejectUnsupportedAsync(endpointJobsFolder, request, workingPath, cancellationToken)
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
                                                 Volatile.Read(ref observedStop) is not null)
        {
            return await SettleOperatorControlAsync(endpointJobsFolder, workingPath, request, observedStop!, pathPolicy, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (IOException ex) when (request.OperationKind is
            EndpointOperationKind.DestinationVerifyFinalize or EndpointOperationKind.DestinationVerifyFinalizeBatch or
            EndpointOperationKind.MirrorDestinationApply)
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

    private bool OverlapsWorkSpool(string root, string spool)
    {
        var physicalRoot = PathAllowlist.Normalize(_fs.ResolveStorageLocation(root).CanonicalPath);
        var physicalSpool = PathAllowlist.Normalize(_fs.ResolveStorageLocation(spool).CanonicalPath);
        return PathAllowlist.Contains(physicalSpool, physicalRoot) || PathAllowlist.Contains(physicalRoot, physicalSpool);
    }

    private async Task<ProcessOutcome> SettleOperatorControlAsync(
        string jobsRoot, string workingPath, EndpointWorkRequest request, EndpointWorkRequest control,
        IPathAllowlist pathPolicy, CancellationToken cancellationToken)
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
                try
                {
                    var state = await _evidence.ReadAsync(jobsRoot, request, item, cancellationToken);
                    rows.Add(await SettleCancelledRowAsync(jobsRoot, request, item, state, pathPolicy, cancellationToken));
                }
                catch (InvalidDataException ex)
                {
                    rows.Add(RejectedItem(item, ex.Message, EndpointFailureKind.InvalidOrUntrustedResponse));
                }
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

    // Cancel prevents new writes. A previously issued rename must still be reconciled before the row can settle.
    private async Task<EndpointWorkResultItem> SettleCancelledRowAsync(
        string jobsRoot, EndpointWorkRequest request, EndpointWorkItem item, EndpointWorkItemState? state,
        IPathAllowlist pathPolicy, CancellationToken cancellationToken)
    {
        if (EndpointItemEvidence.Terminal(item, state) is { } terminal)
            return terminal;

        if (state?.LockedSinceUtc is not null && Expired(state, _clock.UtcNow))
            return FailedItem(item, $"Expired file lock. {state.LastFailureMessage}", EndpointFailureKind.FileLocked, null, null);

        if (request.OperationKind == EndpointOperationKind.MirrorDestinationApply)
        {
            try
            {
                if (await _mirror.ObserveInterruptedAsync(jobsRoot, request, item, pathPolicy, cancellationToken) is { } mirrorResult)
                    return MirrorResultRow(item, mirrorResult);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                return RejectedItem(item, ex.Message, EndpointFailureKind.FinalizationAmbiguous);
            }
        }

        if (request.OperationKind == EndpointOperationKind.DestinationVerifyFinalizeBatch)
        {
            var work = ItemRequest(request, item);
            var intent = await _finalization.ReadAsync(jobsRoot, work, item.ActionId, cancellationToken);
            if (intent is not null)
            {
                if (DestinationPathProblem(request, item, pathPolicy) is { } problem)
                    return RejectedItem(item, problem, EndpointFailureKind.PathPolicyRejected);

                if (request.ExpectedSyncRoot is not null)
                {
                    try
                    {
                        EndpointSyncRoot.CheckLocalItemPath(request, item, item.DestinationPath!);
                        EndpointSyncRoot.Require(_fs, request, pathPolicy, mustBePresent: true);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        return RejectedItem(item, ex.Message, EndpointFailureKind.FinalizationAmbiguous);
                    }
                }

                if (item.SourceProofPath is not null)
                {
                    var proof = await _artifacts.TryReadSourceProofAsync(item.SourceProofPath, cancellationToken);
                    if (proof is null || !EndpointItemEvidence.SourceProofMatches(request, item, proof))
                        return RejectedItem(item, "A pending rename could not be reconciled without its source proof.",
                            EndpointFailureKind.FinalizationAmbiguous);
                    item = BindSourceProof(item, proof);
                    work = ItemRequest(request, item);
                }

                var attempt = state?.AttemptCount ?? 0;
                var recovered = await _finalization.RecoverAsync(intent, work, item.ActionId, attempt, cancellationToken);
                if (recovered is not null)
                {
                    if (recovered.Error is { } error)
                        return RejectedItem(item, error, EndpointFailureKind.FinalizationAmbiguous);

                    var result = SucceededItem(item, EndpointWorkInterruption.RecoveredRenameBeforeCancellation,
                        item.ExpectedChecksum, item.ExpectedChecksum, item.ExpectedChecksumAlgorithm, item.ExpectedSizeBytes)
                        with { VerifiedCopyRoots = intent.VerifiedCopyRoots };
                    await WriteItemStateAsync(jobsRoot, request, item, EndpointWorkItemStatus.Succeeded, attempt,
                        CancellationToken.None, sourceProofPath: item.SourceProofPath, result: result);
                    await _finalization.TryReleaseDisplacedFileAsync(jobsRoot, work, item.ActionId);
                    return result with { AttemptCount = attempt };
                }
            }
        }

        return CancelledItem(item, "Operator cancellation acknowledged before another file was started.");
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

    private async Task<ProcessOutcome> ProcessPreparationAsync(
        string jobsRoot, EndpointWorkRequest request, string workingPath, IPathAllowlist pathPolicy, CancellationToken ct)
    {
        if (!pathPolicy.IsAllowed(request.RootPath!))
        {
            return await RejectAsync(jobsRoot, request, workingPath, "Root path is outside endpoint path policy.",
                EndpointFailureKind.PathPolicyRejected, ct);
        }

        var work = new EndpointVolumeWorkItem(request.OperationId, request.OperationKind, request.RootPath!,
            EndpointPreparationWork.LaneFor(request));
        return await _volumeScheduler.RunYieldingAsync(work, async (scheduledToken, yieldLane) =>
        {
            var result = await _preparation.ExecuteAsync(jobsRoot, request, scheduledToken, yieldLane);
            if (result is null)
            {
                return await FailAsync(jobsRoot, request, workingPath,
                    "Root path was missing and cannot be treated as empty.",
                    actualChecksum: null, actualSize: null, movePayload: false, scheduledToken);
            }

            await RecordResultAsync(jobsRoot, request.OperationId, request.EndpointId, EndpointOperationStatus.Succeeded,
                result.Message, failed: false, failureKind: null, cancellationToken: scheduledToken,
                manifestPath: result.ManifestPath, fileCount: result.Summary.FileCount,
                errorCount: result.Summary.ErrorCount, totalBytes: result.Summary.TotalBytes);
            MoveRequestToTerminalFolder(jobsRoot, workingPath, request.OperationId, failed: false);
            var outcomeMessage = request.OperationKind == EndpointOperationKind.FileStats ? "File stats complete." : result.Message;
            return new ProcessOutcome(EndpointOperationStatus.Succeeded, null, request.OperationId.Value, outcomeMessage);
        }, ct);
    }

    private Task<T> RunScheduledAsync<T>(
        EndpointWorkRequest request,
        string localPath,
        EndpointVolumeWorkLaneKind laneKind,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken) =>
        _volumeScheduler.RunAsync(
            new EndpointVolumeWorkItem(request.OperationId, request.OperationKind, localPath, laneKind),
            work,
            cancellationToken);

    private async Task<ProcessOutcome> ProcessSourceTransferAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        return await RunSingleWithLocksAsync(
            endpointJobsFolder, workingPath, request, request.SourcePath!, pathPolicy,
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
        var locks = new LockPass(_clock);
        var timing = GetTiming(request);
        timing.BeginPass(seed: null);
        var items = new List<EndpointWorkResultItem>(request.Items!.Count);
        foreach (var item in locks.Interleave(request.Items!))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await IsAuthorizedCancelRequestedAsync(endpointJobsFolder, request, cancellationToken))
            {
                locks.Pending.Clear();
                items.Add(CancelledItem(item, "Endpoint cancellation request was observed before source transfer."));
                AddCancelledItemsForRemaining(request.Items!, items, "Endpoint cancellation request was observed before source transfer.");
                break;
            }

            var result = await ProcessSourceTransferItemWithStateAsync(
                endpointJobsFolder,
                request,
                item,
                items,
                locks,
                pathPolicy,
                cancellationToken);
            if (result is null)
            {
                if (locks.IsWaiting(item))
                    continue;
                const string message = "Source transfer is waiting for storage.";
                await WriteBatchProgressAsync(endpointJobsFolder, request, items, message, cancellationToken);
                ReleaseRequestToIncoming(endpointJobsFolder, workingPath, request.OperationId);
                return new ProcessOutcome(EndpointOperationStatus.Running, request.RunId, request.OperationId.Value, message);
            }
            RefreshLockNotice(request, locks);
            items.Add(result);
            timing.RecordOutcome(item.ExpectedSizeBytes ?? 0, result.Status == EndpointOperationStatus.Succeeded);
            await WriteBatchProgressAsync(
                endpointJobsFolder,
                request,
                items,
                "Source transfer batch progress.",
                cancellationToken);
        }

        if (locks.Pending.Count > 0)
            return await YieldLocksAsync(endpointJobsFolder, workingPath, request, locks, items.Count, cancellationToken);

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
        return await RunSingleWithLocksAsync(
            endpointJobsFolder, workingPath, request, request.DestinationPath!, pathPolicy,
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
        await _finalization.TryReleaseDisplacedFileAsync(endpointJobsFolder, request, null);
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
        var locks = new LockPass(_clock);
        var blockedIndex = -1;
        var settled = first;
        var waitingForSource = false;
        var cancelled = false;
        var index = first - 1;
        foreach (var item in locks.Interleave(all.Skip(first)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await IsAuthorizedCancelRequestedAsync(endpointJobsFolder, request, cancellationToken))
            {
                cancelled = true;
                break;
            }

            if (!locks.RetryingDuringWork)
                index++;
            var result = await ProcessDestinationVerifyFinalizeItemWithStateAsync(
                endpointJobsFolder,
                request,
                item,
                newOutcomes,
                sourceFailures,
                locks,
                pathPolicy,
                cancellationToken);
            if (result is null)
            {
                if (blockedIndex < 0)
                {
                    blockedIndex = index;
                    if (cursor is null || index != first)
                    {
                        // Only the contiguous prefix is safe to skip after restart.
                        await _artifacts.WriteDestinationCursorAsync(
                            new(request.OperationId.Value, request.Authorization?.Signature, index, timing.Tally()),
                            cursorPath, cancellationToken);
                        if (locks.Pending.Count == 0)
                            await WriteProgressAsync(endpointJobsFolder, request, EndpointOperationStatus.Running,
                                index + 1, cancellationToken, filesDiscovered: all.Count, filesProcessed: index,
                                currentActionId: item.ActionId, currentPath: item.RelativePath,
                                items: newOutcomes, message: "Destination batch is waiting for source proof.");
                    }
                }
                if (locks.IsWaiting(item))
                    continue;
                waitingForSource = true;
                // A parked source can publish later proofs out of order. An ordinary
                // sequential source still stops the cursor without scanning the tail.
                if (sourceFailures.SourceDeferred)
                    continue;
                break;
            }

            RefreshLockNotice(request, locks);
            newOutcomes.Add(result);
            timing.RecordOutcome(item.ExpectedSizeBytes ?? 0, result.Status == EndpointOperationStatus.Succeeded);
            if (newOutcomes.Count >= BatchProgressResultWindowSize)
                newOutcomes.RemoveRange(0, BatchProgressResultWindowSize / 2);
            await WriteBatchProgressAsync(endpointJobsFolder, request, newOutcomes,
                "Destination verification and finalization batch progress.", cancellationToken, filesProcessed: ++settled);
        }

        if (!cancelled && locks.Pending.Count > 0)
            return await YieldLocksAsync(endpointJobsFolder, workingPath, request, locks, settled,
                cancellationToken, waitingForSource);
        if (!cancelled && waitingForSource)
        {
            _lockNotices.TryRemove(request.OperationId, out _);
            ReleaseRequestToIncoming(endpointJobsFolder, workingPath, request.OperationId);
            return new ProcessOutcome(EndpointOperationStatus.Running, request.RunId, request.OperationId.Value,
                "Destination batch is waiting for source proof.");
        }

        var items = new List<EndpointWorkResultItem>(all.Count);
        foreach (var item in all)
        {
            var state = await _evidence.ReadAsync(endpointJobsFolder, request, item, cancellationToken);
            if (EndpointItemEvidence.Terminal(item, state) is { } terminal)
            {
                items.Add(terminal);
            }
            else if (cancelled)
            {
                items.Add(await SettleCancelledRowAsync(endpointJobsFolder, request, item, state, pathPolicy, cancellationToken));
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
        LockPass locks,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        var proofPath = SourceProofPath(endpointJobsFolder, request, item);
        var state = await _evidence.ReadAsync(endpointJobsFolder, request, item, cancellationToken);
        if (EndpointItemEvidence.Terminal(item, state) is { } terminal)
            return terminal;
        if (Parked(locks, item, state))
            return null;
        if (state is null or { Status: EndpointWorkItemStatus.StagingPayload } || state.LockedSinceUtc is not null)
        {
            // Proof publication transfers ownership to the receiver, even before our state write.
            var proof = await _artifacts.TryReadSourceProofAsync(proofPath, cancellationToken);
            if (proof is not null)
            {
                if (!EndpointItemEvidence.SourceProofMatches(request, item, proof))
                    throw new InvalidDataException("A published source proof conflicts with this transfer.");
                var recovered = SucceededItemFromProof(item, proof, "Source payload already staged.");
                await WriteItemStateAsync(endpointJobsFolder, request, item, EndpointWorkItemStatus.Succeeded,
                    state?.AttemptCount ?? 0, cancellationToken, proofPath, recovered);
                return recovered with { AttemptCount = state?.AttemptCount ?? 0 };
            }
        }

        if (state?.RetryAfterUtc is { } retryAt && retryAt > _clock.UtcNow)
        {
            _storageRetryAt[request.OperationId] = retryAt;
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
                storageRetryCount: storageRetryCount, lockedSinceUtc: state?.LockedSinceUtc);

            EndpointWorkResultItem result;
            try
            {
                result = await ProcessSourceTransferItemAsync(
                    endpointJobsFolder, request, item, completedBatchItems, pathPolicy,
                    locks.RetryingDuringWork ? null : state, cancellationToken);
            }
            catch (Exception ex) when (Locked(ex))
            {
                await ParkAsync(endpointJobsFolder, request, item, state, attemptCount, proofPath, locks, ex, cancellationToken);
                return null;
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
                    storageRetryCount: exponent + 1, retryAfterUtc: nextRetry, lockedSinceUtc: state?.LockedSinceUtc);
                _storageRetryAt[request.OperationId] = nextRetry;
                return null;
            }

            if (result.Status == EndpointOperationStatus.Succeeded)
            {
                try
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
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The handoff may already be visible. Re-read proof before any further staging.
                    _storageRetryAt[request.OperationId] = _clock.UtcNow.AddSeconds(1);
                    return null;
                }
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
        EndpointWorkItemState? previous,
        CancellationToken cancellationToken)
    {
        ThrowIfLockExpired(previous, item);
        if (!pathPolicy.IsAllowed(item.SourcePath!))
            return RejectedItem(item, "Source path is outside endpoint path policy.", EndpointFailureKind.PathPolicyRejected);
        var twoWay = request.ExpectedSyncRoot is not null;
        if (twoWay)
        {
            if (request.OperationId != TwoWayOperations.Copy(request.RunId!, item.SourceSide!.Value, onSource: true))
                return RejectedItem(item, "Source copy operation does not match the approved direction.", EndpointFailureKind.InvalidOrUntrustedResponse);
            EndpointSyncRoot.CheckLocalItemPath(request, item, item.SourcePath!);
        }

        var stagingRoot = ExpectedStagingRoot(request, item.DestinationPath!);
        if (!new PathAllowlist([stagingRoot]).IsAllowed(item.StagedPayloadPath!))
        {
            return RejectedItem(
                item,
                $"Staged payload is outside expected staging root '{stagingRoot}'.",
                EndpointFailureKind.PathPolicyRejected);
        }

        if (pathPolicy.RestrictedModeEnabled && !pathPolicy.IsAllowed(item.StagedPayloadPath!))
            return RejectedItem(item, "Staged payload is outside endpoint path policy.", EndpointFailureKind.PathPolicyRejected);

        return await RunScheduledAsync(
            request,
            item.SourcePath!,
            EndpointVolumeWorkLaneKind.ContentHash,
            async scheduledToken =>
            {
                // Acquisition of the volume lane can outlast the remaining lock window.
                ThrowIfLockExpired(previous, item);
                EndpointSyncRoot.Require(_fs, request, pathPolicy, mustBePresent: true);
                using var sourcePin = twoWay ? EndpointSyncRoot.FileSystem(_fs).PinSyncFile(item.SourcePath!) : null;
                using var observedPin = TryObserveOneWayCopyRoot(request, item, pathPolicy, onSource: true, out var observedRoot);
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
                    copy.SizeBytes) with { SourceRootObservation = observedRoot };
            },
            cancellationToken);
    }

    private async Task<EndpointWorkResultItem?> ProcessDestinationVerifyFinalizeItemWithStateAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        EndpointWorkItem item,
        IReadOnlyList<EndpointWorkResultItem> completedBatchItems,
        EndpointSourceFailureReader sourceFailures,
        LockPass locks,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        var state = await _evidence.ReadAsync(endpointJobsFolder, request, item, cancellationToken);
        if (EndpointItemEvidence.Terminal(item, state) is { } terminal)
            return terminal;
        if (Parked(locks, item, state))
            return null;

        ObservedSyncRoot? sourceRoot = null;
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
                    sourceProofPath: item.SourceProofPath, lockedSinceUtc: state?.LockedSinceUtc);
                return null;
            }

            if (!EndpointItemEvidence.SourceProofMatches(request, item, proof))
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

            item = BindSourceProof(item, proof);
            sourceRoot = proof.SourceRootObservation;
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
                sourceProofPath: item.SourceProofPath, lockedSinceUtc: state?.LockedSinceUtc);

            EndpointWorkResultItem result;
            try
            {
                result = await ProcessDestinationVerifyFinalizeItemAsync(endpointJobsFolder, request, item,
                    completedBatchItems, attemptCount, pathPolicy, sourceRoot,
                    locks.RetryingDuringWork ? null : state, cancellationToken);
            }
            catch (Exception ex) when (Locked(ex))
            {
                await ParkAsync(endpointJobsFolder, request, item, state, attemptCount, item.SourceProofPath,
                    locks, ex, cancellationToken);
                return null;
            }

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
                await _finalization.TryReleaseDisplacedFileAsync(endpointJobsFolder, ItemRequest(request, item), item.ActionId);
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
            if (result.FailureKind == EndpointFailureKind.PayloadVerificationFailed)
            {
                // Commit the cause before moving bytes. Restart must not retry a consumed stage.
                result = result with { AttemptCount = attemptCount, FailedPayloadPath = item.StagedPayloadPath };
                await WriteItemStateAsync(endpointJobsFolder, request, item, EndpointWorkItemStatus.DestinationVerificationFailed,
                    attemptCount, CancellationToken.None, item.SourceProofPath, result);
                result = PreserveMismatch(endpointJobsFolder, request.OperationId, item, result);
                await WriteItemStateAsync(endpointJobsFolder, request, item, EndpointWorkItemStatus.DestinationVerificationFailed,
                    attemptCount, CancellationToken.None, item.SourceProofPath, result);
                return result;
            }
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
        ObservedSyncRoot? sourceRoot,
        EndpointWorkItemState? previous,
        CancellationToken cancellationToken)
    {
        ThrowIfLockExpired(previous, item);
        if (DestinationPathProblem(request, item, pathPolicy) is { } pathProblem)
            return RejectedItem(item, pathProblem, EndpointFailureKind.PathPolicyRejected);
        var twoWay = request.ExpectedSyncRoot is not null;
        if (twoWay)
        {
            if (request.OperationId != TwoWayOperations.Copy(request.RunId!, item.SourceSide!.Value, onSource: false))
                return RejectedItem(item, "Destination copy operation does not match the approved direction.", EndpointFailureKind.InvalidOrUntrustedResponse);
            EndpointSyncRoot.CheckLocalItemPath(request, item, item.DestinationPath!);
        }

        return await RunScheduledAsync(
            request,
            item.DestinationPath!,
            EndpointVolumeWorkLaneKind.ContentHash,
            async scheduledToken =>
            {
                // Acquisition of the volume lane can outlast the remaining lock window.
                ThrowIfLockExpired(previous, item);
                using var rootPin = twoWay ? EndpointSyncRoot.FileSystem(_fs).PinMirrorDirectory(request.RootPath!) : null;
                EndpointSyncRoot.Require(_fs, request, pathPolicy, mustBePresent: true);
                using var parentPin = twoWay ? EndpointSyncRoot.FileSystem(_fs)
                    .PinMirrorDirectory(Path.GetDirectoryName(item.DestinationPath!)!) : null;
                var timing = StartTiming(request, item);
                var work = ItemRequest(request, item);
                var intent = await _finalization.ReadAsync(endpointJobsFolder, work, item.ActionId, scheduledToken);
                var recovered = await _finalization.RecoverAsync(intent, work, item.ActionId, attemptCount, scheduledToken);
                if (recovered is not null)
                {
                    return recovered.Error is { } problem
                        ? RejectedItem(item, problem, EndpointFailureKind.FinalizationAmbiguous)
                        : SucceededItem(item, EndpointWorkInterruption.RecoveredRename, item.ExpectedChecksum,
                            item.ExpectedChecksum, item.ExpectedChecksumAlgorithm, item.ExpectedSizeBytes)
                            with { VerifiedCopyRoots = intent?.VerifiedCopyRoots };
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
                return FailedItem(item, "Staged payload size did not match expected size.",
                    EndpointFailureKind.PayloadVerificationFailed, null, stagedMeta.SizeBytes);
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
                return FailedItem(item, hash.Status == FileStatus.Ok
                    ? "Endpoint-local hash did not match expected."
                    : "Staged payload was unstable during endpoint-local hash.",
                    EndpointFailureKind.PayloadVerificationFailed, hash.Hash, stagedMeta.SizeBytes);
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

                ObservedSyncRoot? destinationRoot = null;
                using var observedPin = sourceRoot is null ? null :
                    TryObserveOneWayCopyRoot(request, item, pathPolicy, onSource: false, out destinationRoot);
                VerifiedCopyRoots? copyRoots = sourceRoot is null || destinationRoot is null ? null : item.SourceSide == EndpointSide.Left
                    ? new(sourceRoot, destinationRoot) : new(destinationRoot, sourceRoot);
                var commitError = await _finalization.CommitAsync(endpointJobsFolder, work, item.ActionId,
                    attemptCount, verifiedIdentity, stagedMeta, intent, pathPolicy, scheduledToken, copyRoots);
                if (commitError is not null)
                    return RejectedItem(item, commitError, EndpointFailureKind.FinalizationAmbiguous);

                timing.Finish();
                return SucceededItem(
                    item,
                    "Destination payload verified and finalized.",
                    item.ExpectedChecksum,
                    hash.Hash,
                    item.ExpectedChecksumAlgorithm,
                    stagedMeta.SizeBytes) with { VerifiedCopyRoots = copyRoots };
            },
            cancellationToken);
    }

    // Keep the observed directory pinned through the I/O that attests to the copied version.
    private IDisposable? TryObserveOneWayCopyRoot(EndpointWorkRequest request, EndpointWorkItem item,
        IPathAllowlist pathPolicy, bool onSource, out ObservedSyncRoot? observedRoot)
    {
        observedRoot = null;
        if (request.ExpectedSyncRoot is not null || request.RootPath is not { } root ||
            _fs is not IMirrorFileSystem fs || !pathPolicy.IsAllowed(root))
            return null;

        IDisposable? pin = null;
        try
        {
            var path = onSource ? item.SourcePath! : item.DestinationPath!;
            EndpointSyncRoot.CheckLocalItemPath(request, item, path);
            pin = onSource ? fs.PinSyncFile(path) : fs.PinMirrorDirectory(Path.GetDirectoryName(path)!);
            var observed = fs.ObserveSyncRoot(root);
            if (observed.Present && !string.IsNullOrWhiteSpace(observed.DirectoryIdentity))
            {
                observedRoot = observed;
                return pin;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            // A copy without a root observation is still verifiable, with no deletion evidence.
        }
        pin?.Dispose();
        return null;
    }

    private string ExpectedStagingRoot(EndpointWorkRequest request, string destinationPath) =>
        DestinationVolumeStagingPaths.ResolveStagingRoot(destinationPath,
            _options.StagingRoots.GetConfiguredRoot(request.DestinationEndpointId?.Value), _fs);

    private string? DestinationPathProblem(EndpointWorkRequest request, EndpointWorkItem item, IPathAllowlist policy)
    {
        if (!policy.IsAllowed(item.DestinationPath!))
            return "Destination path is outside endpoint path policy.";

        var stagingRoot = ExpectedStagingRoot(request, item.DestinationPath!);
        if (!new PathAllowlist([stagingRoot]).IsAllowed(item.StagedPayloadPath!))
            return $"Staged payload is outside expected staging root '{stagingRoot}'.";

        return policy.RestrictedModeEnabled && !policy.IsAllowed(item.StagedPayloadPath!)
            ? "Staged payload is outside endpoint path policy."
            : null;
    }

    private static EndpointWorkItem BindSourceProof(EndpointWorkItem item, EndpointSourceProof proof) => item with
    {
        ExpectedSizeBytes = proof.FinalSizeBytes,
        ExpectedChecksum = proof.Checksum,
        ExpectedChecksumAlgorithm = proof.ChecksumAlgorithm,
        FinalizationMode = proof.FinalizationMode
    };

    private async Task<ProcessOutcome> CompleteBatchAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        IReadOnlyList<EndpointWorkResultItem> items,
        string successMessage,
        CancellationToken cancellationToken)
    {
        if (request.OperationKind == EndpointOperationKind.SourceTransferBatch &&
            items.Where((row, i) => row.ActionId != request.Items![i].ActionId).Any())
        {
            var results = items.ToDictionary(row => row.ActionId, StringComparer.Ordinal);
            items = request.Items!.Select(item => results[item.ActionId]).ToArray();
        }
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

    private async Task<EndpointWorkItemState> WriteItemStateAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        EndpointWorkItem item,
        EndpointWorkItemStatus status,
        int attemptCount,
        CancellationToken cancellationToken,
        string? sourceProofPath = null,
        EndpointWorkResultItem? result = null,
        int storageRetryCount = 0,
        DateTimeOffset? retryAfterUtc = null,
        DateTimeOffset? lockedSinceUtc = null)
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
            LockedSinceUtc = lockedSinceUtc,
            LastFailureKind = result?.Status is EndpointOperationStatus.Failed or EndpointOperationStatus.Rejected
                ? result.FailureKind
                : null,
            LastFailureMessage = result?.Status is EndpointOperationStatus.Failed or EndpointOperationStatus.Rejected
                ? result.Message
                : null,
            CompletionMessage = status == EndpointWorkItemStatus.Succeeded &&
                (request.OperationKind == EndpointOperationKind.MirrorDestinationApply ||
                 EndpointWorkInterruption.IsRecoveredRename(result?.Message)) ? result?.Message : null,
            SourceProofPath = sourceProofPath,
            StagedPayloadPath = result?.StagedPayloadPath ?? item.StagedPayloadPath,
            FailedPayloadPath = result?.FailedPayloadPath,
            FinalDestinationPath = result?.DestinationPath ?? item.DestinationPath,
            ExpectedChecksum = expectedChecksum,
            ActualChecksum = actualChecksum,
            ChecksumAlgorithm = checksumAlgorithm,
            FinalSizeBytes = result?.FinalSizeBytes,
            VerifiedCopyRoots = result?.VerifiedCopyRoots,
            UpdatedAt = _clock.UtcNow
        };
        await _artifacts.WriteItemStateAsync(state, ItemStatePath(endpointJobsFolder, request, item), cancellationToken);
        return state;
    }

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
            CreatedAt = _clock.UtcNow,
            SourceRootObservation = result.SourceRootObservation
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
        var known = completedItems.Select(row => row.ActionId).ToHashSet(StringComparer.Ordinal);
        foreach (var item in allItems)
            if (!known.Contains(item.ActionId))
                completedItems.Add(CancelledItem(item, message));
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
            ExpectedDestinationLastModifiedUtc = item.ExpectedDestinationLastModifiedUtc,
            ExpectedDestinationChecksum = item.ExpectedDestinationChecksum
        };

    private EndpointWorkResultItem PreserveMismatch(string root, EndpointOperationId operation,
        EndpointWorkItem item, EndpointWorkResultItem result)
    {
        var failed = EndpointItemEvidence.FailedPath(root, operation, item.ActionId);
        try
        {
            _fs.EnsureDirectoryFor(failed);
            _fs.PreserveFailedEndpointPayload(item.StagedPayloadPath!, failed);
            // Restricted endpoints deliberately retain the original stage.
            if (!_fs.FileExists(item.StagedPayloadPath!) && _fs.FileExists(failed))
                return result with { FailedPayloadPath = failed };
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return result with { Message = $"{result.Message} Could not relocate the failed payload. {ex.Message}" };
        }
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
                FileWait = _lockNotices.GetValueOrDefault(request.OperationId),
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

    // Coalesces byte updates before publishing endpoint progress artifacts.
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

    // Captures endpoint byte progress at one observation so readers can compare it with later state.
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
        _storageRetryAt.TryRemove(operationId, out _);
        _lockNotices.TryRemove(operationId, out _);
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
        foreach (var (operation, retry) in _deferredClaims)
        {
            if (_activeClaims.ContainsKey(operation) || retry.Due > _clock.UtcNow)
                continue;
            if (retry.WorkingPath is not null)
                return retry.WorkingPath;
            _deferredClaims.TryRemove(new(operation, retry));
        }
        if (!_fs.DirectoryExists(incomingDir))
            return null;
        foreach (var path in _fs.EnumerateFiles(incomingDir, "*.endpoint-work.json"))
        {
            var operation = OperationIdFromRequestPath(path);
            // An operation can be requeued before its watcher and control acknowledgement have drained.
            if (_activeClaims.ContainsKey(operation) || _deferredClaims.ContainsKey(operation))
                continue;

            var control = await _operatorControl.ReadAsync(jobsRoot, operation, endpoint, cancellationToken);
            if (control?.ControlMode == JobControlMode.Pause && _artifacts.ResultExists(
                    EndpointJobLayout.CompletedEndpointWorkResultPath(jobsRoot, control.OperationId.Value)))
                continue;
            if (control?.ControlMode is not (JobControlMode.Pause or JobControlMode.Cancel) &&
                _storageRetryAt.TryGetValue(operation, out var retryAt) && retryAt > _clock.UtcNow)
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

    private static bool IsProgressArtifactAccessError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException;
}
