namespace AegisSync.Application;

public sealed class OrchestratorPlanSubmissionService
{
    private readonly IJobStore _jobStore;
    private readonly ISyncPlanReader _planReader;
    private readonly ISetupWorkGate _dispatchGate;
    private readonly IStagedPlanExecutor _executor;
    private readonly IClock _clock;
    private readonly PlanExecutionAdmission _admission;
    private readonly DestinationSpaceScheduler _destinationSpaceScheduler;
    private readonly JobCompletionService _completion;

    public OrchestratorPlanSubmissionService(
        IJobStore jobStore,
        ISyncPlanReader planReader,
        IStagedPlanExecutor executor,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter markdownReportWriter,
        IJsonReportWriter jsonReportWriter,
        DestinationSpaceScheduler destinationSpaceScheduler,
        IClock clock,
        ISetupWorkGate dispatchGate,
        IPlanSafetyGuard? planSafetyGuard = null,
        IPerformanceHistoryStore? performanceHistoryStore = null,
        PerformanceObservationBuilder? performanceObservationBuilder = null)
    {
        _jobStore = jobStore;
        _planReader = planReader;
        _dispatchGate = dispatchGate;
        _executor = executor;
        _clock = clock;
        _destinationSpaceScheduler = destinationSpaceScheduler;
        _admission = new PlanExecutionAdmission(planSafetyGuard ?? new SuspiciousBatchPlanSafetyGuard());
        _completion = new JobCompletionService(jobStore, clock, reportBuilder, markdownReportWriter, jsonReportWriter,
            performanceHistoryStore, performanceObservationBuilder ?? new PerformanceObservationBuilder());
    }

    public async Task<OrchestratorPlanSubmissionResult> ProcessAsync(
        OrchestratorPlanSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            EndpointJobLayout.EnsureSafeSegment(request.RunId);
        }
        catch (InvalidDataException ex)
        {
            return OrchestratorPlanSubmissionResult.Failure(
                request.RunId,
                $"Submitted run id is unsafe: {ex.Message}");
        }

        if (string.IsNullOrWhiteSpace(request.PlanRevision))
            return OrchestratorPlanSubmissionResult.Failure(
                request.RunId, "This submission has no bound plan approval. Prepare and review the plan again.");

