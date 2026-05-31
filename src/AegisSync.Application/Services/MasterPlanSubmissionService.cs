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

    public MasterPlanSubmissionService(
        IJobStore jobStore,
        ISyncPlanReader planReader,
        IStagedPlanExecutor executor,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter markdownReportWriter,
        IJsonReportWriter jsonReportWriter,
        IPlanSafetyGuard? planSafetyGuard = null)
    {
        _jobStore = jobStore;
        _planReader = planReader;
        _executor = executor;
        _reportBuilder = reportBuilder;
        _markdownReportWriter = markdownReportWriter;
        _jsonReportWriter = jsonReportWriter;
        _planSafetyGuard = planSafetyGuard ?? new SuspiciousBatchPlanSafetyGuard();
    }

    public async Task<MasterPlanSubmissionResult> ProcessAsync(
        MasterPlanSubmissionRequest request,
        string configuredEndpointJobsFolder,
        CancellationToken cancellationToken = default)
    {
        var endpointJobsFolder = !string.IsNullOrWhiteSpace(request.EndpointJobsFolder)
            ? request.EndpointJobsFolder
            : configuredEndpointJobsFolder;

        if (string.IsNullOrWhiteSpace(endpointJobsFolder))
        {
            return MasterPlanSubmissionResult.Failure(
                request.RunId,
                "No endpoint-jobs folder was provided by the submit request or master service configuration.");
        }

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

        EndpointJobLayout.EnsureSafeSegment(request.RunId);
        plan = plan with { RunIdCandidate = request.RunId };

        var safety = _planSafetyGuard.Assess(plan);
        if (safety.IsBlocked && !request.SafetyOverrideApproved)
        {
            return MasterPlanSubmissionResult.Failure(
                request.RunId,
                "Plan blocked by suspicious-batch guard: " +
                string.Join("; ", safety.Findings.Select(f => $"{f.Code}: {f.Message}")));
        }

        var job = await _jobStore.CreateJobAsync(
            plan,
            profileId: request.JobDefinitionName,
            displayName: request.JobName,
            cancellationToken);
        await _jobStore.UpdateStatusAsync(job, JobStatus.Running, cancellationToken);

        try
        {
            await _executor.ExecuteAsync(job, endpointJobsFolder, cancellationToken);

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
