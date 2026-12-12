namespace AegisSync.Application;

// Writes terminal evidence and reports before publishing the completed job revision.
internal sealed class JobCompletionService(
    IJobStore jobStore,
    IClock _clock,
    ReportBuilder reportBuilder,
    IMarkdownReportWriter markdownWriter,
    IJsonReportWriter jsonWriter,
    IPerformanceHistoryStore? _performanceHistoryStore,
    PerformanceObservationBuilder _performanceObservationBuilder)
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
            intent = new JobCompletion(Guid.NewGuid(), requestedStatus ?? JobOutcomeClassifier.TerminalStatusFor(report), _clock.UtcNow);
            await jobStore.WriteCompletionAsync(job, intent, publishedOutcome: null, ct);
        }

        report = await AttachPerformanceSummaryAsync(job, report, intent.Status, ct);
        report = report with
        {
            CompletionRevision = intent.Revision,
            TerminalStatus = intent.Status,
            GeneratedAt = intent.RecordedAt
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
