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
    IJobPauseController? control = null)
{
    // Write completion intent before the reports so recovery can finish a partially published outcome.
    public async Task<RunReport?> CompleteAsync(JobHandle job, JobStatus? requestedStatus, CancellationToken ct)
    {
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, ct);
        var intent = job.Metadata.PendingCompletion;
        if (intent is null && requestedStatus is null && states.Any(state => !ActionStates.IsTerminal(state.State)))
            return null;

        await job.EventLog.FlushAsync(ct);
        var report = await reportBuilder.BuildAsync(job, ct);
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
                    if (states.Any(state => state.State != ActionState.Finalized))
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
        report = await AttachPerformanceSummaryAsync(job, report, intent.Status, ct);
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
        await TryRecordPerformanceObservationsAsync(job, intent.Status, CancellationToken.None);
        return report;
    }

    public async Task<RunReport> WriteInterimAsync(JobHandle job, CancellationToken ct)
    {
        await job.EventLog.FlushAsync(ct);
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, ct);
        var report = await reportBuilder.BuildAsync(job, ct);
        await WriteArtifactsAsync(job, states, report, ct);
        return report;
    }

    private async Task WriteArtifactsAsync(
        JobHandle job, IReadOnlyList<ActionCurrentState> states, RunReport report, CancellationToken ct)
    {
        await jobStore.WriteCurrentStateAsync(job, states, report.CompletionRevision, ct);
        await jobStore.WriteReportAsync(job, "report.md", markdownWriter.Render(report), ct);
        await jobStore.WriteReportAsync(job, "report.json", jsonWriter.Render(report), ct);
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

    private async Task<RunReport> AttachPerformanceSummaryAsync(
        JobHandle job,
        RunReport report,
        JobStatus terminalStatus,
        CancellationToken cancellationToken)
    {
        try
        {
            var observations = await _performanceObservationBuilder.BuildAsync(job, terminalStatus, cancellationToken);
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

        foreach (var key in observations.Select(o => o.Key).Distinct())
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
        CancellationToken cancellationToken)
    {
        if (_performanceHistoryStore is null)
            return;

        try
        {
            var observations = await _performanceObservationBuilder.BuildAsync(job, terminalStatus, cancellationToken);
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
