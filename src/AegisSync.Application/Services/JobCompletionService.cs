namespace AegisSync.Application;

// Writes terminal evidence and reports before publishing the completed job revision.
internal sealed class JobCompletionService(
    IJobPublicationStore jobStore,
    IClock _clock,
    ReportBuilder reportBuilder,
    IMarkdownReportWriter markdownWriter,
    IJsonReportWriter jsonWriter,
    IPerformanceHistoryStore? _performanceHistoryStore,
    PerformanceObservationBuilder _performanceObservationBuilder,
    TwoWayRunVerification? twoWay = null,
    IJobPauseController? control = null,
    IEndpointDispatchLifetime? operations = null)
{
    // A terminal action (or an empty pending list on restart) cannot release the sibling direction.
    internal async Task<bool> WritersStoppedAsync(JobHandle job, CancellationToken ct)
    {
        if (job.Metadata.ExecutionDispatchProof is not { } proof ||
            proof.EndpointOperationIds.Count == 0 && proof.EndpointRoutes.Count == 0)
            return true;
        if (operations is null || proof.EndpointOperationIds.Count == 0)
            throw new EndpointWorkStillRunningException("Endpoint lifetime inspection is unavailable. Reservations remain held.");
        if (control?.CurrentIntent(job.RunId) is { Mode: JobControlMode.Cancel, Acknowledged: false })
            return false;

        foreach (var route in EndpointDispatchRoutes.For(job.RunId, proof))
        {
            try
            {
                if (await operations.InspectAsync(job.JobFolder, route, ct) == EndpointDispatchState.Unknown)
                    return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new EndpointWorkStillRunningException($"Cannot verify cessation of {route.OperationId}: {ex.Message}", ex);
            }
        }
        return true;
    }

    // Write completion intent before the reports so recovery can finish a partially published outcome.
    public async Task<RunReport?> CompleteAsync(JobHandle job, JobStatus? requestedStatus, CancellationToken ct,
        string? unverifiedReason = null,
        Func<IReadOnlyList<ActionCurrentState>, CancellationToken, Task<ReconciliationOutcome>>? verifyPending = null)
    {
        if (!await WritersStoppedAsync(job, ct))
            return null;
        var intent = job.Metadata.PendingCompletion;
        var timing = _performanceObservationBuilder.Begin(job);
        (IReadOnlyList<ActionCurrentState> states, RunReport report) snapshot;
        string? dispute = null;
        try
        {
            if (intent is null)
                await job.EventLog.FlushAsync(ct);
            snapshot = await reportBuilder.BuildSnapshotAsync(job, ct, timing);
        }
        catch (Exception ex) when (intent is not null && ex is InvalidDataException or FileNotFoundException)
        {
            // The journal is diagnostic evidence. Leave it intact, with no synthetic transitions.
            snapshot = reportBuilder.WithoutJournal(job, ct);
            dispute = $"The pending report cannot be reconstructed. {ex.Message}";
        }
        var (states, report) = snapshot;
        if (intent is null && requestedStatus is null && states.Any(state => !ActionStates.IsTerminal(state.State)))
            return null;

        var evidence = CompletionEvidence.Snapshot(job, report, ct);
        var bindingMatches = intent is not null && intent.Summary == report.Summary &&
            intent.SnapshotRevision == evidence && CompletionEvidence.Bind(intent, evidence) == intent.EvidenceRevision;
        if (intent is not null && !bindingMatches)
            dispute ??= "The plan, terminal action evidence or saved decision differs from the pending report.";

        var status = intent?.Status ?? requestedStatus ?? JobOutcomeClassifier.TerminalStatusFor(report);
        if (status == JobStatus.Completed)
            dispute ??= MissingTransferProof(job, report, ct);
        if (dispute is null && intent?.Status == JobStatus.Completed &&
            job.Metadata.ExecutionDispatchProof is { EndpointOperationIds.Count: > 0 })
        {
            // Validate the very same snapshot the report will publish. In Fast mode the
            // approved plan alone cannot distinguish two internally consistent digests.
            if (verifyPending is null)
                throw new EndpointWorkStillRunningException("Pending completion needs endpoint confirmation.");
            dispute = (await verifyPending(states, ct)).DisputedEvidence;
        }
        if (dispute is not null)
        {
            status = JobStatus.Unverified;
            unverifiedReason = dispute;
            if (intent is not null && (intent.Status != JobStatus.Unverified || !bindingMatches))
                intent = await RecordDisputeAsync(job, intent, evidence, report.Summary, dispute, ct);
        }
        intent = await PreparePublicationAsync(job, report, evidence, intent, status, unverifiedReason, ct);
        if (intent is null)
            return null;

        var observations = CompleteTiming(timing, intent.Status);
        report = await AttachPerformanceSummaryAsync(report, observations, ct);
        report = report with
        {
            CompletionRevision = intent.Revision,
            TerminalStatus = intent.Status,
            GeneratedAt = intent.RecordedAt,
            BaselineGeneration = intent.BaselineGeneration,
            BaselineFailure = intent.BaselineFailure,
            UnverifiedReason = intent.UnverifiedReason
        };
        await WriteArtifactsAsync(job, states, report, ct);
        await jobStore.WriteCompletionAsync(job, intent, JobActionFailureSummary.From(report.Summary), ct);
        operations?.ReleaseSettledRun(job.RunId);
        await TryRecordPerformanceObservationsAsync(job, intent.Status, observations, CancellationToken.None);
        return report;
    }

    private async Task<JobCompletion?> PreparePublicationAsync(JobHandle job, RunReport report, string evidence,
        JobCompletion? intent, JobStatus status, string? unverifiedReason, CancellationToken ct)
    {
        if (intent is null)
        {
            string? generation = null;
            string? baselineFailure = null;
            if (job.Plan.SyncMode == SyncMode.TwoWay && status == JobStatus.Completed)
            {
                var verification = twoWay ?? throw new InvalidOperationException("The two-way settlement service is unavailable.");
                if (control?.CurrentIntent(job.RunId) is { } start && (start.Mode != JobControlMode.Resume || !start.Acknowledged))
                    return null;
                try
                {
                    generation = await verification.StageVerifiedSettlementAsync(job, report, evidence, ct,
                        new EndpointPublicationGuard(job.Metadata, _clock, control));
                }
                catch (InvalidDataException ex)
                {
                    status = JobStatus.Failed;
                    baselineFailure = ex.Message;
                }
                if (control?.CurrentIntent(job.RunId) is { } finish && (finish.Mode != JobControlMode.Resume || !finish.Acknowledged))
                    return null;
                // Root probes can publish new requests after the first cessation check.
                // Even a failed probe may still be retiring its request.
                if (!await WritersStoppedAsync(job, ct))
                    return null;
            }
            intent = new JobCompletion(Guid.NewGuid(), status, _clock.UtcNow, generation, baselineFailure,
                unverifiedReason, Summary: report.Summary);
            intent = await RecordIntentAsync(job, intent, evidence, ct);
        }

        if (intent.BaselineGeneration is not null)
        {
            var verification = twoWay ?? throw new InvalidOperationException("The two-way settlement service is unavailable.");
            try
            {
                await verification.PublishSettlementAsync(job, intent, ct);
            }
            catch (Exception ex) when (job.Metadata.PendingCompletion == intent &&
                ex is InvalidDataException or FileNotFoundException or DirectoryNotFoundException)
            {
                intent = await RecordDisputeAsync(job, intent, evidence, report.Summary,
                    $"Cannot prove the saved settlement. {ex.Message}", ct);
            }
        }
        return intent;
    }

    private async Task<JobCompletion> RecordIntentAsync(JobHandle job, JobCompletion intent, string evidence, CancellationToken ct)
    {
        intent = intent with { SnapshotRevision = evidence, EvidenceRevision = CompletionEvidence.Bind(intent, evidence) };
        await jobStore.WriteCompletionAsync(job, intent, publishedOutcome: null, ct);
        return intent;
    }

    private Task<JobCompletion> RecordDisputeAsync(JobHandle job, JobCompletion intent, string evidence,
        RunReportSummary summary, string reason, CancellationToken ct) =>
        RecordIntentAsync(job, new JobCompletion(Guid.NewGuid(), JobStatus.Unverified, _clock.UtcNow,
            UnverifiedReason: reason, SupersedesRevision: job.Metadata.DisputedCompletion?.Revision ?? intent.Revision,
            Summary: summary), evidence, ct);

    private static string? MissingTransferProof(JobHandle job, RunReport report, CancellationToken ct)
    {
        if (job.Metadata.ExecutionDispatchProof is not { EndpointOperationIds.Count: > 0 })
            return null;
        for (var index = 0; index < job.Plan.Actions.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var action = job.Plan.Actions[index];
            if (PlanExecutionAdmission.IsApprovedCopy(action) &&
                !EndpointCompletionEvidence.MatchesReport(job, action, report.Actions[index]))
                return $"Finalization evidence is incomplete for {action.ActionId}.";
        }
        return null;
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
