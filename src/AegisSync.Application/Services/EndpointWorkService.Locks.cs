namespace AegisSync.Application;

// Each pass releases the worker and its volume lane while locked rows wait in the signed batch.
public sealed partial class EndpointWorkService
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, string> _lockNotices = new();

    // An expired run may still have more specific per-file evidence. Read journals only, even for diagnostics.
    private async Task<ProcessOutcome> SettleExpiredRunAsync(string root, EndpointWorkRequest request,
        string workingPath, CancellationToken ct)
    {
        var message = request.RecoveryHours == 0 ? "Automatic recovery is disabled for this run."
            : $"Automatic recovery is unavailable after {request.RecoveryHours} hours or without a reliable checkpoint.";
        if (request.OperationKind is EndpointOperationKind.SourceTransfer or EndpointOperationKind.DestinationVerifyFinalize)
        {
            var path = Path.Combine(EndpointJobLayout.Working(root), request.OperationId.Value + ".transfer-locks.json");
            if ((await _artifacts.ReadLocksAsync(path, ct)).SingleOrDefault() is { } saved &&
                _clock.UtcNow - saved.Since >= FileBusyException.Limit)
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
                catch (InvalidDataException ex)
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
                if (state?.LockedSinceUtc is not null && Expired(state, _clock.UtcNow))
                {
                    var failure = FailedItem(item, $"Expired file lock. {state.LastFailureMessage}",
                        EndpointFailureKind.FileLocked, null, null);
                    await WriteItemStateAsync(root, request, item, EndpointWorkItemStatus.Failed,
                        state.AttemptCount, ct, state.SourceProofPath, failure, lockedSinceUtc: state.LockedSinceUtc);
                    rows.Add(failure);
                }
                else
                    rows.Add(RejectedItem(item, message, EndpointFailureKind.ClaimedRequestRecovered));
            }
            return await CompleteBatchAsync(root, request, workingPath, rows, "Settled from endpoint records.", ct);
        }
        return await RejectAsync(root, request, workingPath, message, EndpointFailureKind.ClaimedRequestRecovered, ct);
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

        // Both restricted-path validation and volume resolution can open Windows handles.
        if (saved is not null && _clock.UtcNow - saved.Since >= FileBusyException.Limit)
            return await ExpireAsync(saved, ct);

        if (!pathPolicy.IsAllowed(path))
        {
            var side = request.OperationKind == EndpointOperationKind.SourceTransfer ? "Source" : "Destination";
            return await RejectAsync(root, request, workingPath, $"{side} path is outside endpoint path policy.",
                EndpointFailureKind.PathPolicyRejected, ct);
        }

        if (_payloadPaths.StagingProblem(request, request.DestinationPath!, request.StagedPayloadPath!, pathPolicy) is { } problem)
            return await RejectAsync(root, request, workingPath, problem, EndpointFailureKind.PathPolicyRejected, ct);

        return await RunScheduledAsync(request, path, EndpointVolumeWorkLaneKind.ContentHash, async token =>
        {
            if (saved is not null && _clock.UtcNow - saved.Since >= FileBusyException.Limit)
                return await ExpireAsync(saved, token);

            try { return await work(token); }
            catch (Exception ex) when (Locked(ex))
            {
                token.ThrowIfCancellationRequested();
                var now = _clock.UtcNow;
                if (saved is null)
                {
                    var inspector = _fs as IFileLockInspector;
                    var users = inspector?.DescribeFileUsers(path) ?? inspector?.DescribeFileUsers(request.StagedPayloadPath!);
                    saved = new EndpointFileLock(Path.GetFileName(path), now,
                        FileWaitMessage.Describe(request.EndpointId.Value, path, now, ex, users));
                    await _artifacts.SaveLocksAsync(journal, [saved], token);
                }

                var notice = $"Temporarily locked. Waiting for access. {saved.Detail}";
                _lockNotices[id] = notice;
                var deadline = saved.Since + FileBusyException.Limit;
                _storageRetryAt[id] = now.AddSeconds(5) < deadline ? now.AddSeconds(5) : deadline;
                await WriteProgressAsync(root, request, EndpointOperationStatus.Running, 1, token,
                    filesDiscovered: 1, currentPath: path, message: notice);
                ReleaseRequestToIncoming(root, workingPath, id);
                return new ProcessOutcome(EndpointOperationStatus.Running, request.RunId, id.Value, notice);
            }
        }, ct);
    }

    private sealed class LockPass(IClock clock)
    {
        private readonly HashSet<string> _expired = new(StringComparer.Ordinal);
        private DateTimeOffset _checkAt;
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

        public void Defer(EndpointWorkItem item, EndpointWorkItemState state)
        {
            if (!RetryingDuringWork && Expired(state, clock.UtcNow))
                _expired.Add(item.ActionId);
            Pending.Add((item, state));
        }

        public DateTimeOffset Next => Pending.Min(row => row.State.RetryAfterUtc!.Value);
        public string Message => $"{Pending.Count} temporarily locked. Waiting for access. " +
            string.Join(Environment.NewLine, Pending.Take(8).Select(row => row.State.LastFailureMessage));
    }

    private bool Locked(Exception ex) => ex is FileBusyException ||
        (_fs as IFileLockInspector)?.IsFileLocked(ex) == true;

    private static bool Expired(EndpointWorkItemState state, DateTimeOffset now) =>
        state.LockedSinceUtc is { } since && now - since >= FileBusyException.Limit;

    private void ThrowIfLockExpired(EndpointWorkItemState? previous, EndpointWorkItem item)
    {
        if (previous?.LockedSinceUtc is not null && Expired(previous, _clock.UtcNow))
            throw new FileBusyException(item.RelativePath, new IOException("The file lock deadline elapsed while waiting."));
    }

    private bool Parked(LockPass pass, EndpointWorkItem item, EndpointWorkItemState? state)
    {
        if (state?.LockedSinceUtc is null ||
            ((pass.RetryingDuringWork || !Expired(state, _clock.UtcNow)) && !(state.RetryAfterUtc > _clock.UtcNow)))
            return false;
        pass.Defer(item, state);
        return true;
    }

    private void RefreshLockNotice(EndpointWorkRequest request, LockPass pass)
    {
        if (!pass.RetryingDuringWork)
            return;
        if (pass.Pending.Count == 0)
            _lockNotices.TryRemove(request.OperationId, out _);
        else
            _lockNotices[request.OperationId] = pass.Message;
        _lastBatchProgress.TryRemove(request.OperationId, out _);
    }

    private async Task ParkAsync(string root, EndpointWorkRequest request, EndpointWorkItem item,
        EndpointWorkItemState? state, int attempt, string? proof, LockPass pass, Exception error, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var now = _clock.UtcNow;
        var since = state?.LockedSinceUtc ?? now;
        var count = Math.Min(MaxStorageRetryExponent, state?.StorageRetryCount ?? 0);
        var next = now.AddSeconds(1 << count);
        if (now < since + FileBusyException.Limit && next > since + FileBusyException.Limit)
            next = since + FileBusyException.Limit;

        var message = state?.LockedSinceUtc is not null ? state.LastFailureMessage : null;
        if (message is null && state is not null && Expired(state, now))
            message = $"{request.EndpointId.Value} — '{item.RelativePath}' locked since {since:u}.";
        if (message is null)
        {
            var path = request.OperationKind switch
            {
                EndpointOperationKind.SourceTransferBatch => item.SourcePath!,
                EndpointOperationKind.DestinationVerifyFinalizeBatch => item.DestinationPath!,
                _ => Path.Combine(request.RootPath!, item.RelativePath)
            };
            var inspector = _fs as IFileLockInspector;
            var users = inspector?.DescribeFileUsers(path);
            if (item.StagedPayloadPath is { } stage && users is null)
                users = inspector?.DescribeFileUsers(stage);
            message = FileWaitMessage.Describe(request.EndpointId.Value, path, since, error, users);
        }

        var problem = FailedItem(item, message, EndpointFailureKind.FileLocked, null, null);
        var saved = await WriteItemStateAsync(root, request, item, EndpointWorkItemStatus.WaitingForStorage,
            attempt, ct, proof, problem, count + 1, next, since);
        pass.Defer(item, saved);
        _lockNotices[request.OperationId] = pass.Message;
        if (pass.Pending.Count == 1)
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
        foreach (var (item, state) in pass.Pending.Where(row => Expired(row.State, now)))
        {
            var message = $"File lock timed out after {now - state.LockedSinceUtc!.Value:g}. " +
                $"No further access will be attempted for this action. {state.LastFailureMessage}";
            var failure = FailedItem(item, message, EndpointFailureKind.FileLocked, null, null);
            await WriteItemStateAsync(root, request, item, EndpointWorkItemStatus.Failed,
                state.AttemptCount, ct, state.SourceProofPath, failure, lockedSinceUtc: state.LockedSinceUtc);
        }
        pass.Pending.RemoveAll(row => Expired(row.State, now));
        var notice = "Settling expired file locks.";
        if (pass.Pending.Count != 0)
        {
            _lockNotices[request.OperationId] = notice = pass.Message;
            var item = pass.Pending[0].Item;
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
