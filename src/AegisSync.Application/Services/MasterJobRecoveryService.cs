namespace AegisSync.Application;

// Phase 7: master-host startup recovery. For each non-terminal job in the store:
//   1. Reconcile against the endpoint's completed/failed/abandoned artifacts.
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

    public OrchestratorJobRecoveryService(
        IJobStore jobStore,
        IStagedPlanExecutor executor,
        OrchestratorJobReconciliationService reconciliation,
        IClock clock,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter markdownReportWriter,
        IJsonReportWriter jsonReportWriter)
    {
        _jobStore = jobStore;
        _executor = executor;
        _reconciliation = reconciliation;
        _clock = clock;
        _reportBuilder = reportBuilder;
        _markdownReportWriter = markdownReportWriter;
        _jsonReportWriter = jsonReportWriter;
    }

    public async Task<MasterRecoveryReport> RecoverAsync(
        string endpointJobsFolder,
        CancellationToken cancellationToken = default) =>
        await RecoverAsync(endpointJobsFolder, [endpointJobsFolder], cancellationToken);

    public async Task<MasterRecoveryReport> RecoverAsync(
        string executionEndpointJobsFolder,
        IReadOnlyList<string> reconciliationEndpointJobsFolders,
        CancellationToken cancellationToken = default)
    {
        var summaries = await _jobStore.ListNonTerminalJobsAsync(cancellationToken);
        var recovered = new List<RecoveredJob>();

        foreach (var summary in summaries.OrderBy(s => s.CreatedAt))
        {
            cancellationToken.ThrowIfCancellationRequested();

            JobHandle job;
            try
            {
                job = await _jobStore.LoadJobAsync(summary.RunId, cancellationToken);
            }
            catch (Exception ex)
            {
                recovered.Add(new RecoveredJob(summary.RunId, RecoveryOutcome.LoadFailed, ex.Message));
                continue;
            }

            ReconciliationOutcome reconcile;
            try
            {
                reconcile = await _reconciliation.ReconcileAsync(job, reconciliationEndpointJobsFolders, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                recovered.Add(new RecoveredJob(summary.RunId, RecoveryOutcome.ReconcileFailed, ex.Message));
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
                        recovered.Add(new RecoveredJob(summary.RunId, RecoveryOutcome.ExecuteFailed, dispatchProofError));
                        continue;
                    }

                    await preconditionedExecutor.ExecuteAsync(
                        job,
                        executionEndpointJobsFolder,
                        dispatchPreconditions!,
                        cancellationToken);
                }
                else
                {
                    await _executor.ExecuteAsync(job, executionEndpointJobsFolder, cancellationToken);
                }

                var report = await WriteCurrentStateAndReportsAsync(job, cancellationToken);
                await _jobStore.UpdateStatusAsync(job, JobOutcomeClassifier.TerminalStatusFor(report), cancellationToken);

                recovered.Add(new RecoveredJob(
                    summary.RunId,
                    RecoveryOutcome.Completed,
                    $"Reconciled {reconcile.SynthesizedEventCount} endpoint event(s)."));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await WriteCurrentStateAndReportsAsync(job, CancellationToken.None);
                }
                finally
                {
                    await _jobStore.UpdateStatusAsync(job, JobStatus.Cancelled, CancellationToken.None);
                }
                recovered.Add(new RecoveredJob(
                    summary.RunId,
                    RecoveryOutcome.Cancelled,
                    "Cancelled via control channel."));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                recovered.Add(new RecoveredJob(summary.RunId, RecoveryOutcome.ExecuteFailed, ex.Message));
            }
        }

        return new MasterRecoveryReport(recovered);
    }

    private async Task<RunReport> WriteCurrentStateAndReportsAsync(JobHandle job, CancellationToken cancellationToken)
    {
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
        await _jobStore.WriteCurrentStateAsync(job, states, cancellationToken);

        var report = await _reportBuilder.BuildAsync(job, cancellationToken);
        await _jobStore.WriteReportAsync(job, "report.md", _markdownReportWriter.Render(report), cancellationToken);
        await _jobStore.WriteReportAsync(job, "report.json", _jsonReportWriter.Render(report), cancellationToken);
        return report;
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

        await WriteCurrentStateAndReportsAsync(job, cancellationToken);
        await _jobStore.UpdateStatusAsync(job, JobStatus.Failed, cancellationToken);
    }
}

public sealed class MasterJobRecoveryService : OrchestratorJobRecoveryService
{
    public MasterJobRecoveryService(
        IJobStore jobStore,
        IStagedPlanExecutor executor,
        MasterJobReconciliationService reconciliation,
        IClock clock,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter markdownReportWriter,
        IJsonReportWriter jsonReportWriter)
        : base(jobStore, executor, reconciliation, clock, reportBuilder, markdownReportWriter, jsonReportWriter)
    {
    }
}

public enum RecoveryOutcome
{
    Completed,
    LoadFailed,
    ReconcileFailed,
    ExecuteFailed,
    Cancelled
}

public sealed record RecoveredJob(string RunId, RecoveryOutcome Outcome, string? Message);

public sealed record MasterRecoveryReport(IReadOnlyList<RecoveredJob> Jobs);