        SyncPlan plan;
        try
        {
            plan = await _planReader.ReadAsync(request.PlanPath, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OrchestratorPlanSubmissionResult.Failure(
                request.RunId,
                $"Could not read submitted plan: {ex.Message}");
        }

        var admission = _admission.CheckReviewed(
            plan, request.PlanRevision,
            request.SafetyOverrideApproved ? request.SafetyAssessmentRevision : null,
            endpointExecution: true);
        if (admission is not null && admission.Code != "suspicious-plan")
            return OrchestratorPlanSubmissionResult.Failure(request.RunId, admission.Message);

        plan = plan with { RunIdCandidate = request.RunId };
        if (admission is not null)
        {
            return await FailBeforeExecutionWithJobArtifactAsync(
                request, plan, admission.Message, cancellationToken);
        }

        if (PlanExecutionAdmission.CheckDestinationSpace(_destinationSpaceScheduler, [plan]) is { } space)
        {
            return await FailBeforeExecutionWithJobArtifactAsync(
                request, plan, space.Message, cancellationToken);
        }

        var dispatchPreconditions = new EndpointExecutionDispatchPreconditions(
            DestinationSpaceProofSatisfied: true,
            PlanSafetyProofSatisfied: true,
            ProofId: $"submission-{request.RunId}");

        JobHandle? job = null;
        string? pathConflict;
        try
        {
            await using var lease = await _dispatchGate.EnterAsync(cancellationToken);
            pathConflict = await FindActivePathConflictAsync(plan, cancellationToken);
            if (pathConflict is null)
            {
                job = await _jobStore.CreateJobAsync(
                    plan,
                    profileId: request.JobDefinitionName,
                    displayName: request.JobName,
                    cancellationToken,
                    folderPairId: request.FolderPairId,
                    dispatchProof: BuildExecutionDispatchProof(plan, dispatchPreconditions, request));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OrchestratorPlanSubmissionResult.Failure(
                request.RunId,
                $"Could not create submitted job artifact: {ex.Message}");
        }

        if (job is null)
            return await FailBeforeExecutionWithJobArtifactAsync(request, plan, pathConflict!, cancellationToken);

        await using var writer = await _jobStore.TryAcquireRunWriterAsync(job.RunId, cancellationToken);
        if (writer is null)
            return OrchestratorPlanSubmissionResult.Running(job, null, "Another worker owns the run.");

        job = await OrchestratorRunEvents.OpenAsync(await _jobStore.LoadJobAsync(job.RunId, cancellationToken), cancellationToken);
        if (job.Metadata.PendingCompletion is not null || JobStatuses.IsTerminal(job.Metadata.Status))
            return OrchestratorPlanSubmissionResult.Running(job, null, "The run is already being completed.");
        await _jobStore.UpdateStatusAsync(job, JobStatus.Running, cancellationToken);

        try
        {
            if (_executor is IEndpointPreconditionedStagedPlanExecutor endpointExecutor)
                await endpointExecutor.ExecuteAsync(job, string.Empty, dispatchPreconditions, cancellationToken);
            else
                await _executor.ExecuteAsync(job, string.Empty, cancellationToken);
        }
        catch (EndpointWorkStillRunningException ex)
        {
            return await WriteInterimAsync(job, ex.Message, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var outcome = await CompleteAsync(job, JobStatus.Cancelled, "Cancelled via control channel.", CancellationToken.None);
            if (outcome.IsDeferred)
                return outcome;
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OrchestratorPlanSubmissionResult.Running(job, null, $"Execution will retry after an I/O failure: {ex.Message}");
        }
        catch (Exception ex)
        {
            var message = $"Execution failed: {ex.Message}";
            if (_executor is not IEndpointPreconditionedStagedPlanExecutor)
                await _completion.MarkUnfinishedActionsFailedAsync(job, message, "ExecutionException", cancellationToken);
            return await CompleteAsync(job, JobStatus.Failed, message, cancellationToken);
        }

        return await CompleteAsync(job, null, null, cancellationToken);
    }

    private async Task<OrchestratorPlanSubmissionResult> CompleteAsync(
        JobHandle job, JobStatus? requestedStatus, string? message, CancellationToken ct)
    {
        try
        {
            var report = await _completion.CompleteAsync(job, requestedStatus, ct);
            if (report is null)
                return await WriteInterimAsync(job, "Work still lacks terminal evidence.", ct);

            return requestedStatus == JobStatus.Failed
                ? OrchestratorPlanSubmissionResult.Failure(job.RunId, message!, job.JobFolder)
                : OrchestratorPlanSubmissionResult.Success(job, report);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return OrchestratorPlanSubmissionResult.Running(job, null, $"Completion will retry: {ex.Message}");
        }
    }

    private async Task<OrchestratorPlanSubmissionResult> WriteInterimAsync(JobHandle job, string message, CancellationToken ct)
    {
        try
        {
            var report = await _completion.WriteInterimAsync(job, ct);
            return OrchestratorPlanSubmissionResult.Running(job, report, message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OrchestratorPlanSubmissionResult.Running(job, null, $"{message} Could not write interim reports: {ex.Message}");
        }
    }

    private async Task<OrchestratorPlanSubmissionResult> FailBeforeExecutionWithJobArtifactAsync(
        OrchestratorPlanSubmissionRequest request, SyncPlan plan, string message, CancellationToken ct)
    {
        JobHandle job;
        try
        {
            job = await _jobStore.CreateJobAsync(
                plan, profileId: request.JobDefinitionName, displayName: request.JobName, ct, folderPairId: request.FolderPairId);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OrchestratorPlanSubmissionResult.Failure(
                request.RunId, $"{message} Could not create a failed job artifact: {ex.Message}");
        }

        await using var writer = await _jobStore.TryAcquireRunWriterAsync(job.RunId, ct);
        if (writer is null)
            return OrchestratorPlanSubmissionResult.Running(job, null, "Another worker owns the run.");

        job = await OrchestratorRunEvents.OpenAsync(await _jobStore.LoadJobAsync(job.RunId, ct), ct);
        await _completion.MarkUnfinishedActionsFailedAsync(job, message, "RejectedSubmission", ct);
        var outcome = await CompleteAsync(job, JobStatus.Failed, message, ct);
        if (!outcome.IsDeferred)
        {
            try
            {
                await _jobStore.WriteReportAsync(job, "failure.md", RenderSubmissionFailure(job.RunId, request.PlanPath, message), ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Both final reports already describe the failure.
            }
        }
        return outcome;
    }

    private static string RenderSubmissionFailure(string runId, string planPath, string message) =>
        "# Submission failed" + Environment.NewLine +
        Environment.NewLine +
        $"Run id: {runId}" + Environment.NewLine +
        $"Plan: {planPath}" + Environment.NewLine +
        $"Reason: {message}" + Environment.NewLine;

    private async Task<string?> FindActivePathConflictAsync(SyncPlan plan, CancellationToken cancellationToken)
    {
        if (!plan.Actions.Any(IsRunnableCopyAction))
            return null;

        foreach (var active in await _jobStore.ListNonTerminalJobsAsync(cancellationToken))
        {
            if (active.Owner != JobOwner.Orchestrator || active.RunId == plan.RunIdCandidate)
                continue;

            var metadata = await _jobStore.ReadMetadataAsync(active.RunId, cancellationToken);
            if (JobStatuses.IsTerminal(metadata.Status) ||
                metadata.ExecutionDispatchProof is not { EndpointOperationIds.Count: > 0 })
                continue;

            var incumbent = await _jobStore.LoadJobAsync(active.RunId, cancellationToken);
            if (PlanExecutionAdmission.CheckGroupPaths([plan, incumbent.Plan]) is { } conflict)
                return $"Active run '{active.RunId}' has a conflicting path reservation. {conflict.Message}";
        }

        return null;
    }

    private JobExecutionDispatchProof BuildExecutionDispatchProof(
        SyncPlan plan,
        EndpointExecutionDispatchPreconditions dispatchPreconditions,
        OrchestratorPlanSubmissionRequest request) =>
        new JobExecutionDispatchProof
        {
            ProofId = dispatchPreconditions.ProofId!,
            CreatedAt = _clock.UtcNow,
            DestinationSpaceProofSatisfied = dispatchPreconditions.DestinationSpaceProofSatisfied,
            PlanSafetyProofSatisfied = dispatchPreconditions.PlanSafetyProofSatisfied,
            ExecutorKind = JobExecutionDispatchProof.EndpointPreconditionedExecutorKind,
            PlanRevision = request.PlanRevision,
            SafetyAssessmentRevision = request.SafetyOverrideApproved ? request.SafetyAssessmentRevision : null,
            EndpointOperationIds = EndpointOperationIds(plan)
        }.Validate();

    private static IReadOnlyList<string> EndpointOperationIds(SyncPlan plan)
    {
        if (!plan.Actions.Any(IsRunnableCopyAction))
            return Array.Empty<string>();

        return
        [
            EndpointCopyBatchOperations.SourceFor(plan.RunIdCandidate).Value,
            EndpointCopyBatchOperations.DestinationFor(plan.RunIdCandidate).Value
        ];
    }

    private static bool IsRunnableCopyAction(SyncAction action) =>
        action is
        {
            Type: SyncActionType.CopyNew or SyncActionType.CopyOverwrite,
            Approval: not PlanActionApproval.Ignore
        };
}
