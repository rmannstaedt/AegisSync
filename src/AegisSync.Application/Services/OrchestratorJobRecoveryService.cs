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
    private readonly IClock _clock;
    private readonly IStagedPlanExecutor _executor;
    private readonly OrchestratorJobReconciliationService _reconciliation;
    private readonly JobCompletionService _completion;
    private readonly IJobPauseController? _jobControl;
    private readonly bool _canInspectWriters;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Routes, long Sample)> _twoWayPolls =
        new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _lastProgressObservation =
        new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DeferredRunRows> _deferredRows =
        new(StringComparer.Ordinal);

    public OrchestratorJobRecoveryService(
        IJobStore jobStore,
        IStagedPlanExecutor executor,
        OrchestratorJobReconciliationService reconciliation,
        IClock clock,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter markdownReportWriter,
        IJsonReportWriter jsonReportWriter,
        IPerformanceHistoryStore? performanceHistoryStore = null,
        PerformanceObservationBuilder? performanceObservationBuilder = null,
        IJobPauseController? jobControl = null,
        TwoWayRunVerification? twoWayVerification = null,
        IEndpointDispatchLifetime? operations = null)
    {
        _jobStore = jobStore;
        _clock = clock;
        _executor = executor;
        _reconciliation = reconciliation;
        _jobControl = jobControl;
        _canInspectWriters = operations is not null;
        _completion = new JobCompletionService(jobStore, clock, reportBuilder, markdownReportWriter, jsonReportWriter,
            performanceHistoryStore, performanceObservationBuilder ?? new PerformanceObservationBuilder(), twoWayVerification, jobControl, operations);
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
        var summaries = await _jobStore.InspectActiveJobsAsync(cancellationToken);
        return await RecoverJobsAsync(
            summaries.OrderBy(s => s.CreatedAt).Select(s => s.RunId),
            executionEndpointJobRoot,
            reconciliationEndpointJobRoots,
            waitForBatchResults: false,
            cancellationToken, summaries);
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
        CancellationToken cancellationToken,
        IReadOnlyList<JobSummary>? active = null)
    {
        var jobs = runIds.Distinct(StringComparer.Ordinal).ToArray();
        // Share one ownership decision across a pass. Progress-only polls need no history walk.
        var owner = new Lazy<Task<JobSummary?>>(async () =>
            (active ?? await _jobStore.InspectActiveJobsAsync(cancellationToken))
                .Where(j => j.Owner == JobOwner.Orchestrator)
                .OrderBy(j => j.CreatedAt).ThenBy(j => j.RunId, StringComparer.Ordinal).FirstOrDefault());
        var recovered = new RecoveredJob?[jobs.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, jobs.Length),
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 4 }, async (index, ct) =>
        {
            var runId = jobs[index];

            try
            {
                recovered[index] = await RecoverJobAsync(
                    runId, executionEndpointJobRoot, reconciliationEndpointJobRoots, waitForBatchResults, owner, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                recovered[index] = new RecoveredJob(runId, RecoveryOutcome.Running, $"Recovery will retry: {ex.Message}");
            }
            catch (EndpointWorkStillRunningException ex)
            {
                recovered[index] = new RecoveredJob(runId, RecoveryOutcome.Running, ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                recovered[index] = new RecoveredJob(runId, RecoveryOutcome.ReconcileFailed, ex.Message);
            }
        });

        return new OrchestratorRecoveryReport(recovered.OfType<RecoveredJob>().ToArray());
    }

    private async Task<RecoveredJob?> RecoverJobAsync(
        string runId, string executionEndpointJobRoot, IReadOnlyList<string> endpointRoots,
        bool waitForBatchResults, Lazy<Task<JobSummary?>> owner, CancellationToken ct)
    {
        JobMetadata metadata;
        try { metadata = await _jobStore.ReadMetadataAsync(runId, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new RecoveredJob(runId, RecoveryOutcome.LoadFailed, ex.Message);
        }
        if (metadata.Owner != JobOwner.Orchestrator)
            return new RecoveredJob(runId, RecoveryOutcome.SkippedOwnership, "The run does not have Orchestrator ownership.");

        if (JobStatuses.IsTerminal(metadata.Status))
        {
            _twoWayPolls.TryRemove(runId, out _);
            _reconciliation.FileWaits.Clear(runId);
            _reconciliation.Observations.Clear(runId);
        }
        else if (waitForBatchResults)
            await _reconciliation.ObserveOtherWaitsAsync(metadata, endpointRoots, ct);
        var intent = _jobControl?.CurrentIntent(runId);
        if (metadata.PendingCompletion is null && intent is { Mode: JobControlMode.Pause } or { Acknowledged: false })
        {
            _reconciliation.Observations.Clear(runId);
            return new RecoveredJob(runId, RecoveryOutcome.Running, intent!.Phase ?? "Waiting for operator control.");
        }

        if (waitForBatchResults && metadata is { Status: JobStatus.Running, OrchestratorExecutionInterrupted: false,
                PendingCompletion: null, LastUpdatedAt: { } updated } && _clock.UtcNow - updated >= TimeSpan.FromMinutes(1)
            && _jobStore is IRunActivityCheckpoint activity)
        {
            await using var lease = await _jobStore.TryAcquireRunWriterAsync(runId, ct);
            if (lease is not null)
                await activity.CheckpointAsync(runId, ct);
        }

        IReadOnlySet<string>? progressActions = null;
        OrchestratorJobReconciliationService.ProgressObservation? observation = null;
        var observingWork = false;
        if (waitForBatchResults && intent?.Mode != JobControlMode.Cancel)
        {
            if (JobStatuses.IsTerminal(metadata.Status))
            {
                _lastProgressObservation.TryRemove(runId, out _);
                _deferredRows.TryRemove(runId, out _);
                return new RecoveredJob(runId, RecoveryOutcome.Completed, $"Job is already {metadata.Status}.");
            }
            if (metadata.PendingCompletion is null && metadata.PlannedActions >= 10_000 &&
                metadata.ExecutionDispatchProof is { EndpointRoutes.Count: > 0 } routes)
            {
                var count = _reconciliation.CountTerminalRoutes(routes, endpointRoots);
                var interval = TimeSpan.FromSeconds(Math.Clamp(10 + metadata.PlannedActions / 10_000, 10, 60));
                if (_twoWayPolls.TryGetValue(runId, out var previous) && previous.Routes == count &&
                    TimeProvider.System.GetElapsedTime(previous.Sample) < interval)
                    return null;
                _twoWayPolls[runId] = (count, TimeProvider.System.GetTimestamp());
            }
            if (metadata.PendingCompletion is null && metadata.ExecutionDispatchProof is { } dispatchProof &&
                dispatchProof.EndpointOperationIds.Contains(EndpointCopyBatchOperations.SourceFor(runId).Value) &&
                !_reconciliation.HasTerminalCopyBatchArtifacts(runId, dispatchProof.SourceSide, endpointRoots) &&
                (_executor is not IEndpointPreconditionedStagedPlanExecutor endpoint ||
                 !endpoint.NeedsCopyBatchDelivery(runId)))
            {
                observingWork = true;
                observation = await _reconciliation.ReadProgressAsync(runId, dispatchProof, endpointRoots, metadata.Waits, ct);
                var interval = TimeSpan.FromSeconds(Math.Clamp(10 + metadata.PlannedActions / 10_000, 10, 60));
                if (!_lastProgressObservation.TryGetValue(runId, out var last) || TimeProvider.System.GetElapsedTime(last) >= interval)
                    progressActions = observation.Actions;
                if (progressActions is not { Count: > 0 } && observation is { Copy: null, Verify: null })
                    return null;
            }
        }

        // A live writer can still be waiting for an endpoint to retire its request
        // after publishing a result. Observation must not depend on acquiring its lease.
        if (observation is null && !JobStatuses.IsTerminal(metadata.Status) &&
            metadata.ExecutionDispatchProof is { EndpointOperationIds.Count: > 0, EndpointRoutes.Count: 0 } observedProof)
            observation = await _reconciliation.ReadProgressAsync(runId, observedProof, endpointRoots, metadata.Waits, ct);
        await using var writer = await _jobStore.TryAcquireRunWriterAsync(runId, ct);
        if (writer is null)
            return new RecoveredJob(runId, RecoveryOutcome.Running, "Another worker owns the run.");
        metadata = await _jobStore.ReadMetadataAsync(runId, ct);
        if (JobStatuses.IsTerminal(metadata.Status))
        {
            _deferredRows.TryRemove(runId, out _);
            _lastProgressObservation.TryRemove(runId, out _);
            return new RecoveredJob(runId, RecoveryOutcome.Completed, $"Job is already {metadata.Status}.");
        }
        if (metadata.Owner != JobOwner.Orchestrator)
            return new RecoveredJob(runId, RecoveryOutcome.SkippedOwnership, "The run does not have Orchestrator ownership.");

        if (observation is not null && (observation.Copy is not null || observation.Verify is not null))
            await _jobStore.ObserveEndpointTimingAsync(runId, observation.Copy, observation.Verify, ct);
        if (observingWork && progressActions is not { Count: > 0 })
            return null;

        if (metadata.PendingCompletion is null && progressActions is { Count: > 0 })
        {
            if (!_deferredRows.TryGetValue(runId, out var rows))
            {
                // Large active plans each need an index. Bound the number retained by a process.
                if (_deferredRows.Count >= 8)
                    return null;
                rows = new DeferredRunRows(await _jobStore.LoadJobAsync(runId, ct));
                _deferredRows[runId] = rows;
            }
            _lastProgressObservation[runId] = TimeProvider.System.GetTimestamp();
            var selected = await rows.SelectAsync(metadata, progressActions, ct);
            var observed = await _reconciliation.ReconcileAsync(selected.Job, endpointRoots, selected.States, ct);
            if (observed.DisputedEvidence is { } problem)
            {
                _reconciliation.Observations.Verifying(runId, true);
                return new RecoveredJob(runId, RecoveryOutcome.Running, problem);
            }
            await RecordResumptionAsync(metadata, observed, ct);
            return null;
        }
        _deferredRows.TryRemove(runId, out _);
        _lastProgressObservation.TryRemove(runId, out _);

        JobHandle job;
        try
        {
            // Persist the original anchor before changing Created to Running, including a
            // deferred first attempt. A later heartbeat must never renew this window.
            if (metadata.Status == JobStatus.Created || !waitForBatchResults && metadata.Status == JobStatus.Running)
                await _jobStore.RecordOrchestratorInterruptionAsync(runId, ct);
            job = await _jobStore.LoadJobAsync(runId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new RecoveredJob(runId, RecoveryOutcome.LoadFailed, ex.Message);
        }

        if (JobStatuses.IsTerminal(job.Metadata.Status))
            return new RecoveredJob(runId, RecoveryOutcome.Completed, $"Job is already {job.Metadata.Status}.");
        if (job.Metadata.Owner != JobOwner.Orchestrator)
            return new RecoveredJob(runId, RecoveryOutcome.SkippedOwnership, "The run does not have Orchestrator ownership.");

        if (job.Metadata.PendingCompletion is { } pending)
        {
            _reconciliation.Observations.Verifying(runId, true);
            if (!IsRejectedBeforeDispatch(job.Metadata, pending) && _executor is IEndpointPreconditionedStagedPlanExecutor &&
                (job.Plan.SyncMode == SyncMode.TwoWay || PlanExecutionAdmission.HasDestinationWrites(job.Plan)) &&
                !TryCreateRecoveryDispatchPreconditions(job, out _, out var pendingProblem))
                return new RecoveredJob(runId, RecoveryOutcome.Running,
                    $"Cannot confirm the original endpoint assignments. Reservations remain held. {pendingProblem}");
            return await FinishAsync(job, pending.Status, "Published the pending completion.", ct, endpointRoots);
        }

        job = await OrchestratorRunEvents.OpenAsync(job, ct);
        EndpointExecutionDispatchPreconditions? dispatch = null;
        if (_executor is IEndpointPreconditionedStagedPlanExecutor &&
            !TryCreateRecoveryDispatchPreconditions(job, out dispatch, out var proofError))
        {
            // Created precedes every dispatch. A running endpoint can outlive its orchestrator,
            // so bad local evidence cannot end its lease, even during cancellation.
            if (job.Metadata.Status != JobStatus.Created)
            {
                _reconciliation.Observations.Verifying(runId, true);
                return new RecoveredJob(runId, RecoveryOutcome.Running,
                    $"Recovery requires the original dispatch evidence. Reservations remain held. {proofError}");
            }

            await _completion.MarkUnfinishedActionsFailedAsync(job, proofError, "MissingExecutionDispatchProof", ct);
            return await FinishAsync(job, JobStatus.Failed, proofError, ct);
        }

        var reconcile = await _reconciliation.ReconcileAsync(job, endpointRoots, ct);
        if (reconcile.DisputedEvidence is { } dispute)
        {
            _reconciliation.Observations.Verifying(runId, true);
            // Stale or incomplete proof never authorizes another dispatch. A valid terminal
            // envelope with no outstanding requests lets us publish the uncertainty immediately.
            if (!_canInspectWriters || job.Metadata.ExecutionDispatchProof is not { EndpointOperationIds.Count: > 0 } ||
                !await _completion.WritersStoppedAsync(job, ct))
                return new RecoveredJob(runId, RecoveryOutcome.Running, dispute);
            return await FinishAsync(job, JobStatus.Unverified, dispute, ct);
        }
        _reconciliation.Observations.Verifying(runId, false);
        if (_jobControl?.CurrentIntent(runId) is { Mode: JobControlMode.Cancel, Acknowledged: true })
            return await FinishAsync(job, JobStatus.Cancelled, "Endpoint cancellation acknowledged.", ct);
        if (await RecordResumptionAsync(job.Metadata, reconcile, ct))
            job = await OrchestratorRunEvents.OpenAsync(await _jobStore.LoadJobAsync(runId, ct), ct);
        // A restart may read existing proof indefinitely, but must never regenerate a stale request.
        if (RecoveryWindow.Closed(job.Metadata, _jobControl?.CurrentIntent(runId), _clock.UtcNow))
        {
            const string expired = "The automatic recovery window has closed. No more work can be dispatched.";
            if (!await _completion.WritersStoppedAsync(job, ct))
                return new RecoveredJob(runId, RecoveryOutcome.Running, $"{expired} Awaiting endpoint evidence.");
            await _completion.MarkUnfinishedActionsFailedAsync(job, expired, "RecoveryWindowClosed", ct);
            return await FinishAsync(job, null, expired, ct);
        }
        // A pre-upgrade store can contain several independent active runs. Only one launch
        // can resume dispatch. Existing evidence and control acknowledgements remain observable.
        if (_executor is IEndpointPreconditionedStagedPlanExecutor)
        {
            var first = await owner.Value;
            if (first is null)
                return new RecoveredJob(runId, RecoveryOutcome.Running, "Waiting for confirmed launch ownership.");
            if (GroupedRunId.Launch(first.RunId) != GroupedRunId.Launch(runId))
                return new RecoveredJob(runId, RecoveryOutcome.Running, $"Waiting for active job {first.RunId}.");
        }
        if (job.Metadata.Status == JobStatus.Created && dispatch is not null)
            await _jobStore.UpdateStatusAsync(job, JobStatus.Running, ct);
        try
        {
            if (_executor is IEndpointPreconditionedStagedPlanExecutor endpointExecutor)
                await endpointExecutor.ExecuteAsync(job, executionEndpointJobRoot, dispatch!, ct);
            else
                await _executor.ExecuteAsync(job, executionEndpointJobRoot, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return await FinishAsync(job, JobStatus.Cancelled, "Cancelled via control channel.", CancellationToken.None);
        }
        catch (EndpointWorkStillRunningException ex)
        {
            if (!waitForBatchResults)
            {
                await _completion.WriteInterimAsync(job, ct);
                await _jobStore.UpdateStatusAsync(job, JobStatus.Running, ct);
            }

            return new RecoveredJob(runId, RecoveryOutcome.Running,
                $"Reconciled {reconcile.SynthesizedEventCount} endpoint event(s); endpoint work is still running: {ex.Message}. {FormatDispatchProof(job)}");
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or IOException or UnauthorizedAccessException))
        {
            var message = $"Execution could not continue: {ex.Message}";
            if (!await _completion.WritersStoppedAsync(job, ct))
                return new RecoveredJob(runId, RecoveryOutcome.Running, $"{message} Waiting for endpoint settlement.");
            await _completion.MarkUnfinishedActionsFailedAsync(job, message, "ExecutionException", ct);
            return await FinishAsync(job, JobStatus.Failed, message, ct);
        }

        return await FinishAsync(job, null,
            $"Reconciled {reconcile.SynthesizedEventCount} endpoint event(s). {FormatDispatchProof(job)}", ct);
    }

    private async Task<bool> RecordResumptionAsync(JobMetadata metadata, ReconciliationOutcome result, CancellationToken ct)
    {
        // Only a new, durably recorded success can separate outages. Replaying a failed attempt,
        // rediscovering old evidence or reconciling after expiry cannot renew execution authority.
        if (!result.Resumed || metadata.Status != JobStatus.Running || metadata.InterruptedAt is not { } interruption ||
            _jobStore is not IRunActivityCheckpoint activity ||
            RecoveryWindow.Closed(metadata, _jobControl?.CurrentIntent(metadata.RunId), _clock.UtcNow))
            return false;
        await activity.RecordResumptionAsync(metadata.RunId, interruption, ct);
        return true;
    }

    private async Task<RecoveredJob> FinishAsync(JobHandle job, JobStatus? requestedStatus, string message, CancellationToken ct,
        IReadOnlyList<string>? pendingRoots = null)
    {
        var report = await _completion.CompleteAsync(job, requestedStatus, ct,
            requestedStatus == JobStatus.Unverified ? message : null,
            pendingRoots is null ? null : (states, token) => _reconciliation.ReconcileAsync(job, pendingRoots, states, token));
        if (report is null)
            return new RecoveredJob(job.RunId, RecoveryOutcome.Running, "Some actions still lack terminal evidence.");

        _lastProgressObservation.TryRemove(job.RunId, out _);
        _reconciliation.Observations.Clear(job.RunId);
        _twoWayPolls.TryRemove(job.RunId, out _);
        var outcome = report.TerminalStatus switch
        {
            JobStatus.Cancelled => RecoveryOutcome.Cancelled,
            JobStatus.Unverified => RecoveryOutcome.Unverified,
            JobStatus.Failed => RecoveryOutcome.ExecuteFailed,
            _ => RecoveryOutcome.Completed
        };
        return new RecoveredJob(job.RunId, outcome, report.UnverifiedReason ?? message);
    }

    // A diagnostic report can itself be interrupted. Only a recorded rejection and
    // its bound diagnostic replacement prove there were never endpoint writers.
    private static bool IsRejectedBeforeDispatch(JobMetadata metadata, JobCompletion pending)
    {
        if (!metadata.RejectedBeforeDispatch || metadata.Status != JobStatus.Created ||
            metadata.ExecutionDispatchProof is not null || pending.BaselineGeneration is not null)
            return false;
        if (pending.Status == JobStatus.Failed)
            return true;
        return pending.Status == JobStatus.Unverified && pending.SnapshotRevision is { } snapshot &&
            metadata.DisputedCompletion is { Status: JobStatus.Failed, BaselineGeneration: null } original &&
            original.Revision == pending.SupersedesRevision &&
            CompletionEvidence.Bind(pending, snapshot) == pending.EvidenceRevision;
    }

    private static bool TryCreateRecoveryDispatchPreconditions(
        JobHandle job,
        out EndpointExecutionDispatchPreconditions? dispatchPreconditions,
        out string error)
    {
        dispatchPreconditions = null;
        var proof = job.Metadata.ExecutionDispatchProof;
        if (proof is null)
        {
            error = "Endpoint dispatch proof is missing from durable job metadata; recovery will not dispatch endpoint work.";
            return false;
        }

        try
        {
            proof.Validate();
            var rejection = PlanExecutionAdmission.CheckShape(job.Plan, endpointExecution: true);
            rejection ??= PlanExecutionAdmission.CheckRevision(job.Plan, proof.PlanRevision);
            if (rejection is not null)
            {
                error = $"Recovery will not dispatch endpoint work: {rejection.Message}";
                return false;
            }
            if (!OrchestratorPlanSubmissionService.MatchesDispatch(job.Plan, proof))
            {
                error = "Endpoint dispatch direction or reservation evidence does not match the reviewed plan.";
                return false;
            }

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
}

// Defines the terminal outcomes for recovery.
public enum RecoveryOutcome
{
    Completed,
    Running,
    LoadFailed,
    ReconcileFailed,
    ExecuteFailed,
    Cancelled,
    SkippedOwnership,
    Unverified
}

// Reports the outcome of resuming one durable run.
public sealed record RecoveredJob(string RunId, RecoveryOutcome Outcome, string? Message);

// Collects the outcomes of startup job recovery.
public sealed record OrchestratorRecoveryReport(IReadOnlyList<RecoveredJob> Jobs);
