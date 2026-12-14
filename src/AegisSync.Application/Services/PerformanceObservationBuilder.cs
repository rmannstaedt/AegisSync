namespace AegisSync.Application;

// Extracts measurements from settled action history without making them completion evidence.
public sealed class PerformanceObservationBuilder
{
    public async Task<IReadOnlyList<PerformanceObservation>> BuildAsync(
        JobHandle job,
        JobStatus terminalStatus,
        CancellationToken cancellationToken = default)
    {
        var accumulator = Begin(job);
        if (accumulator is null)
            return [];
        await foreach (var ev in job.EventLog.ReadAllAsync(cancellationToken))
            accumulator.Observe(ev);
        return accumulator.Complete(terminalStatus);
    }

    internal Accumulator? Begin(JobHandle job) =>
        string.IsNullOrWhiteSpace(job.Metadata.ProfileId) || string.IsNullOrWhiteSpace(job.Metadata.FolderPairId) ||
        !job.Plan.Actions.Any(IsRunnableCopyAction) ? null : new(job);

    // Folds timing evidence into the same pass used for current state and report generation.
    internal sealed class Accumulator(JobHandle job)
    {
        private readonly Dictionary<string, ActionTiming> timings = job.Plan.Actions
            .Where(IsRunnableCopyAction).ToDictionary(action => action.ActionId, action => new ActionTiming(action),
                StringComparer.Ordinal);

        public void Observe(ActionEvent ev)
        {
            if (timings.TryGetValue(ev.ActionId, out var timing))
                timing.Observe(ev);
        }

        public IReadOnlyList<PerformanceObservation> Complete(JobStatus terminalStatus)
        {
            var completed = timings.Values.Count(t => t.TerminalState == ActionState.Finalized);
            var failed = timings.Values.Count(t =>
                t.TerminalState is ActionState.Failed or ActionState.DestinationVerificationFailed);
            var copyBytes = timings.Values
                .Where(t => t.TerminalState == ActionState.Finalized)
                .Sum(t => t.CopiedBytes);
            var verifyBytes = timings.Values
                .Where(t => t.TerminalState == ActionState.Finalized)
                .Sum(t => t.VerifiedBytes);
            var copySeconds = SumPositive(timings.Values.Select(t => t.CopySeconds));
            var verifySeconds = SumPositive(timings.Values.Select(t => t.VerifySeconds));
            var actionOverheadSeconds = AveragePositive(timings.Values.Select(t => t.ActionOverheadSeconds));
            var finalizationOverheadSeconds = AveragePositive(timings.Values.Select(t => t.FinalizationOverheadSeconds));
            var startedAt = timings.Values
                .Select(t => t.StartedAt)
                .Where(t => t is not null)
                .Select(t => t!.Value)
                .DefaultIfEmpty(job.Metadata.CreatedAt)
                .Min();
            var completedAt = timings.Values
                .Select(t => t.TerminalAt)
                .Where(t => t is not null)
                .Select(t => t!.Value)
                .DefaultIfEmpty(startedAt)
                .Max();
            var key = PerformanceHistoryKeyBuilder.TryBuild(
                job.Plan,
                job.Metadata.ProfileId,
                job.Metadata.FolderPairId,
                TransferModeFor(job));
            if (key is null)
                return [];

            return
            [
                new PerformanceObservation(
                    key,
                    RunId: job.RunId,
                    StartedAtUtc: startedAt,
                    CompletedAtUtc: completedAt,
                    CompletedFileActions: completed,
                    FailedFileActions: failed,
                    WasCancelled: terminalStatus == JobStatus.Cancelled,
                    CopyBytes: copyBytes,
                    CopySeconds: copySeconds,
                    VerifyBytes: verifyBytes,
                    VerifySeconds: verifySeconds,
                    ActionOverheadSeconds: actionOverheadSeconds,
                    FinalizationOverheadSeconds: finalizationOverheadSeconds,
                    Description: PerformanceHistoryKeyBuilder.Description(job.Plan))
            ];
        }
    }

    private static bool IsRunnableCopyAction(SyncAction action) =>
        action is
        {
            Type: SyncActionType.CopyNew or SyncActionType.CopyOverwrite,
            Approval: not PlanActionApproval.Ignore
        };

