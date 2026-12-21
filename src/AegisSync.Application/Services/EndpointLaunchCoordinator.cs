namespace AegisSync.Application;

// The endpoint host exclusively owns the spool. Serialize journal updates, never payload work.
// A parked operation keeps its launch slot even when it yields a worker or the service restarts.
internal sealed class EndpointLaunchCoordinator(IEndpointWorkArtifactStore artifacts, IClock clock, TimeProvider time)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile EndpointRunCheckpoint? _current;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, EndpointFileLock>
        _unpublishedRootWaits = new();

    public async Task<EndpointAdmission> EnterAsync(string root, EndpointWorkRequest work,
        EndpointWorkRequest? control, CancellationToken ct)
    {
        if (work.OperationKind == EndpointOperationKind.CancelOperation)
            return EndpointAdmission.Ready;

        await _gate.WaitAsync(ct);
        try
        {
            var id = work.OperationId.Value;
            var launch = work.OrchestratorId.Value + "/" + GroupedRunId.Launch(work.RunId ?? id);
            var current = _current ??= await RestoreAsync(root, work.EndpointId, ct);
            if (current.EndpointId != work.EndpointId.Value)
                throw new InvalidDataException("Endpoint run journal is bound to another endpoint.");
            if (current.Claims.Any(c => c.Launch != launch))
                return EndpointAdmission.Busy;

            var now = clock.UtcNow;
            var saved = current.Claims.SingleOrDefault(c => c.OperationId == id);
            if (saved is not null && saved.Signature != work.Authorization?.Signature)
                throw new InvalidDataException("The signed endpoint request changed while the launch was active.");

            var claim = saved ?? await InitialClaimAsync(root, work, launch, now, ct);
            if (claim.PausedAt is { } paused)
            {
                if (control?.ControlMode == JobControlMode.Pause && control.ControlRevision >= claim.PauseRevision)
                    return EndpointAdmission.AcknowledgePause;
                if (control?.ControlMode is not (JobControlMode.Resume or JobControlMode.Cancel))
                    return EndpointAdmission.Busy;
                if (control.ControlRevision <= claim.PauseRevision || now < paused)
                    return EndpointAdmission.Busy;
                var excluded = ConfirmedPause(control, claim.PauseRevision, paused, now);
                var interruption = claim.InterruptedAt;
                if (interruption > paused)
                    return EndpointAdmission.Busy;
                claim = claim with { PausedAt = null, PauseRevision = null, InterruptedAt = interruption + excluded, LastActive = now };
            }

            // A remote timestamp cannot push the local deadline forward. A future local
            // checkpoint, in contrast, means the clock moved backwards across a restart.
            var anchor = saved is null && claim.InterruptedAt is null && work.RecoveryHours > 0
                ? (work.RequestedAt > now ? now : work.RequestedAt) : claim.InterruptedAt;
            // A requeued claim has not resumed uninterrupted work. Check again on every admission.
            if (anchor is { } since && RecoveryWindow.Closed(since, now, work.RecoveryHours))
                return EndpointAdmission.Expired;

            // A failed wait write must be retried before probing, even if another claim
            // has since checkpointed the launch. Expiry can settle directly from records.
            if (_unpublishedRootWaits.TryGetValue(work.OperationId, out var pending))
            {
                if (now < pending.Since || now >= EndpointLockDeadline.For(pending, work.Waits))
                    return EndpointAdmission.Expired;
                claim = claim with { RootWait = pending, RootProbeStartedAt = null };
            }
            else if (NeedsRootProbe(work) && claim.RootWait is null && claim.RootProbeStartedAt is null)
                claim = claim with { RootProbeStartedAt = now };

            if (claim != saved)
                await SaveAsync(root, current, claim, ct);
            _unpublishedRootWaits.TryRemove(work.OperationId, out _);
            return EndpointAdmission.Ready;
        }
        finally { _gate.Release(); }
    }

    internal static bool NeedsRootProbe(EndpointWorkRequest work) =>
        work.ExpectedSyncRoot is not null || work.OperationKind is EndpointOperationKind.EnumerateAndHash or
            EndpointOperationKind.FileStats or EndpointOperationKind.MirrorSourceCheck or EndpointOperationKind.MirrorDestinationApply;

    private async Task<EndpointRunClaim> InitialClaimAsync(string root, EndpointWorkRequest work, string launch,
        DateTimeOffset now, CancellationToken ct)
    {
        var id = work.OperationId.Value;
        var prior = await artifacts.TryReadRecoveredClaimAsync(EndpointJobLayout.RecoveredClaimPath(root, id), ct);
        if (prior is null)
            return new(id, launch, work.Authorization?.Signature, now);

        // A legacy working request predates the active journal. Keep the signed request time
        // across every parked pass. Only actual resumption can clear this conservative anchor.
        if (prior.EndpointId != work.EndpointId.Value || prior.OperationId != id || prior.RunId != (work.RunId ?? id) ||
            prior.Signature is not null && prior.Signature != work.Authorization?.Signature ||
            prior.InterruptedAt is not null && prior.InterruptedAt != work.RequestedAt)
            throw new InvalidDataException("Recovered endpoint ownership does not match the authorized request.");
        return new(id, launch, work.Authorization?.Signature, now, work.RequestedAt);
    }

    private static TimeSpan ConfirmedPause(EndpointWorkRequest control, long? revision,
        DateTimeOffset paused, DateTimeOffset now)
    {
        // The latest control may replace several unseen tickets. Only signed, non-overlapping
        // pauses after local acknowledgement count. Older tickets can prove one adjacent interval.
        if (control.Pauses is not { Count: > 0 } periods)
            return revision == control.ControlRevision - 1 && control.RequestedAt > paused && control.RequestedAt <= now
                ? control.RequestedAt - paused : TimeSpan.Zero;
        var excluded = TimeSpan.Zero;
        foreach (var period in periods)
            if (period.End > paused && period.End <= now)
                excluded += period.End - (period.Start > paused ? period.Start : paused);
        return excluded;
    }

    private async Task<EndpointRunCheckpoint> RestoreAsync(string root, EndpointIdentity endpoint, CancellationToken ct)
    {
        var saved = await artifacts.ReadRunAsync(EndpointJobLayout.ActiveRun(root), ct);
        if (saved is null)
            return new(1, endpoint.Value, []);
        if (saved.Version != 1 || saved.EndpointId != endpoint.Value || saved.Claims is null)
            throw new InvalidDataException("Unrecognized endpoint run checkpoint.");
        var pending = new List<EndpointRunClaim>();
        foreach (var claim in saved.Claims)
        {
            if (claim.LastActive == default || string.IsNullOrWhiteSpace(claim.Launch) ||
                claim.RootProbeStartedAt is { } started && (started == default || claim.RootWait is not null) ||
                claim.RootWait is { } wait && (wait.RelativePath != "." || wait.Since == default ||
                    wait.RecordWait is not null || string.IsNullOrWhiteSpace(wait.Detail)) ||
                pending.Any(c => c.Launch != claim.Launch || c.OperationId == claim.OperationId))
                throw new InvalidDataException("Invalid endpoint run ownership.");
            var operation = EndpointOperationId.Parse(claim.OperationId);
            if (await EndpointCessationEvidence.ReadAsync(artifacts, root, operation, endpoint, ct, cessationOnly: true) is not null)
                continue;
            pending.Add(claim with { InterruptedAt = claim.InterruptedAt ?? claim.LastActive });
        }
        // The probe might have observed a lock just before process loss. The durable
        // start is the latest safe fallback when the precise observation did not reach disk.
        foreach (var claim in pending)
            if (claim.RootProbeStartedAt is { } since)
                _unpublishedRootWaits[EndpointOperationId.Parse(claim.OperationId)] =
                    new(".", since, "Root access was interrupted before the outcome was recorded.");
        return saved with { Claims = pending.ToArray() };
    }

    public async Task TrackAsync(string root, EndpointOperationId operation, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { await UpdateAsync(root, operation, false, null, ct); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Retry next tick. A crash can only shorten recovery to the last durable checkpoint.
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    // Unwind to journal-only settlement. Expiry is never a retryable payload failure.
    internal sealed class RecoveryExpiredException : Exception;

    public EndpointFileLock? RootWait(EndpointOperationId operation) =>
        _unpublishedRootWaits.GetValueOrDefault(operation) ??
        _current?.Claims.FirstOrDefault(c => c.OperationId == operation.Value)?.RootWait;

    public async Task SetRootWaitAsync(string root, EndpointOperationId operation, EndpointFileLock? wait, CancellationToken ct)
    {
        if (wait is not null)
            _unpublishedRootWaits.TryAdd(operation, wait);
        await _gate.WaitAsync(ct);
        try
        {
            var current = _current ?? throw new InvalidOperationException("Missing endpoint launch.");
            var claim = current.Claims.Single(c => c.OperationId == operation.Value);
            await SaveAsync(root, current, claim with { RootWait = wait, RootProbeStartedAt = null }, ct);
            _unpublishedRootWaits.TryRemove(operation, out _);
        }
        finally { _gate.Release(); }
    }

    // Admission may precede a long lane wait or a failed attempt. Read the latest
    // immutable checkpoint so a genuinely resumed operation can run without a time limit.
    public void RequireRecoveryWindow(EndpointWorkRequest request)
    {
        var claim = _current?.Claims.FirstOrDefault(c => c.OperationId == request.OperationId.Value);
        if (claim?.InterruptedAt is { } since && RecoveryWindow.Closed(since, clock.UtcNow, request.RecoveryHours))
            throw new RecoveryExpiredException();
    }

    public async Task RecordResumptionAsync(string root, EndpointOperationId operation, CancellationToken ct)
    {
        // The journal is immutable between writes. Skip the lock for ordinary uninterrupted batches.
        if (_current?.Claims.Any(c => c.OperationId == operation.Value && c.InterruptedAt is not null) != true)
            return;
        await _gate.WaitAsync(ct);
        try
        {
            var current = _current;
            var claim = current.Claims.SingleOrDefault(c => c.OperationId == operation.Value);
            if (claim is { InterruptedAt: not null, PausedAt: null })
                await SaveAsync(root, current, claim with { LastActive = clock.UtcNow, InterruptedAt = null }, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task UpdateAsync(string root, EndpointOperationId operation, bool stopped, long? pauseRevision, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var current = _current;
            var previous = current?.Claims.SingleOrDefault(c => c.OperationId == operation.Value);
            if (current is null || previous is null)
                return;
            if (stopped)
            {
                var next = current with { Claims = current.Claims.Where(c => c != previous).ToArray() };
                await PersistAsync(root, next, ct);
                _unpublishedRootWaits.TryRemove(operation, out _);
                return;
            }
            var now = clock.UtcNow;
            if (pauseRevision is null && (previous.PausedAt is not null || now - previous.LastActive < TimeSpan.FromMinutes(1)))
                return;
            await SaveAsync(root, current, previous with
            {
                LastActive = now, PausedAt = pauseRevision is null ? null : previous.PausedAt ?? now,
                PauseRevision = pauseRevision,
                RootProbeStartedAt = pauseRevision is null ? previous.RootProbeStartedAt : null
            }, ct);
        }
        finally { _gate.Release(); }
    }

    private Task SaveAsync(string root, EndpointRunCheckpoint current, EndpointRunClaim claim, CancellationToken ct) =>
        PersistAsync(root, current with
        {
            Claims = [.. current.Claims.Where(c => c.OperationId != claim.OperationId), claim]
        }, ct);

    private async Task PersistAsync(string root, EndpointRunCheckpoint next, CancellationToken ct)
    {
        await artifacts.WriteRunAsync(EndpointJobLayout.ActiveRun(root), next, ct);
        _current = next;
    }
}

internal enum EndpointAdmission { Ready, Busy, Expired, AcknowledgePause }

internal static class RecoveryWindow
{
    public static bool Closed(DateTimeOffset anchor, DateTimeOffset now, int hours) =>
        anchor == default || AutomaticRecovery.Expired(now - anchor, hours);

    public static bool Closed(JobMetadata metadata, JobControlIntent? control, DateTimeOffset now)
    {
        if (metadata.Status != JobStatus.Created && !metadata.OrchestratorExecutionInterrupted && metadata.InterruptedAt is null)
            return false;
        var anchor = metadata.InterruptedAt ?? metadata.CreatedAt;
        if (control is null)
            return Closed(anchor, now, metadata.RecoveryHours);
        if (anchor == default || anchor > now)
            return true;
        var elapsed = now - anchor;
        foreach (var pause in control?.Pauses ?? [])
        {
            if (pause.End <= anchor)
                continue;
            if (pause.End > now || pause.End < pause.Start)
                return true;
            elapsed -= pause.End - (pause.Start > anchor ? pause.Start : anchor);
            anchor = pause.End;
        }
        return AutomaticRecovery.Expired(elapsed, metadata.RecoveryHours);
    }
}
