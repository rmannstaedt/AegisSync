namespace AegisSync.Application;

public sealed class OrchestratorPlanSubmissionService
{
    private readonly IJobStore _jobStore;
    private readonly ISyncPlanReader _planReader;
    private readonly IStagedPlanExecutor _executor;
    private readonly ReportBuilder _reportBuilder;
    private readonly IMarkdownReportWriter _markdownReportWriter;
    private readonly IJsonReportWriter _jsonReportWriter;
    private readonly IPlanSafetyGuard _planSafetyGuard;
    private readonly DestinationSpaceScheduler _destinationSpaceScheduler;
    private readonly IPerformanceHistoryStore? _performanceHistoryStore;
    private readonly PerformanceObservationBuilder _performanceObservationBuilder;

    public OrchestratorPlanSubmissionService(
        IJobStore jobStore,
        ISyncPlanReader planReader,
        IStagedPlanExecutor executor,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter markdownReportWriter,
        IJsonReportWriter jsonReportWriter,
        DestinationSpaceScheduler destinationSpaceScheduler,
        IPlanSafetyGuard? planSafetyGuard = null,
        IPerformanceHistoryStore? performanceHistoryStore = null,
        PerformanceObservationBuilder? performanceObservationBuilder = null)
    {
        _jobStore = jobStore;
        _planReader = planReader;
        _executor = executor;
        _reportBuilder = reportBuilder;
        _markdownReportWriter = markdownReportWriter;
        _jsonReportWriter = jsonReportWriter;
        _destinationSpaceScheduler = destinationSpaceScheduler ?? throw new ArgumentNullException(nameof(destinationSpaceScheduler));
        _planSafetyGuard = planSafetyGuard ?? new SuspiciousBatchPlanSafetyGuard();
        _performanceHistoryStore = performanceHistoryStore;
        _performanceObservationBuilder = performanceObservationBuilder ?? new PerformanceObservationBuilder();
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

        plan = plan with { RunIdCandidate = request.RunId };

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
                cancellationToken,
                folderPairId: request.FolderPairId);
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
            return OrchestratorPlanSubmissionResult.Failure(
                job.RunId,
                $"Could not persist execution dispatch proof: {ex.Message}",
                job.JobFolder);
        }

        await _jobStore.UpdateStatusAsync(job, JobStatus.Running, cancellationToken);

        var usesEndpointPreconditionedExecutor = _executor is IEndpointPreconditionedStagedPlanExecutor;
        try
        {
            if (usesEndpointPreconditionedExecutor)
            {
                var preconditionedExecutor = (IEndpointPreconditionedStagedPlanExecutor)_executor;
                await preconditionedExecutor.ExecuteAsync(
                    job,
                    string.Empty,
                    dispatchPreconditions,
                    cancellationToken);
            }
            else
            {
                await _executor.ExecuteAsync(job, string.Empty, cancellationToken);
            }

            var report = await WriteCurrentStateAndReportsAsync(job, cancellationToken);
            var terminalStatus = JobOutcomeClassifier.TerminalStatusFor(report);
            await _jobStore.UpdateStatusAsync(
                job,
                terminalStatus,
                JobActionFailureSummary.From(report.Summary),
                cancellationToken);
            await TryRecordPerformanceObservationsAsync(job, terminalStatus, CancellationToken.None);
            return OrchestratorPlanSubmissionResult.Success(job, report);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // User cancellation is an explicit terminal job outcome. Host shutdown still
            // propagates below so recovery can resume the in-flight job later.
            try
            {
                await WriteCurrentStateAndReportsAsync(job, JobStatus.Cancelled, CancellationToken.None);
            }
            finally
            {
                await _jobStore.UpdateStatusAsync(job, JobStatus.Cancelled, CancellationToken.None);
                await TryRecordPerformanceObservationsAsync(job, JobStatus.Cancelled, CancellationToken.None);
            }
            throw;
        }
        catch (OperationCanceledException)
        {
            // Leave status = Running so orchestrator recovery picks the job up on restart.
            throw;
        }
        catch (EndpointWorkStillRunningException ex)
        {
            var message = $"Endpoint work dispatched and still running: {ex.Message}";
            try
            {
                var report = await WriteCurrentStateAndReportsAsync(job, JobStatus.Running, cancellationToken);
                return OrchestratorPlanSubmissionResult.Running(job, report, message);
            }
            catch (Exception reportError) when (reportError is IOException or UnauthorizedAccessException)
            {
                return OrchestratorPlanSubmissionResult.Running(
                    job, null, $"{message} Could not write interim reports: {reportError.Message}");
            }
        }
        catch (Exception ex)
        {
            var message = await FailRunningJobAsync(
                job,
                $"Execution failed: {ex.Message}",
                markNonTerminalActionsFailed: !usesEndpointPreconditionedExecutor,
                CancellationToken.None);
            return OrchestratorPlanSubmissionResult.Failure(job.RunId, message, job.JobFolder);
        }
    }

    private async Task<OrchestratorPlanSubmissionResult> FailBeforeExecutionWithJobArtifactAsync(
        OrchestratorPlanSubmissionRequest request,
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
                cancellationToken,
                folderPairId: request.FolderPairId);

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

            return OrchestratorPlanSubmissionResult.Failure(job.RunId, message, job.JobFolder);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OrchestratorPlanSubmissionResult.Failure(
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
            ExecutorKind = JobExecutionDispatchProof.EndpointPreconditionedExecutorKind,
            EndpointOperationIds = EndpointOperationIds(job)
        }.Validate();

    private static IReadOnlyList<string> EndpointOperationIds(JobHandle job)
    {
        if (!job.Plan.Actions.Any(IsRunnableCopyAction))
            return Array.Empty<string>();

        return
        [
            EndpointCopyBatchOperations.SourceFor(job.RunId).Value,
            EndpointCopyBatchOperations.DestinationFor(job.RunId).Value
        ];
    }

    private static bool IsRunnableCopyAction(SyncAction action) =>
        action is
        {
            Type: SyncActionType.CopyNew or SyncActionType.CopyOverwrite,
            Approval: not PlanActionApproval.Ignore
        };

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
                .Build(observations, existingHistory, DateTimeOffset.UtcNow);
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

    private async Task<string> FailRunningJobAsync(
        JobHandle job,
        string message,
        bool markNonTerminalActionsFailed,
        CancellationToken cancellationToken)
    {
        var resultMessage = message;
        var failureSummary = JobActionFailureSummary.None;
        try
        {
            if (markNonTerminalActionsFailed)
                await AppendFailedEventsForNonTerminalActionsAsync(job, message, cancellationToken);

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
            // the durable terminal outcome or safety report for the job.
        }
    }

    private static async Task AppendFailedEventsForNonTerminalActionsAsync(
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
                Timestamp = DateTimeOffset.UtcNow,
                FromState = fromState,
                ToState = ActionState.Failed,
                Message = message,
                Details = new Dictionary<string, string>
                {
                    ["failureKind"] = "ExecutionException"
                }
            }, cancellationToken);
        }
    }
}
