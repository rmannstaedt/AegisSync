namespace AegisSync.Application;

// Startup recovery for orchestrator-owned jobs. For each non-terminal job in the store:
//   1. Reconcile against endpoint-work completed/failed artifacts.
//   2. Hand the job to the (resumable) staged plan executor — the wrapper skips terminal
//      actions and emits a "Resumed" event for mid-flight ones.
//   3. Replay the event log, write current-state.json and reports.
//   4. Mark the job with the terminal outcome reflected by the report.
// User-requested cancellation during recovery is terminal, writes partial artifacts, and
// marks the job Cancelled.
//
// Recovery is idempotent: a job that has nothing left to do after reconciliation finishes
// immediately and is marked with a terminal outcome.
public class OrchestratorJobRecoveryService
{
    private readonly IJobStore _jobStore;
    private readonly IStagedPlanExecutor _executor;
    private readonly OrchestratorJobReconciliationService _reconciliation;
    private readonly IClock _clock;
    private readonly ReportBuilder _reportBuilder;
    private readonly IMarkdownReportWriter _markdownReportWriter;
    private readonly IJsonReportWriter _jsonReportWriter;
    private readonly IPerformanceHistoryStore? _performanceHistoryStore;
    private readonly PerformanceObservationBuilder _performanceObservationBuilder;

    public OrchestratorJobRecoveryService(
        IJobStore jobStore,
        IStagedPlanExecutor executor,
        OrchestratorJobReconciliationService reconciliation,
        IClock clock,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter markdownReportWriter,
        IJsonReportWriter jsonReportWriter,
        IPerformanceHistoryStore? performanceHistoryStore = null,
        PerformanceObservationBuilder? performanceObservationBuilder = null)
    {
        _jobStore = jobStore;
        _executor = executor;
        _reconciliation = reconciliation;
        _clock = clock;
        _reportBuilder = reportBuilder;
        _markdownReportWriter = markdownReportWriter;
        _jsonReportWriter = jsonReportWriter;
        _performanceHistoryStore = performanceHistoryStore;
        _performanceObservationBuilder = performanceObservationBuilder ?? new PerformanceObservationBuilder();
    }

    public async Task<OrchestratorRecoveryReport> RecoverAsync(
        string endpointJobRoot,
        CancellationToken cancellationToken = default) =>
        await RecoverAsync(endpointJobRoot, [endpointJobRoot], cancellationToken);

    public async Task<OrchestratorRecoveryReport> RecoverAsync(
        string executionEndpointJobRoot,
        IReadOnlyList<string> reconciliationEndpointJobRoots,
        CancellationToken cancellationToken = default)
    {
        var summaries = await _jobStore.ListNonTerminalJobsAsync(cancellationToken);
        return await RecoverJobsAsync(
            summaries.OrderBy(s => s.CreatedAt).Select(s => s.RunId),
            executionEndpointJobRoot,
            reconciliationEndpointJobRoots,
            waitForBatchResults: false,
            cancellationToken);
    }

    // Probe only deferred runs, without loading their plans or replaying events while endpoints are busy.
    public Task<OrchestratorRecoveryReport> CompleteDeferredJobsAsync(
        IReadOnlyCollection<string> runIds,
        IReadOnlyList<string> endpointJobRoots,
        CancellationToken cancellationToken = default) =>
        RecoverJobsAsync(runIds, string.Empty, endpointJobRoots, waitForBatchResults: true, cancellationToken);

