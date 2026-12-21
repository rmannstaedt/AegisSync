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
    private readonly EndpointPayloadAccess _payload;
    private readonly EndpointTransferRetries _retries = new();
    private readonly EndpointPreparationWork _preparation;
    private readonly IEndpointWorkArtifactStore _artifacts;
    private readonly IEndpointWorkTrustService _trustService;
    private readonly EndpointItemEvidence _evidence;
    private readonly IClock _clock;
    private readonly EndpointPayloadPaths _payloadPaths;
    private readonly IEndpointVolumeWorkScheduler _volumeScheduler;
    private readonly EndpointFinalization _finalization;
    private readonly EndpointMirrorWork _mirror;
    private readonly EndpointOperationControl _operatorControl;
    private readonly EndpointLaunchCoordinator _launch;
    private readonly TimeProvider _time;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, EndpointOperationTiming> _timings = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, long> _lastBatchProgress = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, Func<TimeSpan, CancellationToken, Task>> _activeClaims = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, (ProcessOutcome Result, DateTimeOffset Due)>
        _pendingJournalUpdates = new();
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
        _payload = new(fs, hashCalculator);
        _artifacts = artifacts;
        var staging = options?.StagingRoots ?? DestinationStagingRoots.Default;
        _payloadPaths = new EndpointPayloadPaths(staging, fs);
        _evidence = new(artifacts, fs, _payloadPaths, clock);
        _trustService = trustService;
        _clock = clock;
        _volumeScheduler = volumeScheduler ?? InlineEndpointVolumeWorkScheduler.Instance;
        _time = timeProvider ?? TimeProvider.System;
        _preparation = new EndpointPreparationWork(fs, scanService, artifacts, clock, _time);
        _finalization = new EndpointFinalization(fs, hashCalculator, artifacts, _payload);
        _mirror = new EndpointMirrorWork(fs, hashCalculator, artifacts, staging);
        _operatorControl = new EndpointOperationControl(fs, artifacts, trustService);
        _launch = new EndpointLaunchCoordinator(artifacts, clock, _time);
    }

    // Retain moved claims for a later poll. Startup recovery owns them after process loss.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId,
        (string? WorkingPath, DateTimeOffset Due)> _deferredClaims = new();

    public Task<ProcessOutcome?> ProcessOneAsync(
        string endpointJobsFolder,
        EndpointIdentity endpointId,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken = default) =>
        ProcessWithSlotAsync(endpointJobsFolder, endpointId, pathPolicy, Task.Delay, cancellationToken);

    public async Task<ProcessOutcome?> ProcessWithSlotAsync(string endpointJobsFolder, EndpointIdentity endpointId,
        IPathAllowlist pathPolicy, Func<TimeSpan, CancellationToken, Task> waitOutsideSlot, CancellationToken cancellationToken)
    {
        foreach (var (pending, update) in _pendingJournalUpdates)
        {
            if (update.Due > _clock.UtcNow || !_activeClaims.TryAdd(pending, waitOutsideSlot))
                continue;
            try
            {
                if (_pendingJournalUpdates.TryRemove(new(pending, update)))
                    return await FinishClaimAsync(endpointJobsFolder, pending, update.Result);
            }
            finally { _activeClaims.TryRemove(pending, out _); }
        }
        var incoming = EndpointJobLayout.Incoming(endpointJobsFolder);

        var requestPath = await FindFirstRequestAsync(endpointJobsFolder, incoming, endpointId, cancellationToken);
        if (requestPath is null)
            return null;

        var operationId = OperationIdFromRequestPath(requestPath);
        if (!_activeClaims.TryAdd(operationId, waitOutsideSlot))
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

        try
        {
            // A terminal result outranks the request, even if its move failed and the request later became unreadable.
            var outcome = await TrySettlePublishedResultAsync(endpointJobsFolder, workingPath, operationId, endpointId, cancellationToken)
                ?? await ProcessWorkingRequestAsync(endpointJobsFolder, workingPath, operationId, endpointId, pathPolicy, cancellationToken);
            return outcome is null ? null : await FinishClaimAsync(endpointJobsFolder, operationId, outcome);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _deferredClaims[operationId] = (workingPath, _clock.UtcNow.AddSeconds(1));
            return new ProcessOutcome(EndpointOperationStatus.Running, null, operationId.Value, ex.Message);
        }
    }

    private async Task<ProcessOutcome?> ProcessWorkingRequestAsync(string endpointJobsFolder, string workingPath,
        EndpointOperationId operationId, EndpointIdentity endpointId, IPathAllowlist pathPolicy, CancellationToken cancellationToken)
    {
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

        var outcome = await ExecuteClaimAsync(endpointJobsFolder, workingPath, request, pathPolicy, cancellationToken);
        if (outcome is not null && EndpointOperationStatusRules.IsTerminal(outcome.Status) &&
            _launch.RootWait(operationId) is not null)
            await WriteProgressAsync(endpointJobsFolder, request, outcome.Status, 1, CancellationToken.None,
                message: outcome.Message);
        return outcome;
    }

    private async Task<ProcessOutcome> FinishClaimAsync(string root, EndpointOperationId operation, ProcessOutcome outcome)
    {
        if (EndpointOperationStatusRules.IsTerminal(outcome.Status))
            _progressSequences.TryRemove(operation, out _);
        try
        {
            await _launch.UpdateAsync(root, operation, EndpointOperationStatusRules.IsTerminal(outcome.Status),
                pauseRevision: null, CancellationToken.None);
            return outcome;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The request has already moved. Retry the journal alone, retaining the current launch.
            _pendingJournalUpdates[operation] = (outcome, _clock.UtcNow.AddSeconds(1));
            return new ProcessOutcome(EndpointOperationStatus.Running, outcome.RunId, operation.Value, ex.Message);
        }
    }

    private async Task<ProcessOutcome?> ExecuteClaimAsync(string endpointJobsFolder, string workingPath,
        EndpointWorkRequest request, IPathAllowlist pathPolicy, CancellationToken cancellationToken)
    {
        var operationId = request.OperationId;
        var control = await _operatorControl.ObserveAsync(endpointJobsFolder, request, cancellationToken);
        var admission = await _launch.EnterAsync(endpointJobsFolder, request, control, cancellationToken);
        if (admission == EndpointAdmission.AcknowledgePause)
            return await AcknowledgePauseAsync(endpointJobsFolder, workingPath, request, control!, cancellationToken);
        if (admission == EndpointAdmission.Busy)
        {
            ReleaseRequestToIncoming(endpointJobsFolder, workingPath, operationId);
            _deferredClaims[operationId] = (null, _clock.UtcNow.AddSeconds(1));
            return null;
        }

        if (admission == EndpointAdmission.Expired)
            return await SettleExpiredRunAsync(endpointJobsFolder, request, workingPath, cancellationToken, control);

        using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tracking = _launch.TrackAsync(endpointJobsFolder, operationId, heartbeat.Token);
        try
        {
            return await ProcessAuthorizedAsync(endpointJobsFolder, workingPath, request, pathPolicy, cancellationToken);
        }
        finally
        {
            await heartbeat.CancelAsync();
            await tracking;
        }
    }

    private async Task<ProcessOutcome> ProcessAuthorizedAsync(string endpointJobsFolder, string workingPath,
        EndpointWorkRequest request, IPathAllowlist pathPolicy, CancellationToken cancellationToken)
    {
        using var watchStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var workStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        EndpointWorkRequest? observedStop = null;
        var watch = Task.CompletedTask;
        if (_launch.RootWait(request.OperationId) is not null)
            await RestoreProgressSequenceAsync(endpointJobsFolder, request, cancellationToken);
        else if (request.OperationKind is not (EndpointOperationKind.SourceTransferBatch or EndpointOperationKind.DestinationVerifyFinalizeBatch))
            await WriteProgressAsync(endpointJobsFolder, request, EndpointOperationStatus.Running,
                sequence: 1, cancellationToken: cancellationToken);

        try
        {
            if (ObservesOperatorControl(request))
            {
                var control = await _operatorControl.ObserveAsync(endpointJobsFolder, request, cancellationToken);
                if (control is not null && EndpointOperationControl.StopsWork(control, request))
                    observedStop = control;
                else
                    watch = _operatorControl.WatchAsync(endpointJobsFolder, request, stopping =>
                    {
                        Volatile.Write(ref observedStop, stopping);
                        workStop.Cancel();
                    }, watchStop.Token);
            }
            RequireRootWindow(request);
            // Only receiving operations may need to inspect a pending mutation during cancellation.
            if (Volatile.Read(ref observedStop) is { } stop &&
                (stop.ControlMode == JobControlMode.Pause || !MayHavePendingMutation(request)))
                return await SettleOperatorControlAsync(endpointJobsFolder, workingPath, request, stop, pathPolicy, cancellationToken);

            var allowed = RootAllowed(endpointJobsFolder, request, pathPolicy);
            RequireRootWindow(request);
            const string outside = "The reviewed root is outside endpoint path policy or overlaps endpoint work artifacts.";
            if (Volatile.Read(ref observedStop) is { } stopping)
                return await SettleOperatorControlAsync(endpointJobsFolder, workingPath, request, stopping,
                    pathPolicy, cancellationToken, allowed ? null : outside);
            if (!allowed)
                return await RejectAsync(endpointJobsFolder, request, workingPath, outside,
                    EndpointFailureKind.PathPolicyRejected, cancellationToken);
            var workToken = workStop.Token;
            if (!request.TrackSyncRoot && request.OperationKind != EndpointOperationKind.MirrorSourceCheck)
                await RootOpenedAsync(endpointJobsFolder, request, workToken);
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
        catch (RootUnavailable ex)
        {
            if (Volatile.Read(ref observedStop) is { } stop)
                return await SettleOperatorControlAsync(endpointJobsFolder, workingPath, request, stop, pathPolicy, cancellationToken);
            if (request.OperationKind != EndpointOperationKind.MirrorSourceCheck)
                return await FailAsync(endpointJobsFolder, request, workingPath, ex.Message,
                    actualChecksum: null, actualSize: null, movePayload: false, cancellationToken);
            return await RejectAsync(endpointJobsFolder, request, workingPath,
                $"Cannot verify Mirror source root '{request.RootPath}'. {ex.Message}",
                EndpointFailureKind.EndpointReturnedError, cancellationToken);
        }
        catch (RootBlocked ex)
        {
            return await ParkRootAsync(endpointJobsFolder, workingPath, request, ex.InnerException!,
                pathPolicy, Volatile.Read(ref observedStop), cancellationToken);
        }
        catch (EndpointLaunchCoordinator.RecoveryExpiredException)
        {
            return await SettleExpiredRunAsync(endpointJobsFolder, request, workingPath, cancellationToken,
                Volatile.Read(ref observedStop));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
                                                 Volatile.Read(ref observedStop) is not null)
        {
            return await SettleOperatorControlAsync(endpointJobsFolder, workingPath, request, observedStop!, pathPolicy, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A rename, result or control acknowledgement may already have committed.
            // Keep the working claim and reconcile before attempting any payload work.
            throw;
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

    private static bool ObservesOperatorControl(EndpointWorkRequest request) =>
        request.OperationKind is EndpointOperationKind.SourceTransferBatch or
            EndpointOperationKind.DestinationVerifyFinalizeBatch or EndpointOperationKind.EnumerateAndHash or
            EndpointOperationKind.MirrorSourceCheck or EndpointOperationKind.MirrorDestinationApply;

    private static bool MayHavePendingMutation(EndpointWorkRequest request) =>
        request.OperationKind is EndpointOperationKind.MirrorDestinationApply or EndpointOperationKind.DestinationVerifyFinalizeBatch;

    private async Task<ProcessOutcome> SettleOperatorControlAsync(
        string jobsRoot, string workingPath, EndpointWorkRequest request, EndpointWorkRequest control,
        IPathAllowlist pathPolicy, CancellationToken cancellationToken, string? rootProblem = null)
    {
        ProcessOutcome outcome;
        if (control.ControlMode == JobControlMode.Cancel &&
            await TrySettlePublishedResultAsync(jobsRoot, workingPath, request.OperationId, request.EndpointId, cancellationToken) is { } existing)
            return existing;

        if (control.ControlMode == JobControlMode.Cancel && request.OperationKind == EndpointOperationKind.EnumerateAndHash)
        {
            const string message = "Endpoint preparation cancellation acknowledged.";
            await RecordResultAsync(jobsRoot, request.OperationId, request.EndpointId, EndpointOperationStatus.Cancelled,
                message, failed: false, failureKind: null, cancellationToken);
            MoveRequestToTerminalFolder(jobsRoot, workingPath, request.OperationId, failed: false);
            outcome = new ProcessOutcome(EndpointOperationStatus.Cancelled, request.RunId, request.OperationId.Value, message);
        }
        else if (control.ControlMode == JobControlMode.Cancel && rootProblem is not null && MayHavePendingMutation(request))
        {
            outcome = await SettleFromJournalAsync(jobsRoot, request, workingPath, cancellationToken,
                $"Cancellation stopped further work. Root unavailable, outcome unconfirmed. {rootProblem}",
                EndpointFailureKind.FinalizationAmbiguous);
        }
        else if (control.ControlMode == JobControlMode.Cancel)
        {
            outcome = await SettleCancelledBatchAsync(jobsRoot, request, workingPath, pathPolicy, cancellationToken);
        }
        else
        {
            await _launch.UpdateAsync(jobsRoot, request.OperationId, stopped: false, control.ControlRevision, cancellationToken);
            return await AcknowledgePauseAsync(jobsRoot, workingPath, request, control, cancellationToken);
        }

        await RecordResultAsync(jobsRoot, control.OperationId, control.EndpointId, EndpointOperationStatus.Succeeded,
            outcome.Message, failed: false, failureKind: null, cancellationToken);
        return outcome;
    }

    private async Task<ProcessOutcome> AcknowledgePauseAsync(string root, string workingPath,
        EndpointWorkRequest request, EndpointWorkRequest control, CancellationToken ct)
    {
        const string message = "Operator pause acknowledged.";
        await RecordResultAsync(root, control.OperationId, control.EndpointId, EndpointOperationStatus.Succeeded,
            message, failed: false, failureKind: null, ct);
        ReleaseRequestToIncoming(root, workingPath, request.OperationId);
        return new ProcessOutcome(EndpointOperationStatus.Running, request.RunId, request.OperationId.Value, message);
    }

    // Both the operator ticket and a signed dispatch cancellation must account for
    // completed handoffs. A source may have published proof before its state write failed.
    private async Task<ProcessOutcome> SettleCancelledBatchAsync(string root, EndpointWorkRequest request,
        string workingPath, IPathAllowlist policy, CancellationToken ct, List<EndpointWorkResultItem>? completed = null)
    {
        var rows = completed ?? new List<EndpointWorkResultItem>(request.Items!.Count);
        var known = completed?.Select(row => row.ActionId).ToHashSet(StringComparer.Ordinal);
        foreach (var item in request.Items!)
        {
            ct.ThrowIfCancellationRequested();
            if (known?.Contains(item.ActionId) == true)
                continue;
            try
            {
                // Cancellation can interrupt a volume wait before the scheduled callback runs.
                _launch.RequireRecoveryWindow(request);
                var state = await _evidence.ReadAsync(root, request, item, ct, policy);
                rows.Add(await SettleCancelledRowAsync(root, request, item, state, policy, ct));
            }
            catch (EndpointLaunchCoordinator.RecoveryExpiredException)
            {
                // Return through the caller so an operator ticket is still acknowledged.
                return await SettleExpiredRunAsync(root, request, workingPath, ct);
            }
            catch (Exception ex) when (ex is FileBusyException or EndpointItemEvidence.ProofUnavailable)
            {
                rows.Add(RejectedItem(item, $"Cancellation stopped further work. Outcome unconfirmed. {ex.Message}",
                    EndpointFailureKind.FinalizationAmbiguous));
            }
            catch (InvalidDataException ex)
            {
                rows.Add(RejectedItem(item, ex.Message, EndpointFailureKind.InvalidOrUntrustedResponse));
            }
        }
        return await CompleteBatchAsync(root, request, workingPath, rows, "Endpoint cancellation acknowledged.", ct);
    }

    // Cancel prevents new writes. A previously issued rename must still be reconciled before the row can settle.
    private async Task<EndpointWorkResultItem> SettleCancelledRowAsync(
        string jobsRoot, EndpointWorkRequest request, EndpointWorkItem item, EndpointWorkItemState? state,
        IPathAllowlist pathPolicy, CancellationToken cancellationToken)
    {
        if (EndpointItemEvidence.Terminal(item, state) is { } terminal)
            return terminal;

        if (request.OperationKind == EndpointOperationKind.SourceTransferBatch &&
            await ReplaySourceProofAsync(request, item, state, SourceProofPath(jobsRoot, request, item), cancellationToken) is { } staged)
            return staged;

        if (state?.LockedSinceUtc is not null && EndpointLockDeadline.Expired(state, _clock.UtcNow, request.Waits))
            return FailedItem(item, $"Expired file lock. {state.LastFailureMessage}", EndpointFailureKind.FileLocked, null, null);

        if (request.OperationKind == EndpointOperationKind.MirrorDestinationApply)
        {
            _launch.RequireRecoveryWindow(request);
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
                _launch.RequireRecoveryWindow(request);
                if (_payloadPaths.DestinationProblem(request, item, pathPolicy) is { } problem)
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
                    if (proof is null || !EndpointCompletionEvidence.SourceProofMatches(request, item, proof))
                        return RejectedItem(item, "A pending rename could not be reconciled without its source proof.",
                            EndpointFailureKind.FinalizationAmbiguous);
                    item = BindSourceProof(item, proof);
                    work = ItemRequest(request, item);
                }

                var attempt = state?.AttemptCount ?? 0;
                _launch.RequireRecoveryWindow(request);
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
        string jobsRoot, string workingPath, EndpointOperationId operation, EndpointIdentity endpoint, CancellationToken cancellationToken)
    {
        var result = await EndpointCessationEvidence.ReadAsync(_artifacts, jobsRoot, operation, endpoint, cancellationToken,
            cessationOnly: true);
        if (result is null)
            return null;
        MoveRequestToTerminalFolder(jobsRoot, workingPath, operation, EndpointCessationEvidence.IsFailure(result));
        return new ProcessOutcome(result.Status, null, operation.Value, result.Message ?? result.Status.ToString());
    }

    private async Task<ProcessOutcome> ProcessPreparationAsync(
        string jobsRoot, EndpointWorkRequest request, string workingPath, IPathAllowlist pathPolicy, CancellationToken ct)
    {
        var work = new EndpointVolumeWorkItem(request.OperationId, request.OperationKind, request.RootPath!,
            EndpointPreparationWork.LaneFor(request))
        {
            WaitOutsideSlot = _activeClaims.GetValueOrDefault(request.OperationId)
        };
        return await _volumeScheduler.RunYieldingAsync(work, async (scheduledToken, yieldLane) =>
        {
            _launch.RequireRecoveryWindow(request);
            if (request.TrackSyncRoot && !ProbeRoot(request, () => pathPolicy.IsAllowed(request.RootPath!)))
                return await RejectAsync(jobsRoot, request, workingPath, "Root path is outside endpoint path policy.",
                    EndpointFailureKind.PathPolicyRejected, scheduledToken);
            var mirror = request.TrackSyncRoot ? EndpointSyncRoot.FileSystem(_fs) : null;
            var observed = mirror is null ? null : ProbeRoot(request, () => mirror.ObserveSyncRoot(request.RootPath!));
            using var lease = observed?.Present == true
                ? ProbeRoot(request, () => mirror!.PinMirrorDirectory(request.RootPath!)) : null;
            if (mirror is not null)
                await RootOpenedAsync(jobsRoot, request, scheduledToken);
            EndpointPreparationWork.PreparationResult? result;
            try
            {
                result = await _preparation.ExecuteAsync(jobsRoot, request, scheduledToken, yieldLane,
                    () => _launch.RequireRecoveryWindow(request), observed, () => NextSequence(request.OperationId, 1));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The scan has stopped without a usable inventory. Publication and the final
                // request move are separate operations and may still need reconciliation.
                scheduledToken.ThrowIfCancellationRequested();
                return await FailAsync(jobsRoot, request, workingPath, ex.Message,
                    actualChecksum: null, actualSize: null, movePayload: false, scheduledToken);
            }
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
        CancellationToken cancellationToken)
    {
        _launch.RequireRecoveryWindow(request);
        return _volumeScheduler.RunAsync(
            new EndpointVolumeWorkItem(request.OperationId, request.OperationKind, localPath, laneKind),
            token =>
            {
                _launch.RequireRecoveryWindow(request);
                return work(token);
            },
            cancellationToken);
    }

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
                var meta = _payload.Metadata(request.SourcePath!);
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

                _payload.EnsureDirectory(request.StagedPayloadPath!);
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
                var copy = await _payload.StageAsync(request.SourcePath!, request.StagedPayloadPath!,
                    shouldHashWhileStaging, scheduledToken, copyProgress);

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
        var locks = new LockPass(_clock, request.Waits);
        var timing = GetTiming(request);
        var retry = _retries.Take(request);
        timing.BeginPass(retry?.Work);
        var settled = retry?.Settled ?? 0;
        var items = new List<EndpointWorkResultItem>(retry?.Indexes.Length ?? request.Items!.Count);
        foreach (var item in locks.Interleave(retry?.Rows(request) ?? request.Items!))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await IsAuthorizedCancelRequestedAsync(endpointJobsFolder, request, cancellationToken))
                return await SettleCancelledBatchAsync(endpointJobsFolder, request, workingPath, pathPolicy, cancellationToken, items);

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
                await WriteBatchProgressAsync(endpointJobsFolder, request, items, message, cancellationToken, settled);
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
                cancellationToken, ++settled);
        }

        if (locks.Pending.Count > 0)
        {
            _retries.Remember(request, retry, locks.Pending.Select(row => row.Item.ActionId), settled, timing.Tally());
            return await YieldLocksAsync(endpointJobsFolder, workingPath, request, locks, settled, cancellationToken);
        }
        if (retry is not null)
            return await CompleteTransferFromEvidenceAsync(endpointJobsFolder, request, workingPath, pathPolicy,
                locks, null, cancellationToken);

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
                _launch.RequireRecoveryWindow(request);
                var recovered = await _finalization.RecoverAsync(intent, request, null, 0, scheduledToken);
                if (recovered is not null)
                {
                    if (recovered.Error is { } problem)
                        return await RejectAsync(endpointJobsFolder, request, workingPath, problem,
                            EndpointFailureKind.FinalizationAmbiguous, scheduledToken);

                    return await FinishDestinationRequestAsync(endpointJobsFolder, request, workingPath, scheduledToken);
                }

                var stagedMeta = _payload.Metadata(request.StagedPayloadPath!);
                var verifiedIdentity = _payload.Identity(request.StagedPayloadPath!);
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
                var hash = await _payload.VerifyAsync(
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

                _payload.EnsureDirectory(request.DestinationPath!);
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
        var retry = _retries.Take(request);
        timing.BeginPass(retry?.Work ?? (first > 0 ? cursor?.Work : null));
        var newOutcomes = new List<EndpointWorkResultItem>();
        var sourceFailures = new EndpointSourceFailureReader(_artifacts);
        var locks = new LockPass(_clock, request.Waits);
        var blockedIndex = -1;
        var settled = retry?.Settled ?? first;
        var waitingForSource = false;
        var cancelled = false;
        var index = first - 1;
        foreach (var item in locks.Interleave(retry?.Rows(request) ?? all.Skip(first)))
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
                if (retry is null && blockedIndex < 0)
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

        if (cancelled)
            return await SettleCancelledBatchAsync(endpointJobsFolder, request, workingPath, pathPolicy, cancellationToken);
        if (locks.Pending.Count > 0)
        {
            if (!waitingForSource)
                _retries.Remember(request, retry, locks.Pending.Select(row => row.Item.ActionId), settled, timing.Tally());
            return await YieldLocksAsync(endpointJobsFolder, workingPath, request, locks, settled,
                cancellationToken, waitingForSource);
        }
        if (waitingForSource)
        {
            _lockNotices.TryRemove(request.OperationId, out _);
            ReleaseRequestToIncoming(endpointJobsFolder, workingPath, request.OperationId);
            return new ProcessOutcome(EndpointOperationStatus.Running, request.RunId, request.OperationId.Value,
                "Destination batch is waiting for source proof.");
        }

        return await CompleteTransferFromEvidenceAsync(endpointJobsFolder, request, workingPath, pathPolicy,
            locks, cursorPath, cancellationToken);
    }

    private async Task<ProcessOutcome> CompleteTransferFromEvidenceAsync(string endpointJobsFolder,
        EndpointWorkRequest request, string workingPath, IPathAllowlist pathPolicy, LockPass locks,
        string? cursorPath, CancellationToken cancellationToken)
    {
        var all = request.Items!;
        var items = new List<EndpointWorkResultItem>(all.Count);
        foreach (var item in all)
        {
            var (state, waiting) = await ReadTransferRowAsync(endpointJobsFolder, request, item, pathPolicy, locks, cancellationToken);
            if (waiting)
                return await YieldLocksAsync(endpointJobsFolder, workingPath, request, locks, items.Count, cancellationToken);
            if (EndpointItemEvidence.Terminal(item, state) is { } terminal)
            {
                items.Add(terminal);
            }
            else
            {
                if (cursorPath is null)
                    throw new InvalidDataException("A previously settled source row has lost its completion evidence.");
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
            cursorPath is null ? "Source transfer batch complete." : "Destination verification and finalization batch complete.",
            cancellationToken);
    }

    // Publishing the proof transfers ownership to the receiver. Neither recovery nor
    // expiry may probe or recreate a staged payload that might already have been renamed.
    private async Task<EndpointWorkResultItem?> ReplaySourceProofAsync(EndpointWorkRequest request,
        EndpointWorkItem item, EndpointWorkItemState? state, string proofPath, CancellationToken ct,
        bool duringWork = false)
    {
        if (state is { Status: EndpointWorkItemStatus.Failed, LastFailureKind: EndpointFailureKind.FileLocked } ||
            !duringWork && state?.RecordWait is not null && EndpointLockDeadline.Expired(state, _clock.UtcNow, request.Waits))
            return null;
        if (state is not null && state.Status != EndpointWorkItemStatus.StagingPayload && state.LockedSinceUtc is null)
            return null;
        var proof = await _artifacts.TryReadSourceProofAsync(proofPath, ct);
        if (proof is null)
            return null;
        if (!EndpointCompletionEvidence.SourceProofMatches(request, item, proof))
            throw new InvalidDataException("A published source proof conflicts with this transfer.");
        return SucceededItemFromProof(item, proof, "Source payload already staged.")
            with { PerformedAt = proof.CreatedAt, AttemptCount = state?.AttemptCount ?? 0 };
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
        var (state, waiting) = await ReadTransferRowAsync(endpointJobsFolder, request, item, null, locks, cancellationToken);
        if (waiting)
            return null;
        if (EndpointItemEvidence.Terminal(item, state) is { } terminal)
            return terminal;
        // A resolved lock can outlive its successful handoff in the journal. Reconcile
        // proof before considering the lock, without touching either payload.
        if (state?.RecordWait is not null && Parked(locks, item, state))
            return null;
        EndpointWorkResultItem? recovered;
        try { recovered = await ReplaySourceProofAsync(request, item, state, proofPath, cancellationToken, locks.RetryingDuringWork); }
        catch (FileBusyException ex)
        {
            await ParkAsync(endpointJobsFolder, request, item, state, state?.AttemptCount ?? 0, proofPath, locks, ex, cancellationToken);
            return null;
        }
        if (recovered is not null)
        {
            await WriteItemStateAsync(endpointJobsFolder, request, item, EndpointWorkItemStatus.Succeeded,
                state?.AttemptCount ?? 0, cancellationToken, proofPath, recovered, replay: true);
            return recovered;
        }
        if (Parked(locks, item, state))
            return null;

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
                storageRetryCount: storageRetryCount, previousWait: state);

            EndpointWorkResultItem result;
            try
            {
                result = await ProcessSourceTransferItemAsync(
                    endpointJobsFolder, request, item, completedBatchItems, pathPolicy,
                    locks.RetryingDuringWork ? null : state, cancellationToken);
            }
            catch (PayloadAttemptFailure ex)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result = FailedItem(item, ex.Message, EndpointFailureKind.EndpointReturnedError, null, null);
            }
            catch (Exception ex) when (ex is FileStorageUnavailableException || Locked(ex))
            {
                await ParkAsync(endpointJobsFolder, request, item, state, attemptCount, proofPath, locks, ex, cancellationToken);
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
                catch (FileBusyException ex) when (ex.TransferRecord)
                {
                    await ParkAsync(endpointJobsFolder, request, item, state, attemptCount, proofPath, locks, ex, cancellationToken);
                    return null;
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
                result: result, previousWait: exhausted ? null : state);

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
        _launch.RequireRecoveryWindow(request);
        ThrowIfLockExpired(previous, item, request.Waits);
        if (!pathPolicy.IsAllowed(item.SourcePath!))
            return RejectedItem(item, "Source path is outside endpoint path policy.", EndpointFailureKind.PathPolicyRejected);
        var twoWay = request.ExpectedSyncRoot is not null;
        if (twoWay)
        {
            if (request.OperationId != TwoWayOperations.Copy(request.RunId!, item.SourceSide!.Value, onSource: true))
                return RejectedItem(item, "Source copy operation does not match the approved direction.", EndpointFailureKind.InvalidOrUntrustedResponse);
            EndpointSyncRoot.CheckLocalItemPath(request, item, item.SourcePath!);
        }

        if (_payloadPaths.StagingProblem(request, item.DestinationPath!, item.StagedPayloadPath!, pathPolicy, _payload) is { } problem)
            return RejectedItem(item, problem, EndpointFailureKind.PathPolicyRejected);

        return await RunScheduledAsync(
            request,
            item.SourcePath!,
            EndpointVolumeWorkLaneKind.ContentHash,
            async scheduledToken =>
            {
                // Acquisition of the volume lane can outlast the remaining lock window.
                ThrowIfLockExpired(previous, item, request.Waits);
                EndpointSyncRoot.Require(_fs, request, pathPolicy, mustBePresent: true);
                using var sourcePin = twoWay ? _payload.Inspect(item.SourcePath!,
                    () => EndpointSyncRoot.FileSystem(_fs).PinSyncFile(item.SourcePath!)) : null;
                using var observedPin = TryObserveOneWayCopyRoot(request, item, pathPolicy, onSource: true, out var observedRoot);
                var timing = StartTiming(request, item);
                var meta = _payload.Metadata(item.SourcePath!);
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

                _payload.EnsureDirectory(item.StagedPayloadPath!);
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
                var copy = await _payload.StageAsync(item.SourcePath!, item.StagedPayloadPath!,
                    shouldHashWhileStaging, scheduledToken, copyProgress);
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
                    copy.SizeBytes) with { SourceRootObservation = observedRoot, PerformedAt = _clock.UtcNow };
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
        var (state, waiting) = await ReadTransferRowAsync(endpointJobsFolder, request, item, pathPolicy, locks, cancellationToken);
        if (waiting)
            return null;
        if (EndpointItemEvidence.Terminal(item, state) is { } terminal)
            return terminal;
        if (Parked(locks, item, state))
            return null;

        ObservedSyncRoot? sourceRoot = null;
        if (!string.IsNullOrWhiteSpace(item.SourceProofPath))
        {
            EndpointSourceProof? proof;
            try { proof = await _artifacts.TryReadSourceProofAsync(item.SourceProofPath!, cancellationToken); }
            catch (FileBusyException ex)
            {
                await ParkAsync(endpointJobsFolder, request, item, state, state?.AttemptCount ?? 0, item.SourceProofPath,
                    locks, ex, cancellationToken);
                return null;
            }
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
                    sourceProofPath: item.SourceProofPath, previousWait: state);
                return null;
            }

            if (!EndpointCompletionEvidence.SourceProofMatches(request, item, proof))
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
                sourceProofPath: item.SourceProofPath, storageRetryCount: state?.StorageRetryCount ?? 0, previousWait: state);

            EndpointWorkResultItem result;
            try
            {
                result = await ProcessDestinationVerifyFinalizeItemAsync(endpointJobsFolder, request, item,
                    completedBatchItems, attemptCount, pathPolicy, sourceRoot,
                    locks.RetryingDuringWork ? null : state, cancellationToken);
            }
            catch (PayloadAttemptFailure ex)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result = FailedItem(item, ex.Message, EndpointFailureKind.EndpointReturnedError, null, null);
            }
            catch (Exception ex) when (ex is FileStorageUnavailableException || Locked(ex))
            {
                // The outage may have occurred after publishing an intent, even during
                // the rename. Leave uncertain writes on the claim recovery path.
                if (ex is FileStorageUnavailableException &&
                    await _finalization.ReadAsync(endpointJobsFolder, ItemRequest(request, item), item.ActionId, cancellationToken) is not null)
                    throw;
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
                    attemptCount, CancellationToken.None, item.SourceProofPath, result, failedPayloadSettled: true);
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
                result: result, previousWait: exhausted ? null : state);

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
        _launch.RequireRecoveryWindow(request);
        ThrowIfLockExpired(previous, item, request.Waits);
        var twoWay = request.ExpectedSyncRoot is not null;
        if (twoWay)
        {
            if (request.OperationId != TwoWayOperations.Copy(request.RunId!, item.SourceSide!.Value, onSource: false))
                return RejectedItem(item, "Destination copy operation does not match the approved direction.", EndpointFailureKind.InvalidOrUntrustedResponse);
            EndpointSyncRoot.CheckLocalItemPath(request, item, item.DestinationPath!);
        }

        var work = ItemRequest(request, item);
        var intent = await _finalization.ReadAsync(endpointJobsFolder, work, item.ActionId, cancellationToken);
        // A lost rename acknowledgement makes even the first volume lookup a recovery probe.
        // Only charge these accesses when there is no outstanding publication to reconcile.
        var attempt = intent is null ? _payload : null;
        IDisposable PinDirectory(string path)
        {
            var files = EndpointSyncRoot.FileSystem(_fs);
            return attempt is null ? files.PinMirrorDirectory(path) : attempt.Inspect(path, () => files.PinMirrorDirectory(path));
        }
        _launch.RequireRecoveryWindow(request);
        ThrowIfLockExpired(previous, item, request.Waits);
        if (_payloadPaths.DestinationProblem(request, item, pathPolicy, attempt) is { } pathProblem)
            return RejectedItem(item, pathProblem, EndpointFailureKind.PathPolicyRejected);
        return await RunScheduledAsync(
            request,
            item.DestinationPath!,
            EndpointVolumeWorkLaneKind.ContentHash,
            async scheduledToken =>
            {
                // Acquisition of the volume lane can outlast the remaining lock window.
                ThrowIfLockExpired(previous, item, request.Waits);
                using var rootPin = twoWay ? PinDirectory(request.RootPath!) : null;
                EndpointSyncRoot.Require(_fs, request, pathPolicy, mustBePresent: true);
                using var parentPin = twoWay ? PinDirectory(Path.GetDirectoryName(item.DestinationPath!)!) : null;
                var timing = StartTiming(request, item);
                var recovered = await _finalization.RecoverAsync(intent, work, item.ActionId, attemptCount, scheduledToken);
                if (recovered is not null)
                {
                    return recovered.Error is { } problem
                        ? RejectedItem(item, problem, EndpointFailureKind.FinalizationAmbiguous)
                        : SucceededItem(item, EndpointWorkInterruption.RecoveredRename, item.ExpectedChecksum,
                            item.ExpectedChecksum, item.ExpectedChecksumAlgorithm, item.ExpectedSizeBytes)
                            with { VerifiedCopyRoots = intent?.VerifiedCopyRoots };
                }

                var stagedMeta = _payload.Metadata(item.StagedPayloadPath!);
                var verifiedIdentity = _payload.Identity(item.StagedPayloadPath!);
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
                var hash = await _payload.VerifyAsync(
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

                _payload.EnsureDirectory(item.DestinationPath!);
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
                    stagedMeta.SizeBytes) with { VerifiedCopyRoots = copyRoots, PerformedAt = _clock.UtcNow };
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
        DateTimeOffset? lockedSinceUtc = null,
        bool failedPayloadSettled = false,
        bool replay = false, TransferRecordWait? recordWait = null, EndpointWorkItemState? previousWait = null)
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
            LockedSinceUtc = lockedSinceUtc ?? previousWait?.LockedSinceUtc,
            RecordWait = recordWait ?? previousWait?.RecordWait,
            LastFailureKind = result?.Status is EndpointOperationStatus.Failed or EndpointOperationStatus.Rejected
                ? result.FailureKind
                : null,
            LastFailureMessage = result?.Status is EndpointOperationStatus.Failed or EndpointOperationStatus.Rejected
                ? result.Message
                : previousWait?.LastFailureMessage,
            CompletionMessage = status == EndpointWorkItemStatus.Succeeded &&
                (request.OperationKind == EndpointOperationKind.MirrorDestinationApply ||
                 EndpointWorkInterruption.IsRecoveredRename(result?.Message)) ? result?.Message : null,
            SourceProofPath = sourceProofPath,
            StagedPayloadPath = result?.StagedPayloadPath ?? item.StagedPayloadPath,
            FailedPayloadPath = result?.FailedPayloadPath,
            FailedPayloadSettled = failedPayloadSettled,
            FinalDestinationPath = result?.DestinationPath ?? item.DestinationPath,
            ExpectedChecksum = expectedChecksum,
            ActualChecksum = actualChecksum,
            ChecksumAlgorithm = checksumAlgorithm,
            FinalSizeBytes = result?.FinalSizeBytes,
            VerifiedCopyRoots = result?.VerifiedCopyRoots,
            PerformedAt = result?.PerformedAt,
            UpdatedAt = _clock.UtcNow
        };
        await _artifacts.WriteItemStateAsync(state, ItemStatePath(endpointJobsFolder, request, item), cancellationToken);
        if (status == EndpointWorkItemStatus.Succeeded && !replay && result?.PerformedAt is not null)
            await _launch.RecordResumptionAsync(endpointJobsFolder, request.OperationId, cancellationToken);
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
            CreatedAt = result.PerformedAt ?? _clock.UtcNow,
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
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result = result with { Message = $"{result.Message} Could not relocate the failed payload. {ex.Message}" };
        }
        // A restricted endpoint can keep the stage. A move can also commit before reporting an error.
        var location = EndpointItemEvidence.RetainedLocation(_fs, item.StagedPayloadPath!, failed);
        return result with
        {
            FailedPayloadPath = location,
            Message = location is null ? $"{result.Message} Could not confirm a unique retained payload location." : result.Message
        };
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

        var meta = _payload.Metadata(request.DestinationPath!);
        if (meta is null)
            return "Final destination is missing and endpoint requested Overwrite.";
        if (request.ExpectedDestinationSizeBytes != meta.SizeBytes)
            return "Final destination changed since planning (size differs).";
        if (request.ExpectedDestinationLastModifiedUtc != meta.LastModifiedUtc)
            return "Final destination changed since planning (mtime differs).";

        return null;
    }

    // Preparation readers discard repeated sequence numbers. Continue the same stream
    // through parked claims, worker restarts and the handoff to the scan adapter.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, long> _progressSequences = new();

    private long NextSequence(EndpointOperationId operation, long minimum) =>
        _progressSequences.AddOrUpdate(operation, minimum,
            (_, previous) => Math.Max(minimum, previous + 1));

    private async Task RestoreProgressSequenceAsync(string jobs, EndpointWorkRequest request, CancellationToken ct)
    {
        var id = request.OperationId;
        if (_progressSequences.ContainsKey(id))
            return;
        try
        {
            var path = Path.Combine(EndpointJobLayout.Working(jobs), EndpointJobLayout.EndpointWorkProgressFileName(id.Value));
            if (_launch.RootWait(id) is null && !_fs.FileExists(path))
                return;
            var sample = await _artifacts.ReadProgressAsync(path, ct);
            if (sample.OperationId == id && sample.EndpointId == request.EndpointId && sample.SequenceNumber < long.MaxValue)
                _progressSequences.TryAdd(id, sample.SequenceNumber);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Stale or unreadable telemetry cannot determine whether work may continue.
        }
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
            await RestoreProgressSequenceAsync(endpointJobsFolder, request, cancellationToken);
            await _artifacts.WriteProgressAsync(new EndpointWorkProgress
            {
                OperationId = request.OperationId,
                EndpointId = request.EndpointId,
                Status = status,
                SequenceNumber = NextSequence(request.OperationId, sequence),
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
        _retries.Clear(operationId);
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
            if (_activeClaims.ContainsKey(operation) || _deferredClaims.ContainsKey(operation) ||
                _pendingJournalUpdates.ContainsKey(operation))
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
