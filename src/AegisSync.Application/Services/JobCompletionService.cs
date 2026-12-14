namespace AegisSync.Application;

// Writes terminal evidence and reports before publishing the completed job revision.
internal sealed class JobCompletionService(
    IJobStore jobStore,
    IClock _clock,
    ReportBuilder reportBuilder,
    IMarkdownReportWriter markdownWriter,
    IJsonReportWriter jsonWriter,
    IPerformanceHistoryStore? _performanceHistoryStore,
    PerformanceObservationBuilder _performanceObservationBuilder,
    TwoWayRunVerification? twoWay = null,
    IJobPauseController? control = null,
    IJobOperationCache? operations = null)
{
    // Write completion intent before the reports so recovery can finish a partially published outcome.
    public async Task<RunReport?> CompleteAsync(JobHandle job, JobStatus? requestedStatus, CancellationToken ct)
    {
        await job.EventLog.FlushAsync(ct);
        var timing = _performanceObservationBuilder.Begin(job);
        var (states, report) = await reportBuilder.BuildSnapshotAsync(job, ct, timing);
        var intent = job.Metadata.PendingCompletion;
        if (intent is null && requestedStatus is null && states.Any(state => !ActionStates.IsTerminal(state.State)))
            return null;

        if (intent is null)
        {
            var status = requestedStatus ?? JobOutcomeClassifier.TerminalStatusFor(report);
            string? generation = null;
            string? baselineFailure = null;
            if (job.Plan.SyncMode == SyncMode.TwoWay && status == JobStatus.Completed)
            {
                var verification = twoWay ?? throw new InvalidOperationException("The two-way settlement service is unavailable.");
                if (control?.CurrentIntent(job.RunId) is { } start && (start.Mode != JobControlMode.Resume || !start.Acknowledged))
                    return null;
                try
                {
                    var skipped = job.Plan.Actions.Where(action => action.Approval == PlanActionApproval.Ignore)
                        .Select(action => action.ActionId).ToHashSet(StringComparer.Ordinal);
                    if (states.Any(state => state.State != ActionState.Finalized &&
                            !(state.State == ActionState.Skipped && skipped.Contains(state.ActionId))))
                        throw new InvalidDataException("A two-way action lacks verified finalization evidence.");
                    generation = await verification.StageVerifiedSettlementAsync(job, ct);
                }
                catch (InvalidDataException ex)
                {
                    status = JobStatus.Failed;
                    baselineFailure = ex.Message;
                }
                if (control?.CurrentIntent(job.RunId) is { } finish && (finish.Mode != JobControlMode.Resume || !finish.Acknowledged))
                    return null;
            }
            intent = new JobCompletion(Guid.NewGuid(), status, _clock.UtcNow, generation, baselineFailure);
            await jobStore.WriteCompletionAsync(job, intent, publishedOutcome: null, ct);
        }

        if (intent.BaselineGeneration is { } settled)
        {
            var verification = twoWay ?? throw new InvalidOperationException("The two-way settlement service is unavailable.");
            await verification.PublishSettlementAsync(job, settled, ct);
        }
        var observations = CompleteTiming(timing, intent.Status);
        report = await AttachPerformanceSummaryAsync(report, observations, ct);
        report = report with
        {
            CompletionRevision = intent.Revision,
            TerminalStatus = intent.Status,
            GeneratedAt = intent.RecordedAt,
            BaselineGeneration = intent.BaselineGeneration,
            BaselineFailure = intent.BaselineFailure
        };
        await WriteArtifactsAsync(job, states, report, ct);
        await jobStore.WriteCompletionAsync(job, intent, JobActionFailureSummary.From(report.Summary), ct);
        operations?.ReleaseSettledRun(job.RunId);
        await TryRecordPerformanceObservationsAsync(job, intent.Status, observations, CancellationToken.None);
        return report;
    }

    public async Task<RunReport> WriteInterimAsync(JobHandle job, CancellationToken ct)
    {
        await job.EventLog.FlushAsync(ct);
        var (states, report) = await reportBuilder.BuildSnapshotAsync(job, ct);
        await WriteArtifactsAsync(job, states, report, ct);
        return report;
    }

    private async Task WriteArtifactsAsync(
        JobHandle job, IReadOnlyList<ActionCurrentState> states, RunReport report, CancellationToken ct)
    {
        await jobStore.WriteCurrentStateAsync(job, states, report.CompletionRevision, ct);
        await jobStore.WriteReportAsync(job, "report.md", report, markdownWriter, ct);
        await jobStore.WriteReportAsync(job, "report.json", report, jsonWriter, ct);
    }

    public async Task MarkUnfinishedActionsFailedAsync(JobHandle job, string message, string failureKind, CancellationToken ct)
    {
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, ct);
        var ignored = job.Plan.Actions.Where(action => action.Approval == PlanActionApproval.Ignore)
            .Select(action => action.ActionId).ToHashSet(StringComparer.Ordinal);
        foreach (var state in states.Where(state => !ActionStates.IsTerminal(state.State)))
        {
            var skipped = ignored.Contains(state.ActionId);
            await job.EventLog.AppendAsync(new ActionEvent
            {
                ActionId = state.ActionId,
                Timestamp = _clock.UtcNow,
                FromState = state.State,
                ToState = skipped ? ActionState.Skipped : ActionState.Failed,
                Message = skipped ? "Skipped by user during plan review." : message,
                Details = skipped ? null : new Dictionary<string, string> { ["failureKind"] = failureKind }
            }, ct);
        }
    }

    private static IReadOnlyList<PerformanceObservation> CompleteTiming(
        PerformanceObservationBuilder.Accumulator? timing, JobStatus status)
    {
        try { return timing?.Complete(status) ?? []; }
        catch (Exception ex) when (ex is ArithmeticException or ArgumentException or InvalidOperationException)
        {
            // Diagnostics cannot prevent a verified outcome from being published.
            return [];
        }
    }

    private async Task<RunReport> AttachPerformanceSummaryAsync(
        RunReport report,
        IReadOnlyList<PerformanceObservation> observations,
        CancellationToken cancellationToken)
    {
        try
        {
            if (observations.Count == 0)
                return report;

            var existingHistory = await TryLoadExistingHistoryAsync(observations, cancellationToken);
            var summary = new RunReportPerformanceSummaryBuilder()
                .Build(observations, existingHistory, _clock.UtcNow);
            return summary is null ? report : report with { Performance = summary };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return report;
        }
    }

    private async Task<IReadOnlyDictionary<PerformanceHistoryKey, PerformanceHistoryRecord?>> TryLoadExistingHistoryAsync(
        IReadOnlyList<PerformanceObservation> observations,
        CancellationToken cancellationToken)
    {
        var records = new Dictionary<PerformanceHistoryKey, PerformanceHistoryRecord?>();
        if (_performanceHistoryStore is null)
            return records;

        foreach (var key in observations.Select(o => o.Key).Where(PerformanceHistoryPolicy.CanUseForHistory).Distinct())
        {
            try
            {
                records[key] = await _performanceHistoryStore.TryLoadAsync(key, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                records[key] = null;
            }
        }

        return records;
    }

    private async Task TryRecordPerformanceObservationsAsync(
        JobHandle job,
        JobStatus terminalStatus,
        IReadOnlyList<PerformanceObservation> observations,
        CancellationToken cancellationToken)
    {
        if (_performanceHistoryStore is null)
            return;

        try
        {
            var checkpoint = await jobStore.ReadProgressAsync(job.RunId, cancellationToken);
            var timing = checkpoint is { UseAdaptiveEta: true } && terminalStatus != JobStatus.Cancelled &&
                (checkpoint.Copy.Timing is not null || checkpoint.Verify.Timing is not null)
                ? new AdaptiveRunTiming(checkpoint.Copy.Timing?.Completed, checkpoint.Verify.Timing?.Completed)
                : null;
            foreach (var observation in observations)
            {
                if (PerformanceHistoryPolicy.IsEligible(observation))
                    await _performanceHistoryStore.SaveObservationAsync(
                        observation with { AdaptiveTiming = timing }, cancellationToken);
            }
        }
        catch
        {
            // Performance history is diagnostic/estimation data. It must not change
            // recovery's durable terminal outcome.
        }
    }
}
