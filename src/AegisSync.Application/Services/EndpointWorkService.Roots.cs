namespace AegisSync.Application;

// Only root probes participate in this wait. Journal, publication and payload errors
// retain their own recovery rules even when the underlying exception is identical.
public sealed partial class EndpointWorkService
{
    private sealed class RootBlocked(Exception cause) : Exception(cause.Message, cause);
    private sealed class RootUnavailable(Exception cause) : Exception(cause.Message, cause);

    private void RequireRootWindow(EndpointWorkRequest request)
    {
        _launch.RequireRecoveryWindow(request);
        if (_launch.RootWait(request.OperationId) is { } wait &&
            (_clock.UtcNow < wait.Since || _clock.UtcNow >= EndpointLockDeadline.For(wait, request.Waits)))
            throw new EndpointLaunchCoordinator.RecoveryExpiredException();
    }

    private T ProbeRoot<T>(EndpointWorkRequest request, Func<T> probe)
    {
        RequireRootWindow(request);
        try { return probe(); }
        catch (Exception ex) when (ex is FileStorageUnavailableException || Locked(ex))
        {
            throw new RootBlocked(ex);
        }
        catch (Exception ex) when (request.ExpectedSyncRoot is null &&
            request.OperationKind is EndpointOperationKind.MirrorSourceCheck or EndpointOperationKind.EnumerateAndHash or EndpointOperationKind.FileStats &&
            ex is IOException or UnauthorizedAccessException)
        {
            throw new RootUnavailable(ex);
        }
    }

    private bool RootAllowed(string jobs, EndpointWorkRequest request, IPathAllowlist policy)
    {
        var reviewed = request.TrackSyncRoot || request.ExpectedSyncRoot is not null ||
            request.OperationKind is EndpointOperationKind.MirrorSourceCheck or EndpointOperationKind.MirrorDestinationApply;
        if (!EndpointLaunchCoordinator.NeedsRootProbe(request))
            return true;
        if (!ProbeRoot(request, () => policy.IsAllowed(request.RootPath!)))
            return false;
        if (!reviewed)
            return true;
        var root = request.RootPath!;
        if (PathAllowlist.Contains(root, jobs) || PathAllowlist.Contains(jobs, root))
            return false;
        var physicalRoot = ProbeRoot(request, () => PathAllowlist.Normalize(_fs.ResolveStorageLocation(root).CanonicalPath));
        // A spool failure is not evidence that the source disappeared.
        var physicalSpool = PathAllowlist.Normalize(_fs.ResolveStorageLocation(jobs).CanonicalPath);
        return !PathAllowlist.Contains(physicalSpool, physicalRoot) && !PathAllowlist.Contains(physicalRoot, physicalSpool);
    }

    private async Task<ProcessOutcome> ParkRootAsync(string jobs, string workingPath, EndpointWorkRequest request,
        Exception error, IPathAllowlist policy, EndpointWorkRequest? stop, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var id = request.OperationId;
        var now = _clock.UtcNow;
        var wait = _launch.RootWait(id);
        if (wait is null)
        {
            if (error is not FileStorageUnavailableException)
                wait = request.Waits.FileLockMinutes == 0
                    ? new EndpointFileLock(".", now, error.Message)
                    : DescribeWait(request, ".", request.RootPath!, error, now, null);
            await _launch.SetRootWaitAsync(jobs, id, wait, ct);
        }
        // A signed pause may arrive inside the first probe. Persist the original lock
        // before acknowledging it, even when the watcher has cancelled the work token.
        if (stop is null && ObservesOperatorControl(request))
        {
            var control = await _operatorControl.ObserveAsync(jobs, request, ct);
            if (EndpointOperationControl.StopsWork(control, request))
                stop = control;
        }
        if (stop is not null)
            return await SettleOperatorControlAsync(jobs, workingPath, request, stop, policy, ct, error.Message);

        var next = now.AddSeconds(5);
        var message = $"Waiting for storage at '{request.RootPath}'. {error.Message}";
        _lockNotices.TryRemove(id, out _);
        if (wait is not null)
        {
            var deadline = EndpointLockDeadline.For(wait, request.Waits);
            if (_clock.UtcNow >= deadline)
                return await SettleExpiredRunAsync(jobs, request, workingPath, ct);
            if (next > deadline)
                next = deadline;
            _lockNotices[id] = message = $"Waiting for access to the sync root '{request.RootPath}'. {wait.Detail}";
        }
        _storageRetryAt[id] = next;
        _lastBatchProgress.TryRemove(id, out _);
        // CurrentPath on execution progress names a relative action, never an absolute root.
        await WriteProgressAsync(jobs, request, EndpointOperationStatus.Running, 2, ct, message: message);
        ReleaseRequestToIncoming(jobs, workingPath, id);
        return new ProcessOutcome(EndpointOperationStatus.Running, request.RunId, id.Value, message);
    }

    private async Task RootOpenedAsync(string jobs, EndpointWorkRequest request, CancellationToken ct)
    {
        var id = request.OperationId;
        RequireRootWindow(request);
        if (!EndpointLaunchCoordinator.NeedsRootProbe(request))
            return;
        var wasWaiting = _launch.RootWait(id) is not null;
        await _launch.SetRootWaitAsync(jobs, id, null, ct);
        if (!wasWaiting)
            return;
        _lockNotices.TryRemove(id, out _);
        _lastBatchProgress.TryRemove(id, out _);
        await WriteProgressAsync(jobs, request, EndpointOperationStatus.Running, 1, ct, message: "Sync root available.");
    }
}
