namespace AegisSync.Application;

// The journal remains authoritative. Its compact checkpoint can be lost and rebuilt.
public sealed class ProgressTrackingActionEventLog(
    IActionEventLog journal, SyncPlan plan, IJobProgressCheckpointStore store,
    bool useAdaptiveEta = false, PerformanceHistoryKey? historyKey = null) : IActionEventLog
{
    private JobProgressCheckpoint? _checkpoint;
    private Dictionary<string, SyncAction>? _actions;
    private long? _publishedAt;

    public IAsyncEnumerable<ActionEvent> ReadAllAsync(CancellationToken cancellationToken = default) =>
        journal.ReadAllAsync(cancellationToken);

    public Task<ActionEventPage> ReadPageAsync(long position, int limit, CancellationToken cancellationToken = default) =>
        journal.ReadPageAsync(position, limit, cancellationToken);

    public void InvalidateProgressCheckpoint() => _checkpoint = null;

    internal async Task RebuildAsync(JobMetadata metadata, CancellationToken cancellationToken)
    {
        await RestoreAsync(cancellationToken, rebuild: true);
        if (JobStatuses.IsTerminal(metadata.Status))
            _checkpoint = _checkpoint!.Settled(metadata);
        await store.WriteAsync(_checkpoint!, cancellationToken);
    }

    public async Task AppendAsync(ActionEvent ev, CancellationToken cancellationToken = default)
    {
        await RestoreAsync(cancellationToken);
        if (ev.RelativePath is null && _actions!.TryGetValue(ev.ActionId, out var action))
            ev = ev with { RelativePath = action.RelativePath.Value };
        var position = await journal.AppendWithPositionAsync(ev, cancellationToken);
        Apply(ev);
        _checkpoint = _checkpoint! with { Position = position };
        if (_publishedAt is null || TimeProvider.System.GetElapsedTime(_publishedAt.Value) >= TimeSpan.FromSeconds(2))
            await PublishAsync(cancellationToken);
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        await journal.FlushAsync(cancellationToken);
        if (_checkpoint is not null)
            await PublishAsync(cancellationToken);
    }

    private async Task RestoreAsync(CancellationToken cancellationToken, bool rebuild = false)
    {
        if (_checkpoint is not null)
            return;

        _actions ??= plan.Actions.ToDictionary(action => action.ActionId, StringComparer.Ordinal);
        _checkpoint = rebuild ? NewCheckpoint() : await store.ReadAsync(cancellationToken) ?? NewCheckpoint();
        while (true)
        {
            var page = await journal.ReadPageAsync(_checkpoint.Position, 256, cancellationToken);
            if (page.ResetRequired)
            {
                _checkpoint = NewCheckpoint();
                continue;
            }
            foreach (var ev in page.Events)
                Apply(ev);
            _checkpoint = _checkpoint with { Position = page.NextPosition };
            if (!page.HasMore)
                break;
        }
    }

    private JobProgressCheckpoint NewCheckpoint() =>
        JobProgressCheckpoint.Initial(plan) with { UseAdaptiveEta = useAdaptiveEta, HistoryKey = historyKey };

    private void Apply(ActionEvent ev)
    {
        if (!CurrentStateReplay.IsReplayable(ev))
            return;
        var checkpoint = _checkpoint!;
        if (ev.FromState != ev.ToState)
        {
            var old = (int)ev.FromState;
            checkpoint.Counts[old] = Math.Max(0, checkpoint.Counts[old] - 1);
            checkpoint.Counts[(int)ev.ToState]++;
        }
        if (!_actions!.TryGetValue(ev.ActionId, out var action) || !PlanExecutionAdmission.IsApprovedCopy(action))
            return;
        var size = Math.Max(0, action.ExpectedSizeBytes ?? 0);

        var copy = ApplyPhase(checkpoint.Copy, ev, size, "bytesCopied", IsCopied, ActionState.CopyingToStaging);
        var verify = ApplyPhase(checkpoint.Verify, ev, size, "verifyBytes",
            state => state == ActionState.Finalized, ActionState.DestinationVerifying);
        _checkpoint = checkpoint with { Copy = copy, Verify = verify, LastSampleAt = ev.Timestamp };
    }

    private static bool IsCopied(ActionState state) =>
        state is ActionState.CopiedToStaging or ActionState.DestinationVerifying or ActionState.Finalizing or
            ActionState.Finalized or ActionState.DestinationVerificationFailed;

    private static JobPhaseCheckpoint ApplyPhase(
        JobPhaseCheckpoint phase, ActionEvent ev, long size, string byteField,
        Func<ActionState, bool> credited, ActionState activeState)
    {
        if (ev.ToState == activeState && ev.Details?.TryGetValue(byteField, out var raw) == true &&
            long.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out var observed))
        {
            var bytes = Math.Clamp(observed, 0, size);
            var previous = phase.Attempt;
            double? rate = null;
            if (previous?.ActionId == ev.ActionId && bytes >= previous.Bytes)
            {
                var elapsed = (ev.Timestamp - previous.ObservedAt).TotalSeconds;
                rate = elapsed > 0 && bytes > previous.Bytes ? (bytes - previous.Bytes) / elapsed / 1_048_576 : previous.MegabytesPerSecond;
            }
            return phase with { Attempt = new(ev.ActionId, bytes, ev.Timestamp, rate) };
        }
        if (ev.ToState == activeState && ev.FromState != activeState)
            return phase with { Attempt = new(ev.ActionId, 0, ev.Timestamp, null) };

        var wasCredited = credited(ev.FromState);
        var newlyCredited = !wasCredited && credited(ev.ToState);
        var newlyRetired = !wasCredited && !ActionStates.IsTerminal(ev.FromState) &&
            (newlyCredited || ActionStates.IsTerminal(ev.ToState));
        var restarted = wasCredited && ev.ToState == ActionState.Approved;
        if (newlyCredited || newlyRetired || restarted || phase.Attempt?.ActionId == ev.ActionId && ev.ToState != activeState)
        {
            double? completedRate = phase.ObservedRate;
            if (newlyCredited && phase.Attempt is { } attempt && attempt.ActionId == ev.ActionId)
            {
                var elapsed = (ev.Timestamp - attempt.ObservedAt).TotalSeconds;
                completedRate = attempt.MegabytesPerSecond ?? (elapsed > 0 ? size / elapsed / 1_048_576 : completedRate);
            }
            return phase with
            {
                CreditedBytes = Math.Clamp(phase.CreditedBytes + (newlyCredited ? size : restarted ? -size : 0), 0, phase.TotalBytes),
                RetiredBytes = Math.Clamp(phase.RetiredBytes + (newlyRetired ? size : restarted ? -size : 0), 0, phase.TotalBytes),
                Backlog = newlyRetired || restarted ? phase.Backlog.Adjust(size, restarted ? 1 : -1) : phase.Backlog,
                Attempt = phase.Attempt?.ActionId == ev.ActionId ? null : phase.Attempt,
                Timing = (newlyRetired || restarted) && phase.Timing?.Last.Active?.ActionId == ev.ActionId
                    ? phase.Timing with { Last = phase.Timing.Last with { Active = null } }
                    : phase.Timing,
                ObservedRate = completedRate
            };
        }
        return phase;
    }

    private async Task PublishAsync(CancellationToken cancellationToken)
    {
        try
        {
            await store.WriteAsync(_checkpoint!, cancellationToken);
            _publishedAt = TimeProvider.System.GetTimestamp();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Report readers can use the previous checkpoint while the journal continues.
        }
    }
}