    private async Task<OrchestratorRecoveryReport> RecoverJobsAsync(
        IEnumerable<string> runIds,
        string executionEndpointJobRoot,
        IReadOnlyList<string> reconciliationEndpointJobRoots,
        bool waitForBatchResults,
        CancellationToken cancellationToken)
    {
        var recovered = new List<RecoveredJob>();

        foreach (var runId in runIds)
        {
            cancellationToken.ThrowIfCancellationRequested();

            JobHandle job;
            try
            {
                if (waitForBatchResults &&
                    !_reconciliation.HasTerminalCopyBatchArtifacts(runId, reconciliationEndpointJobRoots))
                    continue;

                job = await _jobStore.LoadJobAsync(runId, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                recovered.Add(new RecoveredJob(runId, RecoveryOutcome.LoadFailed, ex.Message));
                continue;
            }

            if (JobStatuses.IsTerminal(job.Metadata.Status))
            {
                recovered.Add(new RecoveredJob(runId, RecoveryOutcome.Completed, $"Job is already {job.Metadata.Status}."));
                continue;
            }

            ReconciliationOutcome reconcile;
            try
            {
                reconcile = await _reconciliation.ReconcileAsync(job, reconciliationEndpointJobRoots, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                recovered.Add(new RecoveredJob(runId, RecoveryOutcome.ReconcileFailed, ex.Message));
                continue;
            }

            try
            {
                if (_executor is IEndpointPreconditionedStagedPlanExecutor preconditionedExecutor)
                {
                    if (!TryCreateRecoveryDispatchPreconditions(
                        job.Metadata.ExecutionDispatchProof,
                        out var dispatchPreconditions,
                        out var dispatchProofError))
                    {
                        await FailRecoveredJobForMissingDispatchProofAsync(job, dispatchProofError, cancellationToken);
                        recovered.Add(new RecoveredJob(runId, RecoveryOutcome.ExecuteFailed, dispatchProofError));
                        continue;
                    }

                    await preconditionedExecutor.ExecuteAsync(
                        job,
                        executionEndpointJobRoot,
                        dispatchPreconditions!,
                        cancellationToken);
                }
                else
                {
                    await _executor.ExecuteAsync(job, executionEndpointJobRoot, cancellationToken);
                }

                var report = await WriteCurrentStateAndReportsAsync(job, cancellationToken);
                if (waitForBatchResults && report.Actions.Any(action => !ActionStates.IsTerminal(action.FinalState)))
                {
                    recovered.Add(new RecoveredJob(runId, RecoveryOutcome.Running, "Some actions still lack terminal evidence."));
                    continue;
                }

                var terminalStatus = JobOutcomeClassifier.TerminalStatusFor(report);
                await _jobStore.UpdateStatusAsync(
                    job,
                    terminalStatus,
                    JobActionFailureSummary.From(report.Summary),
                    cancellationToken);
                await TryRecordPerformanceObservationsAsync(job, terminalStatus, CancellationToken.None);

                recovered.Add(new RecoveredJob(
                    runId,
                    RecoveryOutcome.Completed,
                    $"Recorded {terminalStatus}. Reconciled {reconcile.SynthesizedEventCount} endpoint event(s). {FormatDispatchProof(job)}"));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await WriteCurrentStateAndReportsAsync(job, JobStatus.Cancelled, CancellationToken.None);
                }
                finally
                {
                    await _jobStore.UpdateStatusAsync(job, JobStatus.Cancelled, CancellationToken.None);
                    await TryRecordPerformanceObservationsAsync(job, JobStatus.Cancelled, CancellationToken.None);
                }
                recovered.Add(new RecoveredJob(
                    runId,
                    RecoveryOutcome.Cancelled,
                    "Cancelled via control channel."));
            }
            catch (OperationCanceledException) { throw; }
            catch (EndpointWorkStillRunningException ex)
            {
                var message = $"Reconciled {reconcile.SynthesizedEventCount} endpoint event(s); endpoint work is still running: {ex.Message}. {FormatDispatchProof(job)}";
                if (!waitForBatchResults)
                {
                    try
                    {
                        await WriteCurrentStateAndReportsAsync(job, JobStatus.Running, cancellationToken);
                        await _jobStore.UpdateStatusAsync(job, JobStatus.Running, cancellationToken);
                    }
                    catch (Exception artifactError) when (artifactError is IOException or UnauthorizedAccessException)
                    {
                        message += $" Could not write interim state: {artifactError.Message}";
                    }
                }
                recovered.Add(new RecoveredJob(runId, RecoveryOutcome.Running, message));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                recovered.Add(new RecoveredJob(runId, RecoveryOutcome.Running, $"Could not persist job completion yet: {ex.Message}"));
            }
            catch (Exception ex)
            {
                var message = await FailRecoveredJobAfterExecutionExceptionAsync(
                    job,
                    $"Recovered execution failed: {ex.Message}",
                    CancellationToken.None);
                recovered.Add(new RecoveredJob(runId, RecoveryOutcome.ExecuteFailed, message));
            }
        }

        return new OrchestratorRecoveryReport(recovered);
    }

    private async Task<RunReport> WriteCurrentStateAndReportsAsync(
        JobHandle job,
        CancellationToken cancellationToken) =>
        await WriteCurrentStateAndReportsAsync(job, terminalStatus: null, cancellationToken);

    private async Task<RunReport> WriteCurrentStateAndReportsAsync(
        JobHandle job,
        JobStatus? terminalStatus,
        CancellationToken cancellationToken)
    {
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
        await _jobStore.WriteCurrentStateAsync(job, states, cancellationToken);

        var report = await _reportBuilder.BuildAsync(job, cancellationToken);
        var performanceTerminalStatus = terminalStatus ?? JobOutcomeClassifier.TerminalStatusFor(report);
        report = await AttachPerformanceSummaryAsync(job, report, performanceTerminalStatus, cancellationToken);
        await _jobStore.WriteReportAsync(job, "report.md", _markdownReportWriter.Render(report), cancellationToken);
        await _jobStore.WriteReportAsync(job, "report.json", _jsonReportWriter.Render(report), cancellationToken);
        return report;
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

    private static bool TryCreateRecoveryDispatchPreconditions(
        JobExecutionDispatchProof? proof,
        out EndpointExecutionDispatchPreconditions? dispatchPreconditions,
        out string error)
    {
        dispatchPreconditions = null;
        if (proof is null)
        {
            error = "Endpoint dispatch proof is missing from durable job metadata; recovery will not dispatch endpoint work.";
            return false;
        }

        try
        {
            proof.Validate();
            dispatchPreconditions = new EndpointExecutionDispatchPreconditions(
                proof.DestinationSpaceProofSatisfied,
                proof.PlanSafetyProofSatisfied,
                proof.ProofId).Validate();
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            error = $"Endpoint dispatch proof is invalid in durable job metadata; recovery will not dispatch endpoint work: {ex.Message}";
            return false;
        }
    }

    private static string FormatDispatchProof(JobHandle job)
    {
        var proof = job.Metadata.ExecutionDispatchProof;
        if (proof is null)
            return "No autonomous dispatch proof is present.";

        var operationIds = proof.EndpointOperationIds is { Count: > 0 }
            ? string.Join(", ", proof.EndpointOperationIds)
            : "none";
        return $"Dispatch proof={proof.ProofId}; endpoint operations={operationIds}.";
    }

    private async Task FailRecoveredJobForMissingDispatchProofAsync(
        JobHandle job,
        string message,
        CancellationToken cancellationToken)
    {
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
        var stateByActionId = states.ToDictionary(s => s.ActionId);

        foreach (var action in job.Plan.Actions)
        {
            var fromState = stateByActionId.TryGetValue(action.ActionId, out var current)
                ? current.State
                : ActionState.Approved;
            if (ActionStates.IsTerminal(fromState))
                continue;

            await job.EventLog.AppendAsync(new ActionEvent
            {
                ActionId = action.ActionId,
                Timestamp = _clock.UtcNow,
                FromState = fromState,
                ToState = ActionState.Failed,
                Message = message,
                Details = new Dictionary<string, string>
                {
                    ["failureKind"] = "MissingExecutionDispatchProof"
                }
            }, cancellationToken);
        }

        var report = await WriteCurrentStateAndReportsAsync(job, JobStatus.Failed, cancellationToken);
        await _jobStore.UpdateStatusAsync(
            job,
            JobStatus.Failed,
            JobActionFailureSummary.From(report.Summary),
            cancellationToken);
        await TryRecordPerformanceObservationsAsync(job, JobStatus.Failed, CancellationToken.None);
    }

    private async Task<string> FailRecoveredJobAfterExecutionExceptionAsync(
        JobHandle job,
        string message,
        CancellationToken cancellationToken)
    {
        var resultMessage = message;
        var failureSummary = JobActionFailureSummary.None;
        try
        {
            await AppendFailedEventsForNonTerminalActionsAsync(
                job,
                message,
                "ExecutionException",
                cancellationToken);
            var report = await WriteCurrentStateAndReportsAsync(job, JobStatus.Failed, cancellationToken);
            failureSummary = JobActionFailureSummary.From(report.Summary);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            resultMessage =
                $"{message} Additionally, AegisSync could not write complete failure artifacts: {ex.Message}";
        }
        finally
        {
            await _jobStore.UpdateStatusAsync(
                job,
                JobStatus.Failed,
                failureSummary,
                CancellationToken.None);
            await TryRecordPerformanceObservationsAsync(job, JobStatus.Failed, CancellationToken.None);
        }

        return resultMessage;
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
            foreach (var observation in observations)
            {
                if (PerformanceHistoryPolicy.IsEligible(observation))
                    await _performanceHistoryStore.SaveObservationAsync(observation, cancellationToken);
            }
        }
        catch
        {
            // Performance history is diagnostic/estimation data. It must not change
            // recovery's durable terminal outcome.
        }
    }

    private async Task AppendFailedEventsForNonTerminalActionsAsync(
        JobHandle job,
        string message,
        string failureKind,
        CancellationToken cancellationToken)
    {
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
        var stateByActionId = states.ToDictionary(s => s.ActionId);

        foreach (var action in job.Plan.Actions)
        {
            var fromState = stateByActionId.TryGetValue(action.ActionId, out var current)
                ? current.State
                : ActionState.Approved;
            if (ActionStates.IsTerminal(fromState))
                continue;

            await job.EventLog.AppendAsync(new ActionEvent
            {
                ActionId = action.ActionId,
                Timestamp = _clock.UtcNow,
                FromState = fromState,
                ToState = ActionState.Failed,
                Message = message,
                Details = new Dictionary<string, string>
                {
                    ["failureKind"] = failureKind
                }
            }, cancellationToken);
        }
    }
}

public enum RecoveryOutcome
{
    Completed,
    Running,
    LoadFailed,
    ReconcileFailed,
    ExecuteFailed,
    Cancelled
}

public sealed record RecoveredJob(string RunId, RecoveryOutcome Outcome, string? Message);

public sealed record OrchestratorRecoveryReport(IReadOnlyList<RecoveredJob> Jobs);
