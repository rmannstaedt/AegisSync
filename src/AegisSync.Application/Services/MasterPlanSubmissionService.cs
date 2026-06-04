namespace AegisSync.Application;

public sealed class MasterPlanSubmissionService
{
    private readonly IJobStore _jobStore;
    private readonly ISyncPlanReader _planReader;
    private readonly IStagedPlanExecutor _executor;
    private readonly ReportBuilder _reportBuilder;
    private readonly IMarkdownReportWriter _markdownReportWriter;
    private readonly IJsonReportWriter _jsonReportWriter;
    private readonly IPlanSafetyGuard _planSafetyGuard;
    private readonly DestinationSpaceScheduler _destinationSpaceScheduler;

    public MasterPlanSubmissionService(
        IJobStore jobStore,
        ISyncPlanReader planReader,
        IStagedPlanExecutor executor,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter markdownReportWriter,
        IJsonReportWriter jsonReportWriter,
        DestinationSpaceScheduler destinationSpaceScheduler,
        IPlanSafetyGuard? planSafetyGuard = null)
    {
        _jobStore = jobStore;
        _planReader = planReader;
        _executor = executor;
        _reportBuilder = reportBuilder;
        _markdownReportWriter = markdownReportWriter;
        _jsonReportWriter = jsonReportWriter;
        _destinationSpaceScheduler = destinationSpaceScheduler ?? throw new ArgumentNullException(nameof(destinationSpaceScheduler));
        _planSafetyGuard = planSafetyGuard ?? new SuspiciousBatchPlanSafetyGuard();
    }

    public async Task<MasterPlanSubmissionResult> ProcessAsync(
        MasterPlanSubmissionRequest request,
        string configuredEndpointJobsFolder,
        CancellationToken cancellationToken = default)
    {
        try
        {
            EndpointJobLayout.EnsureSafeSegment(request.RunId);
        }
        catch (InvalidDataException ex)
        {
            return MasterPlanSubmissionResult.Failure(
                request.RunId,
                $"Submitted run id is unsafe: {ex.Message}");
        }

        var endpointJobsFolder = !string.IsNullOrWhiteSpace(request.EndpointJobsFolder)
            ? request.EndpointJobsFolder
            : configuredEndpointJobsFolder;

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
            return MasterPlanSubmissionResult.Failure(
                request.RunId,
                $"Could not read submitted plan: {ex.Message}");
        }

        plan = plan with { RunIdCandidate = request.RunId };

        if (string.IsNullOrWhiteSpace(endpointJobsFolder))
        {
            return await FailBeforeExecutionWithJobArtifactAsync(
                request,
                plan,
                "No endpoint-jobs folder was provided by the submit request or master service configuration.",
                cancellationToken);
        }

        var safety = _planSafetyGuard.Assess(plan);
        if (safety.IsBlocked && !request.SafetyOverrideApproved)
        {
            return await FailBeforeExecutionWithJobArtifactAsync(
                request,
                plan,
                "Plan blocked by suspicious-batch guard: " +
                string.Join("; ", safety.Findings.Select(f => $"{f.Code}: {f.Message}")),
                cancellationToken);
        }

        if (DestinationSpaceScheduler.HasSpaceAffectingActions(plan))
        {
            var destinationSpace = _destinationSpaceScheduler.Schedule(plan);
            if (!destinationSpace.IsSafe || destinationSpace.RequiresReordering)
            {
                return await FailBeforeExecutionWithJobArtifactAsync(
                    request,
                    plan,
                    DestinationSpaceScheduler.FormatBlockReason(destinationSpace),
                cancellationToken);
            }
        }

        var dispatchPreconditions = new EndpointExecutionDispatchPreconditions(
            DestinationSpaceProofSatisfied: true,
            PlanSafetyProofSatisfied: true,
            ProofId: $"submission-{request.RunId}");

