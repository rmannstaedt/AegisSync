namespace AegisSync.Application;

// Each pass releases the worker and its volume lane while rows wait for locks or storage.
public sealed partial class EndpointWorkService
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, string> _lockNotices = new();

    // An expired run may still have more specific per-file evidence. Read journals only, even for diagnostics.
    private async Task<ProcessOutcome> SettleExpiredRunAsync(string root, EndpointWorkRequest request,
        string workingPath, CancellationToken ct, EndpointWorkRequest? control = null)
    {
        var saved = _launch.RootWait(request.OperationId);
        var expired = saved is not null && _clock.UtcNow >= EndpointLockDeadline.For(saved, request.Waits);
        var outcome = await SettleFromJournalAsync(root, request, workingPath, ct,
            expired ? $"Root file lock expired. {saved!.Detail}" : null,
            expired ? EndpointFailureKind.FileLocked : EndpointFailureKind.ClaimedRequestRecovered);
        if (control?.ControlMode == JobControlMode.Cancel)
            await RecordResultAsync(root, control.OperationId, control.EndpointId, EndpointOperationStatus.Succeeded,
                outcome.Message, failed: false, failureKind: null, ct);
        return outcome;
    }

    private async Task<ProcessOutcome> SettleFromJournalAsync(string root, EndpointWorkRequest request,
        string workingPath, CancellationToken ct, string? rootFailure, EndpointFailureKind kind)
    {
        var message = rootFailure ?? (request.RecoveryHours == 0 ? "Automatic recovery is disabled for this run."
            : $"Automatic recovery is unavailable after {request.RecoveryHours} hours or without a reliable checkpoint.");
        if (request.OperationKind is EndpointOperationKind.SourceTransfer or EndpointOperationKind.DestinationVerifyFinalize)
        {
            var path = Path.Combine(EndpointJobLayout.Working(root), request.OperationId.Value + ".transfer-locks.json");
            if ((await _artifacts.ReadLocksAsync(path, ct)).SingleOrDefault() is { } saved &&
                _clock.UtcNow >= EndpointLockDeadline.For(saved, request.Waits))
                return await ExpireSingleAsync(root, workingPath, request, saved, ct);
        }
        if (request.Items is { Count: > 0 } items)
        {
            var rows = new List<EndpointWorkResultItem>(items.Count);
            foreach (var item in items)
            {
                EndpointWorkItemState? state;
                try
                {
                    state = await _evidence.ReadAsync(root, request, item, ct);
                    if (request.OperationKind == EndpointOperationKind.SourceTransferBatch &&
                        await ReplaySourceProofAsync(request, item, state, SourceProofPath(root, request, item), ct) is { } staged)
                    {
                        rows.Add(staged);
                        continue;
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or EndpointItemEvidence.ProofUnavailable or FileBusyException)
                {
                    // This operation has expired. Preserve the journal and never probe its payload.
                    rows.Add(RejectedItem(item, $"Expired with unverified evidence. {ex.Message}",
                        EndpointFailureKind.InvalidOrUntrustedResponse));
                    continue;
                }
                if (EndpointItemEvidence.Terminal(item, state) is { } settled)
                {
                    rows.Add(settled);
                    continue;
                }
                if (state?.LockedSinceUtc is not null && EndpointLockDeadline.Expired(state, _clock.UtcNow, request.Waits))
                {
                    var failure = FailedItem(item, $"Expired file lock. {state.LastFailureMessage}",
                        EndpointFailureKind.FileLocked, null, null);
                    await WriteItemStateAsync(root, request, item, EndpointWorkItemStatus.Failed,
                        state.AttemptCount, ct, state.SourceProofPath, failure, lockedSinceUtc: state.LockedSinceUtc);
                    rows.Add(failure);
                }
                else
                    rows.Add(RejectedItem(item, message, kind));
            }
            return await CompleteBatchAsync(root, request, workingPath, rows, "Settled from endpoint records.", ct);
        }
        return await RejectAsync(root, request, workingPath, message, kind, ct);
    }

    private async Task<ProcessOutcome> ExpireSingleAsync(string root, string workingPath, EndpointWorkRequest request,
        EndpointFileLock expired, CancellationToken token)
    {
        var id = request.OperationId;
        var message = $"File lock timed out. No further access will be attempted. {expired.Detail}";
        await RecordResultAsync(root, id, request.EndpointId, EndpointOperationStatus.Failed,
            message, true, EndpointFailureKind.FileLocked, token);
        MoveRequestToTerminalFolder(root, workingPath, id, failed: true);
        return new ProcessOutcome(EndpointOperationStatus.Failed, request.RunId, id.Value, message);
    }

    private async Task<ProcessOutcome> RunSingleWithLocksAsync(string root, string workingPath,
        EndpointWorkRequest request, string path, IPathAllowlist pathPolicy,
        Func<CancellationToken, Task<ProcessOutcome>> work, CancellationToken ct)
    {
        var id = request.OperationId;
        var journal = Path.Combine(EndpointJobLayout.Working(root), id.Value + ".transfer-locks.json");
        var saved = (await _artifacts.ReadLocksAsync(journal, ct)).SingleOrDefault();
        if (saved is not null && saved.RelativePath != Path.GetFileName(path))
            throw new InvalidDataException("The locked file does not match the authorized request.");

        Task<ProcessOutcome> ExpireAsync(EndpointFileLock expired, CancellationToken token) =>
            ExpireSingleAsync(root, workingPath, request, expired, token);

        var attemptsPath = Path.Combine(EndpointJobLayout.Working(root), id.Value + ".transfer-attempts.json");
        var prior = await _artifacts.ReadAttemptsAsync(attemptsPath, ct);
        if (prior is not null && (prior.Operation != id.Value || prior.Signature != request.Authorization?.Signature ||
            prior.Count is < 1 or > MaxItemAttempts || string.IsNullOrWhiteSpace(prior.Message)))
            throw new InvalidDataException("Invalid attempt record for single transfer.");
        if (prior?.Count == MaxItemAttempts)
            return await FailAsync(root, request, workingPath, prior.Message, null, null, false, ct);

        // Both restricted-path validation and volume resolution can open Windows handles.
        for (var attempt = (prior?.Count ?? 0) + 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            _launch.RequireRecoveryWindow(request);
            if (saved is not null && _clock.UtcNow >= EndpointLockDeadline.For(saved, request.Waits))
                return await ExpireAsync(saved, ct);
            try
            {
                if (!pathPolicy.IsAllowed(path))
                {
                    var side = request.OperationKind == EndpointOperationKind.SourceTransfer ? "Source" : "Destination";
                    return await RejectAsync(root, request, workingPath, $"{side} path is outside endpoint path policy.",
                        EndpointFailureKind.PathPolicyRejected, ct);
                }
                if (_payloadPaths.StagingProblem(request, request.DestinationPath!, request.StagedPayloadPath!, pathPolicy) is { } problem)
                    return await RejectAsync(root, request, workingPath, problem, EndpointFailureKind.PathPolicyRejected, ct);

                return await RunScheduledAsync(request, path, EndpointVolumeWorkLaneKind.ContentHash,
                    token => saved is not null && _clock.UtcNow >= EndpointLockDeadline.For(saved, request.Waits)
                        ? ExpireAsync(saved, token) : work(token), ct);
            }
            catch (PayloadAttemptFailure ex)
            {
                ct.ThrowIfCancellationRequested();
                await _artifacts.SaveAttemptsAsync(attemptsPath,
                    new(id.Value, request.Authorization?.Signature, attempt, ex.Message), CancellationToken.None);
                if (attempt >= MaxItemAttempts)
                    return await FailAsync(root, request, workingPath, ex.Message, null, null, false, ct);
            }
            catch (Exception ex) when (Locked(ex))
            {
                ct.ThrowIfCancellationRequested();
                var now = _clock.UtcNow;
                saved = DescribeWait(request, Path.GetFileName(path), path, ex, now, saved);
                await _artifacts.SaveLocksAsync(journal, [saved], ct);
                var deadline = EndpointLockDeadline.For(saved, request.Waits);
                if (now >= deadline)
                    return await ExpireAsync(saved, ct);
                var notice = $"Temporarily locked. Waiting for access. {saved.Detail}";
                _lockNotices[id] = notice;
                _storageRetryAt[id] = now.AddSeconds(5) < deadline ? now.AddSeconds(5) : deadline;
                await WriteProgressAsync(root, request, EndpointOperationStatus.Running, 1, ct,
                    filesDiscovered: 1, currentPath: path, message: notice);
                ReleaseRequestToIncoming(root, workingPath, id);
                return new ProcessOutcome(EndpointOperationStatus.Running, request.RunId, id.Value, notice);
            }
        }
    }

    private EndpointFileLock DescribeWait(EndpointWorkRequest request, string relative, string fallback,
        Exception error, DateTimeOffset now, EndpointFileLock? prior)
    {
        if (prior is not null && now >= EndpointLockDeadline.For(prior, request.Waits))
            return prior;
        var path = (error as FileBusyException)?.FilePath ?? fallback;
        var record = error is FileBusyException { TransferRecord: true };
        var payloadSince = prior?.RecordWait is { } existing ? existing.PayloadSinceUtc : prior?.Since;
        var recordWait = record ? prior?.RecordWait ?? new TransferRecordWait(now, payloadSince, prior?.Detail) : null;
        var since = payloadSince ?? recordWait?.SinceUtc ?? now;
        var users = (_fs as IFileLockInspector)?.DescribeFileUsers(path);
        var detail = FileWaitMessage.Describe(request.EndpointId.Value, path, recordWait?.SinceUtc ?? since, error, users);
        if (record)
        {
            detail = "Transfer record unavailable. The outcome cannot be confirmed. " + detail;
            if (recordWait?.PayloadDetail is { } original)
                detail += $" Earlier file lock: {original}";
        }
        return new(relative, since, detail) { RecordWait = recordWait };
    }

    // Interleaves retries while independent rows advance. A settled expiry forbids further payload reads.
    private sealed class LockPass(IClock clock, WaitLimits waits)
    {
        private readonly HashSet<string> _expired = new(StringComparer.Ordinal);
        private DateTimeOffset _checkAt;
        private int _storageOnly;
        public bool RetryingDuringWork { get; private set; }

        // Revisit at most one due file before each remaining independent row. A wait already
        // expired when recovered from disk must never become eligible through this route.
        public IEnumerable<EndpointWorkItem> Interleave(IEnumerable<EndpointWorkItem> items)
        {
            foreach (var item in items)
            {
                if (Pending.Count > 0 && clock.UtcNow >= _checkAt)
                {
                    var now = clock.UtcNow;
                    var index = Pending.FindIndex(row => row.State.RetryAfterUtc <= now && !_expired.Contains(row.Item.ActionId));
                    if (index >= 0)
                    {
                        var retry = Pending[index];
                        Pending.RemoveAt(index);
                        if (retry.State.LockedSinceUtc is null)
                            _storageOnly--;
                        RetryingDuringWork = true;
                        yield return retry.Item;
                        RetryingDuringWork = false;
                    }
                    else
                        _checkAt = now.AddSeconds(1);
                }
                yield return item;
            }
        }

        public List<(EndpointWorkItem Item, EndpointWorkItemState State)> Pending { get; } = [];
        // Binding a source proof changes the record's checksum. The signed action ID stays stable.
        public bool IsWaiting(EndpointWorkItem item) =>
            Pending.Count > 0 && Pending[^1].Item.ActionId == item.ActionId;

        public void Defer(EndpointWorkItem item, EndpointWorkItemState state, bool newlyBlocked = false)
        {
            if (!newlyBlocked && !RetryingDuringWork && EndpointLockDeadline.Expired(state, clock.UtcNow, waits))
                _expired.Add(item.ActionId);
            if (state.LockedSinceUtc is null)
                _storageOnly++;
            Pending.Add((item, state));
        }

        public bool IsExpired(EndpointWorkItemState state) => EndpointLockDeadline.Expired(state, clock.UtcNow, waits);
        public DateTimeOffset Next => Pending.Min(row => row.State.RetryAfterUtc ?? clock.UtcNow);
        public int LockedCount => Pending.Count - _storageOnly;
        public string Message => LockedCount == 0 ? $"Waiting for storage for '{Pending[0].Item.RelativePath}'." :
            $"{LockedCount} temporarily locked. Waiting for access. " +
            string.Join(Environment.NewLine, Pending.Where(row => row.State.LockedSinceUtc is not null)
                .Take(8).Select(row => row.State.LastFailureMessage));
    }

    private bool Locked(Exception ex) => ex is FileBusyException ||
        (_fs as IFileLockInspector)?.IsFileLocked(ex) == true;

    private void ThrowIfLockExpired(EndpointWorkItemState? previous, EndpointWorkItem item, WaitLimits waits)
    {
        if (previous is not null && EndpointLockDeadline.Expired(previous, _clock.UtcNow, waits))
            throw new FileBusyException(item.RelativePath, new IOException("The file lock deadline elapsed while waiting."));
    }

    private bool Parked(LockPass pass, EndpointWorkItem item, EndpointWorkItemState? state)
    {
        if (state is null || (state.LockedSinceUtc is null && state.Status != EndpointWorkItemStatus.WaitingForStorage) ||
            ((pass.RetryingDuringWork || !pass.IsExpired(state)) && !(state.RetryAfterUtc > _clock.UtcNow)))
            return false;
        pass.Defer(item, state);
        return true;
    }

    private void RefreshLockNotice(EndpointWorkRequest request, LockPass pass)
    {
        if (!pass.RetryingDuringWork)
            return;
        if (pass.LockedCount == 0)
            _lockNotices.TryRemove(request.OperationId, out _);
        else
            _lockNotices[request.OperationId] = pass.Message;
        _lastBatchProgress.TryRemove(request.OperationId, out _);
    }

    // A published success must never become executable again because its proof is locked.
    private async Task<(EndpointWorkItemState? State, bool Waiting)> ReadTransferRowAsync(string root,
        EndpointWorkRequest request, EndpointWorkItem item, IPathAllowlist? policy, LockPass pass, CancellationToken ct)
    {
        _launch.RequireRecoveryWindow(request);
        try { return (await _evidence.ReadAsync(root, request, item, ct, policy, pass.RetryingDuringWork), false); }
        catch (EndpointItemEvidence.ProofUnavailable ex)
        {
            var state = ex.Success;
            if (!Parked(pass, item, state))
                await ParkAsync(root, request, item, state, state.AttemptCount, state.SourceProofPath, pass, ex.Error, ct);
            return (null, true);
        }
    }

    private async Task ParkAsync(string root, EndpointWorkRequest request, EndpointWorkItem item,
        EndpointWorkItemState? state, int attempt, string? proof, LockPass pass, Exception error, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var now = _clock.UtcNow;
        var count = Math.Min(MaxStorageRetryExponent, state?.StorageRetryCount ?? 0);
        var next = now.AddSeconds(1 << count);
        // An outage alone has no file-lock deadline. A lock already observed on
        // this row still expires at its original time if storage disappears too.
        if (error is FileStorageUnavailableException && state?.LockedSinceUtc is null)
        {
            var outage = FailedItem(item, error.Message, EndpointFailureKind.EndpointUnavailable, null, null);
            var pending = await WriteItemStateAsync(root, request, item, EndpointWorkItemStatus.WaitingForStorage,
                attempt, ct, proof, outage, count + 1, next);
            pass.Defer(item, pending);
            return;
        }
        var path = request.OperationKind switch
        {
            EndpointOperationKind.SourceTransferBatch => item.SourcePath!,
            EndpointOperationKind.DestinationVerifyFinalizeBatch => item.DestinationPath!,
            _ => Path.Combine(request.RootPath!, item.RelativePath)
        };
        var prior = state?.LockedSinceUtc is { } start
            ? new EndpointFileLock(item.RelativePath, start, state.LastFailureMessage ?? item.RelativePath)
                { RecordWait = state.RecordWait }
            : null;
        var wait = error is FileStorageUnavailableException && prior is not null
            ? prior : DescribeWait(request, item.RelativePath, path, error, now, prior);
        var deadline = EndpointLockDeadline.For(wait, request.Waits);
        if (now < deadline && next > deadline)
            next = deadline;
        var problem = FailedItem(item, wait.Detail, EndpointFailureKind.FileLocked, null, null);
        EndpointWorkItemState saved;
        if (state?.Status == EndpointWorkItemStatus.Succeeded)
        {
            saved = state with { LockedSinceUtc = wait.Since, RecordWait = wait.RecordWait, RetryAfterUtc = next,
                StorageRetryCount = count + 1, LastFailureMessage = wait.Detail };
            await _artifacts.WriteItemStateAsync(saved, ItemStatePath(root, request, item), ct);
        }
        else
            saved = await WriteItemStateAsync(root, request, item, EndpointWorkItemStatus.WaitingForStorage,
                attempt, ct, proof, problem, count + 1, next, wait.Since, recordWait: wait.RecordWait);
        pass.Defer(item, saved, newlyBlocked: prior is null);
        _lockNotices[request.OperationId] = pass.Message;
        if (pass.LockedCount == 1)
        {
            _lastBatchProgress.TryRemove(request.OperationId, out _);
            await WriteProgressAsync(root, request, EndpointOperationStatus.Running, 1, ct,
                filesDiscovered: request.Items!.Count, currentActionId: item.ActionId,
                currentPath: item.RelativePath, message: pass.Message);
        }
    }

    private async Task<ProcessOutcome> YieldLocksAsync(string root, string workingPath,
        EndpointWorkRequest request, LockPass pass, int processed, CancellationToken ct, bool waitingForProof = false)
    {
        var now = _clock.UtcNow;
        // Never reopen an expired path, even for diagnostics. Settle from the journal only.
        foreach (var (item, state) in pass.Pending.Where(row => EndpointLockDeadline.Expired(row.State, now, request.Waits)))
        {
            var message = $"File lock timed out after {now - state.LockedSinceUtc!.Value:g}. " +
                $"No further access will be attempted for this action. {state.LastFailureMessage}";
            var failure = FailedItem(item, message, EndpointFailureKind.FileLocked, null, null);
            await WriteItemStateAsync(root, request, item, EndpointWorkItemStatus.Failed,
                state.AttemptCount, ct, state.SourceProofPath, failure, lockedSinceUtc: state.LockedSinceUtc);
        }
        pass.Pending.RemoveAll(row => EndpointLockDeadline.Expired(row.State, now, request.Waits));
        var notice = "Settling expired file locks.";
        if (pass.Pending.Count != 0)
        {
            notice = pass.Message;
            if (pass.LockedCount == 0)
                _lockNotices.TryRemove(request.OperationId, out _);
            else
                _lockNotices[request.OperationId] = notice;
            var item = pass.LockedCount == 0 ? pass.Pending[0].Item :
                pass.Pending.First(row => row.State.LockedSinceUtc is not null).Item;
            var retryAt = pass.Next;
            _storageRetryAt[request.OperationId] = waitingForProof && retryAt > now.AddSeconds(1)
                ? now.AddSeconds(1) : retryAt;
            _lastBatchProgress.TryRemove(request.OperationId, out _);
            await WriteProgressAsync(root, request, EndpointOperationStatus.Running, processed + 1, ct,
                filesDiscovered: request.Items!.Count, filesProcessed: processed,
                currentActionId: item.ActionId, currentPath: item.RelativePath, message: notice);
        }
        else
            _lockNotices.TryRemove(request.OperationId, out _);
        ReleaseRequestToIncoming(root, workingPath, request.OperationId);
        return new ProcessOutcome(EndpointOperationStatus.Running, request.RunId, request.OperationId.Value, notice);
    }
}