    private static string TransferModeFor(JobHandle job) =>
        string.IsNullOrWhiteSpace(job.Metadata.ExecutionDispatchProof?.ExecutorKind)
            ? PerformanceHistoryKeyBuilder.DefaultTransferMode
            : job.Metadata.ExecutionDispatchProof!.ExecutorKind!.Trim();

    private static double? SumPositive(IEnumerable<double?> values)
    {
        var positive = values
            .Where(v => v is > 0)
            .Select(v => v!.Value)
            .ToArray();
        return positive.Length == 0 ? null : positive.Sum();
    }

    private static double? AveragePositive(IEnumerable<double?> values)
    {
        var positive = values
            .Where(v => v is > 0)
            .Select(v => v!.Value)
            .ToArray();
        return positive.Length == 0 ? null : positive.Average();
    }

    // Keeps action timing information together while performance observation builder processes it.
    private sealed class ActionTiming
    {
        private readonly SyncAction _action;

        public ActionTiming(SyncAction action) => _action = action;

        public DateTimeOffset? StartedAt { get; private set; }
        public DateTimeOffset? CopyStartedAt { get; private set; }
        public DateTimeOffset? CopiedAt { get; private set; }
        public DateTimeOffset? VerificationStartedAt { get; private set; }
        public DateTimeOffset? FinalizationStartedAt { get; private set; }
        public DateTimeOffset? TerminalAt { get; private set; }
        public ActionState? TerminalState { get; private set; }
        public long CopiedBytes { get; private set; }

        public long VerifiedBytes =>
            TerminalState == ActionState.Finalized ? CopiedBytes : 0;

        public double? CopySeconds => DurationSeconds(CopyStartedAt, CopiedAt);

        public double? VerifySeconds => DurationSeconds(VerificationStartedAt, FinalizationStartedAt ?? TerminalAt);

        public double? FinalizationOverheadSeconds => DurationSeconds(FinalizationStartedAt, TerminalAt);

        public double? ActionOverheadSeconds
        {
            get
            {
                var seconds = 0d;
                if (CopiedAt is { } copiedAt &&
                    VerificationStartedAt is { } verificationStartedAt &&
                    verificationStartedAt > copiedAt)
                {
                    seconds += (verificationStartedAt - copiedAt).TotalSeconds;
                }

                return seconds > 0 ? seconds : null;
            }
        }

        public void Observe(ActionEvent ev)
        {
            StartedAt = StartedAt is null || ev.Timestamp < StartedAt
                ? ev.Timestamp
                : StartedAt;

            if (ev.ToState == ActionState.CopyingToStaging && CopyStartedAt is null)
                CopyStartedAt = ev.Timestamp;
            if (ev.ToState == ActionState.CopiedToStaging)
            {
                CopiedAt = ev.Timestamp;
                CopiedBytes = ReadCopiedBytes(ev, _action);
            }
            if (ev.ToState == ActionState.DestinationVerifying && VerificationStartedAt is null)
                VerificationStartedAt = ev.Timestamp;
            if (ev.ToState == ActionState.Finalizing && FinalizationStartedAt is null)
                FinalizationStartedAt = ev.Timestamp;
            if (ActionStates.IsTerminal(ev.ToState))
            {
                TerminalAt = ev.Timestamp;
                TerminalState = ev.ToState;
                if (ev.ToState == ActionState.Finalized && CopiedBytes <= 0)
                    CopiedBytes = ReadCopiedBytes(ev, _action);
            }
        }

        private static long ReadCopiedBytes(ActionEvent ev, SyncAction action)
        {
            if (ev.Details is not null &&
                ev.Details.TryGetValue("bytes", out var raw) &&
                long.TryParse(
                    raw,
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var bytes) &&
                bytes > 0)
            {
                return bytes;
            }

            return action.ExpectedSizeBytes ?? 0L;
        }

        private static double? DurationSeconds(DateTimeOffset? start, DateTimeOffset? end) =>
            start is { } s && end is { } e && e > s
                ? (e - s).TotalSeconds
                : null;
    }
}