        JobHandle job;
        try
        {
            job = await _jobStore.CreateJobAsync(
                plan,
                profileId: request.JobDefinitionName,
                displayName: request.JobName,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return MasterPlanSubmissionResult.Failure(
                request.RunId,
                $"Could not create submitted job artifact: {ex.Message}");
        }

        try
        {
            await _jobStore.UpdateExecutionDispatchProofAsync(
                job,
                BuildExecutionDispatchProof(job, dispatchPreconditions),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return MasterPlanSubmissionResult.Failure(
                job.RunId,
                $"Could not persist execution dispatch proof: {ex.Message}",
                job.JobFolder);
        }

        await _jobStore.UpdateStatusAsync(job, JobStatus.Running, cancellationToken);

        try
        {
            if (_executor is IEndpointPreconditionedStagedPlanExecutor preconditionedExecutor)
            {
                await preconditionedExecutor.ExecuteAsync(
                    job,
                    endpointJobsFolder,
                    dispatchPreconditions,
                    cancellationToken);
            }
            else
            {
                await _executor.ExecuteAsync(job, endpointJobsFolder, cancellationToken);
            }

            var report = await WriteCurrentStateAndReportsAsync(job, cancellationToken);
            await _jobStore.UpdateStatusAsync(job, JobOutcomeClassifier.TerminalStatusFor(report), cancellationToken);
            return MasterPlanSubmissionResult.Success(job, report);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // User cancellation is an explicit terminal job outcome. Host shutdown still
            // propagates below so recovery can resume the in-flight job later.
            try
            {
                await WriteCurrentStateAndReportsAsync(job, CancellationToken.None);
            }
            finally
            {
                await _jobStore.UpdateStatusAsync(job, JobStatus.Cancelled, CancellationToken.None);
            }
            throw;
        }
        catch (OperationCanceledException)
        {
            // Leave status = Running so master-host recovery picks the job up on restart.
            throw;
        }
        catch (Exception ex)
        {
            // Status stays Running; recovery will re-attempt. If the failure is deterministic,
            // operator intervention will eventually be required.
            return MasterPlanSubmissionResult.Failure(job.RunId, ex.Message, job.JobFolder);
        }
    }

    private async Task<MasterPlanSubmissionResult> FailBeforeExecutionWithJobArtifactAsync(
        MasterPlanSubmissionRequest request,
        SyncPlan plan,
        string message,
        CancellationToken cancellationToken)
    {
        try
        {
            var job = await _jobStore.CreateJobAsync(
                plan,
                profileId: request.JobDefinitionName,
                displayName: request.JobName,
                cancellationToken);

            try
            {
                await _jobStore.WriteReportAsync(
                    job,
                    "failure.md",
                    RenderSubmissionFailure(job.RunId, request.PlanPath, message),
                    cancellationToken);
            }
            finally
            {
                await _jobStore.UpdateStatusAsync(job, JobStatus.Failed, CancellationToken.None);
            }

            return MasterPlanSubmissionResult.Failure(job.RunId, message, job.JobFolder);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return MasterPlanSubmissionResult.Failure(
                request.RunId,
                $"{message} Additionally, AegisSync could not create a failed job artifact: {ex.Message}");
        }
    }

    private static string RenderSubmissionFailure(string runId, string planPath, string message) =>
        "# Submission failed" + Environment.NewLine +
        Environment.NewLine +
        $"Run id: {runId}" + Environment.NewLine +
        $"Plan: {planPath}" + Environment.NewLine +
        $"Reason: {message}" + Environment.NewLine;

    private JobExecutionDispatchProof BuildExecutionDispatchProof(
        JobHandle job,
        EndpointExecutionDispatchPreconditions dispatchPreconditions) =>
        new JobExecutionDispatchProof
        {
            ProofId = string.IsNullOrWhiteSpace(dispatchPreconditions.ProofId)
                ? $"submission-{job.RunId}"
                : dispatchPreconditions.ProofId,
            CreatedAt = job.Metadata.CreatedAt,
            DestinationSpaceProofSatisfied = dispatchPreconditions.DestinationSpaceProofSatisfied,
            PlanSafetyProofSatisfied = dispatchPreconditions.PlanSafetyProofSatisfied,
            ExecutorKind = _executor is IEndpointPreconditionedStagedPlanExecutor
                ? JobExecutionDispatchProof.EndpointPreconditionedExecutorKind
                : JobExecutionDispatchProof.CompatibilityExecutorKind
        }.Validate();

    private async Task<RunReport> WriteCurrentStateAndReportsAsync(
        JobHandle job,
        CancellationToken cancellationToken)
    {
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
        await _jobStore.WriteCurrentStateAsync(job, states, cancellationToken);

        var report = await _reportBuilder.BuildAsync(job, cancellationToken);
        await _jobStore.WriteReportAsync(job, "report.md", _markdownReportWriter.Render(report), cancellationToken);
        await _jobStore.WriteReportAsync(job, "report.json", _jsonReportWriter.Render(report), cancellationToken);

        return report;
    }
}
