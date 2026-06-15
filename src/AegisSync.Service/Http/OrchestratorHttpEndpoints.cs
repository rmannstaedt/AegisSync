using System.Reflection;

namespace AegisSync.Service.Http;

// ADR-014: minimal-API surface for the orchestrator service's loopback HTTP control channel.
// Endpoints are pure thin handlers around Application services and the file-based submit queue.
public static class OrchestratorHttpEndpoints
{
    private const int ClientClosedRequestStatusCode = 499;

    public static void MapAll(WebApplication app)
    {
        app.MapGet("/health", GetHealth);

        app.MapGet("/jobs", async (IJobStore jobStore, IJobPauseController pause, CancellationToken ct) =>
        {
            try
            {
                var summaries = await jobStore.ListJobsAsync(ct);
                var dtos = new List<JobSummaryDto>(summaries.Count);
                foreach (var s in summaries.OrderByDescending(s => s.CreatedAt))
                {
                    dtos.Add(new JobSummaryDto(
                        RunId: s.RunId,
                        CreatedAt: s.CreatedAt,
                        LastUpdatedAt: s.LastUpdatedAt,
                        Status: s.Status,
                        JobFolder: s.JobFolder,
                        DisplayName: s.DisplayName,
                        JobDefinitionName: s.JobDefinitionName,
                        IsPaused: pause.IsPaused(s.RunId),
                        FailedActions: s.FailedActions,
                        VerificationFailedActions: s.VerificationFailedActions));
                }
                return Results.Ok(dtos);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
        });

        app.MapGet("/job-groups", async (
            IJobGroupStore groupStore,
            IJobStore jobStore,
            IClock clock,
            IJobPauseController pause,
            CancellationToken ct) =>
        {
            try
            {
                var groups = await groupStore.ListAsync(ct);
                var summaries = (await jobStore.ListJobsAsync(ct))
                    .ToDictionary(s => s.RunId, StringComparer.Ordinal);
                var dtos = new List<JobGroupSummaryDto>(groups.Count);
                foreach (var group in groups.OrderByDescending(g => g.CreatedAt))
                    dtos.Add(await ToGroupDtoAsync(
                        group,
                        jobStore,
                        summaries,
                        clock,
                        pause,
                        performanceHistoryStore: null,
                        planReader: null,
                        includeExecutionProgress: false,
                        ct));
                return Results.Ok(dtos);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
        });

        app.MapGet("/job-groups/{groupId}", async (
            string groupId,
            bool? includeExecutionProgress,
            IJobGroupStore groupStore,
            IJobStore jobStore,
            IClock clock,
            IJobPauseController pause,
            IPerformanceHistoryStore performanceHistoryStore,
            ISyncPlanReader planReader,
            CancellationToken ct) =>
        {
            JobGroupRecord group;
            try { group = await groupStore.LoadAsync(groupId, ct); }
            catch (DirectoryNotFoundException) { return Results.NotFound(new { error = "unknown-group-id", groupId }); }
            catch (InvalidDataException ex) { return Results.BadRequest(new { error = "invalid-group-id", detail = ex.Message }); }

            try
            {
                var summaries = includeExecutionProgress == true
                    ? null
                    : (await jobStore.ListJobsAsync(ct)).ToDictionary(s => s.RunId, StringComparer.Ordinal);
                return Results.Ok(await ToGroupDtoAsync(
                    group,
                    jobStore,
                    summaries,
                    clock,
                    pause,
                    performanceHistoryStore,
                    planReader,
                    includeExecutionProgress: includeExecutionProgress == true,
                    ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
        });

        app.MapGet("/job-groups/{groupId}/definition", async (
            string groupId,
            IJobGroupStore groupStore,
            IJobStore jobStore,
            CancellationToken ct) =>
        {
            JobGroupRecord group;
            try { group = await groupStore.LoadAsync(groupId, ct); }
            catch (DirectoryNotFoundException) { return Results.NotFound(new { error = "unknown-group-id", groupId }); }
            catch (InvalidDataException ex) { return Results.BadRequest(new { error = "invalid-group-id", detail = ex.Message }); }

            var pairs = new List<FolderPairDto>(group.Children.Count);
            string? displayName = null;
            string? jobDefinitionName = null;
            foreach (var child in group.Children)
            {
                try
                {
                    var job = await jobStore.LoadJobAsync(child.RunId, ct);
                    displayName ??= job.Metadata.DisplayName;
                    jobDefinitionName ??= job.Metadata.ProfileId;
                    pairs.Add(ToFolderPairDto(
                        job.Plan,
                        child.FolderPairId ?? $"pair-{pairs.Count + 1}",
                        child.DisplayName ?? $"Pair {pairs.Count + 1}"));
                }
                catch (Exception ex) when (IsJobArtifactNotMaterialized(ex))
                {
                    // A submit file can exist before the corresponding child job is claimed.
                }
            }

            if (pairs.Count == 0)
                return Results.NotFound(new { error = "no-runnable-child-jobs", groupId });

            return Results.Ok(new JobRunDefinitionDto(
                RunId: group.GroupId,
                DisplayName: string.IsNullOrWhiteSpace(displayName) ? $"Job group {ShortRunId(group.GroupId)}" : displayName,
                JobDefinitionName: jobDefinitionName,
                FolderPairs: pairs));
        });

        app.MapGet("/job-groups/{groupId}/review-plans", async (
            string groupId,
            IJobGroupStore groupStore,
            IJobStore jobStore,
            ISyncPlanReader planReader,
            CancellationToken ct) =>
        {
            JobGroupRecord group;
            try { group = await groupStore.LoadAsync(groupId, ct); }
            catch (DirectoryNotFoundException) { return Results.NotFound(new { error = "unknown-group-id", groupId }); }
            catch (InvalidDataException ex) { return Results.BadRequest(new { error = "invalid-group-id", detail = ex.Message }); }

            var plans = new List<JobReviewPlanDto>(group.Children.Count);
            string? displayName = null;
            string? jobDefinitionName = null;
            for (var i = 0; i < group.Children.Count; i++)
            {
                var child = group.Children[i];
                SyncPlan plan;
                string planPath;
                try
                {
                    var job = await jobStore.LoadJobAsync(child.RunId, ct);
                    displayName ??= job.Metadata.DisplayName;
                    jobDefinitionName ??= job.Metadata.ProfileId;
                    plan = job.Plan;
                    planPath = Path.Combine(job.JobFolder, "plan.json");
                }
                catch (Exception ex) when (IsJobArtifactNotMaterialized(ex))
                {
                    if (string.IsNullOrWhiteSpace(child.PlanPath) || !File.Exists(child.PlanPath))
                        return Results.NotFound(new { error = "review-plan-not-found", groupId, runId = child.RunId });

                    try
                    {
                        plan = await planReader.ReadAsync(child.PlanPath, ct);
                        planPath = child.PlanPath;
                    }
                    catch (Exception readEx) when (readEx is not OperationCanceledException)
                    {
                        return Results.BadRequest(new
                        {
                            error = "review-plan-read-failed",
                            groupId,
                            runId = child.RunId,
                            detail = readEx.Message
                        });
                    }
                }

                var label = !string.IsNullOrWhiteSpace(child.DisplayName)
                    ? child.DisplayName!
                    : !string.IsNullOrWhiteSpace(child.FolderPairId)
                        ? child.FolderPairId!
                        : $"Pair {i + 1}";
                plans.Add(new JobReviewPlanDto(
                    i,
                    child.FolderPairId,
                    label,
                    SyncPlanDtoMapper.ToDto(plan, planPath)));
            }

            if (plans.Count == 0)
                return Results.NotFound(new { error = "no-review-plans", groupId });

            return Results.Ok(new JobReviewPlansDto(
                group.GroupId,
                string.IsNullOrWhiteSpace(displayName) ? $"Job group {ShortRunId(group.GroupId)}" : displayName,
                jobDefinitionName,
                plans));
        });

        app.MapGet("/jobs/{runId}", async (
            string runId,
            IJobStore jobStore,
            IJobPauseController pause,
            IClock clock,
            IPerformanceHistoryStore performanceHistoryStore,
            IFileSystem fileSystem,
            OrchestratorJobReconciliationService reconciliation,
            OrchestratorServiceOptions options,
            CancellationToken ct) =>
        {
            JobHandle job;
            try { job = await jobStore.LoadJobAsync(runId, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
            catch (Exception ex) when (IsJobArtifactNotMaterialized(ex)) { return Results.NotFound(new { error = "unknown-run-id", runId }); }

            try
            {
                await ReconcileNonTerminalJobAsync(job, reconciliation, options, ct);
                var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, ct);
                var history = await TryLoadPerformanceHistoryAsync(
                    performanceHistoryStore,
                    job.Plan,
                    job.Metadata.ProfileId,
                    job.Metadata.FolderPairId,
                    job.Metadata.ExecutionDispatchProof?.ExecutorKind,
                    ct);
                var progress = await JobExecutionProgressCalculator.CalculateAsync(job, clock.UtcNow, states, ct, history);
                return Results.Ok(new JobStatusDto(
                    RunId: job.RunId,
                    Status: job.Metadata.Status,
                    CreatedAt: job.Metadata.CreatedAt,
                    LastUpdatedAt: job.Metadata.LastUpdatedAt,
                    TotalActions: states.Count,
                    Approved: states.Count(s => s.State == ActionState.Approved),
                    CopyingToStaging: states.Count(s =>
                        s.State == ActionState.CopyingToStaging || s.State == ActionState.CopiedToStaging),
                    DestinationVerifying: states.Count(s => s.State == ActionState.DestinationVerifying),
                    Finalized: states.Count(s => s.State == ActionState.Finalized),
                    Skipped: states.Count(s => s.State == ActionState.Skipped),
                    Failed: states.Count(s => s.State == ActionState.Failed),
                    VerificationFailed: states.Count(s => s.State == ActionState.DestinationVerificationFailed),
                    IsPaused: pause.IsPaused(job.RunId),
                    IsCancelRequested: pause.IsCancelRequested(job.RunId),
                    DisplayName: job.Metadata.DisplayName,
                    JobDefinitionName: job.Metadata.ProfileId,
                    ExecutionProgress: progress,
                    DestinationFreeSpace: GetDestinationFreeSpace(job.Plan, fileSystem),
                    Finalizing: states.Count(s => s.State == ActionState.Finalizing)));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
        });

        app.MapGet("/jobs/{runId}/definition", async (
            string runId, IJobStore jobStore, CancellationToken ct) =>
        {
            JobHandle job;
            try { job = await jobStore.LoadJobAsync(runId, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
            catch (Exception ex) when (IsJobArtifactNotMaterialized(ex)) { return Results.NotFound(new { error = "unknown-run-id", runId }); }

            var displayName = !string.IsNullOrWhiteSpace(job.Metadata.DisplayName)
                ? job.Metadata.DisplayName!
                : $"Job {ShortRunId(job.RunId)}";
            return Results.Ok(new JobRunDefinitionDto(
                RunId: job.RunId,
                DisplayName: displayName,
                JobDefinitionName: job.Metadata.ProfileId,
                FolderPairs:
                [
                    ToFolderPairDto(job.Plan, "pair-1", "Pair 1")
                ]));
        });

        app.MapGet("/jobs/{runId}/review-plans", async (
            string runId, IJobStore jobStore, CancellationToken ct) =>
        {
            JobHandle job;
            try { job = await jobStore.LoadJobAsync(runId, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
            catch (Exception ex) when (IsJobArtifactNotMaterialized(ex)) { return Results.NotFound(new { error = "unknown-run-id", runId }); }

            var displayName = !string.IsNullOrWhiteSpace(job.Metadata.DisplayName)
                ? job.Metadata.DisplayName!
                : $"Job {ShortRunId(job.RunId)}";
            return Results.Ok(new JobReviewPlansDto(
                RunId: job.RunId,
                DisplayName: displayName,
                JobDefinitionName: job.Metadata.ProfileId,
                Plans:
                [
                    new JobReviewPlanDto(
                        0,
                        "pair-1",
                        "Pair 1",
                        SyncPlanDtoMapper.ToDto(job.Plan, Path.Combine(job.JobFolder, "plan.json")))
                ]));
        });

        app.MapGet("/jobs/{runId}/events", GetJobEventsAsync);

        app.MapGet("/jobs/{runId}/report", async (
            string runId, IJobStore jobStore, CancellationToken ct) =>
        {
            JobHandle job;
            try { job = await jobStore.LoadJobAsync(runId, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
            catch (Exception ex) when (IsJobArtifactNotMaterialized(ex)) { return Results.NotFound(new { error = "unknown-run-id", runId }); }

            var reportPath = Path.Combine(job.JobFolder, "reports", "report.json");
            if (!File.Exists(reportPath)) return Results.NotFound(new { error = "no-report-yet", runId });

            await using var stream = File.OpenRead(reportPath);
            var report = await JsonSerializer.DeserializeAsync<RunReport>(stream, JsonOptions, ct);
            return Results.Ok(report);
        });

        app.MapPost("/jobs/submit", async (
            SubmitDto request,
            OrchestratorServiceOptions options,
            ISyncPlanReader planReader,
            IPlanSafetyGuard planSafetyGuard,
            DestinationSpaceScheduler destinationSpaceScheduler,
            IClock clock,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.PlanPath))
                return Results.BadRequest(new { error = "plan-path-required" });

            SyncPlan plan;
            try
            {
                plan = await planReader.ReadAsync(request.PlanPath, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = "plan-read-failed", detail = ex.Message });
            }

            var runId = Guid.NewGuid().ToString("N");
            var safety = planSafetyGuard.Assess(plan);
            if (safety.IsBlocked && !request.SafetyOverrideApproved)
                return Results.BadRequest(new
                {
                    error = "suspicious-plan",
                    findings = safety.Findings
                });

            var destinationSpace = destinationSpaceScheduler.Schedule(plan);
            if (!destinationSpace.IsSafe || destinationSpace.RequiresReordering)
            {
                return Results.BadRequest(new
                {
                    error = "destination-space",
                    detail = DestinationSpaceScheduler.FormatBlockReason(destinationSpace),
                    findings = destinationSpace.Findings
                });
            }

            var submitRequest = new SubmitRequest
            {
                RunId = runId,
                PlanPath = request.PlanPath,
                SubmittedAt = clock.UtcNow,
                SafetyOverrideApproved = request.SafetyOverrideApproved,
                JobDefinitionName = request.JobDefinitionName,
                JobName = request.JobName,
                FolderPairId = request.FolderPairId
            };
            try
            {
                await SubmitProtocol.WriteAsync(submitRequest, options.SubmitFolder, ct);
            }
            catch (IOException ex)
            {
                return Results.Conflict(new { error = "submit-run-id-collision", runId, detail = ex.Message });
            }
            var submitFile = Path.Combine(options.SubmitFolder, SubmitProtocol.SubmitFileName(runId));
            return Results.Ok(new SubmitResultDto(runId, submitFile));
        });

        app.MapPost("/job-groups/submit", async (
            SubmitGroupDto request,
            OrchestratorServiceOptions options,
            ISyncPlanReader planReader,
            IJobGroupStore groupStore,
            IPlanSafetyGuard planSafetyGuard,
            DestinationSpaceScheduler destinationSpaceScheduler,
            IClock clock,
            CancellationToken ct) =>
        {
            if (request.Plans.Count == 0)
                return Results.BadRequest(new { error = "plans-required" });

            var children = new List<JobGroupChildRecord>(request.Plans.Count);
            var submitRequests = new List<SubmitRequest>(request.Plans.Count);
            var plans = new List<SyncPlan>(request.Plans.Count);
            var runIds = new HashSet<string>(StringComparer.Ordinal);

            foreach (var item in request.Plans)
            {
                if (string.IsNullOrWhiteSpace(item.PlanPath))
                    return Results.BadRequest(new { error = "plan-path-required" });

                SyncPlan plan;
                try
                {
                    plan = await planReader.ReadAsync(item.PlanPath, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    return Results.BadRequest(new { error = "plan-read-failed", planPath = item.PlanPath, detail = ex.Message });
                }
                var safety = planSafetyGuard.Assess(plan);
                if (safety.IsBlocked && !item.SafetyOverrideApproved)
                    return Results.BadRequest(new
                    {
                        error = "suspicious-plan",
                        planPath = item.PlanPath,
                        findings = safety.Findings
                    });

                plans.Add(plan);

                var runId = Guid.NewGuid().ToString("N");
                if (!runIds.Add(runId))
                    return Results.BadRequest(new { error = "duplicate-run-id", runId });

                var submitRequest = new SubmitRequest
                {
                    RunId = runId,
                    PlanPath = item.PlanPath,
                    SubmittedAt = clock.UtcNow,
                    SafetyOverrideApproved = item.SafetyOverrideApproved,
                    JobDefinitionName = item.JobDefinitionName,
                    JobName = item.JobName,
                    FolderPairId = item.FolderPairId
                };
                submitRequests.Add(submitRequest);

                children.Add(new JobGroupChildRecord(
                    RunId: runId,
                    PlanPath: item.PlanPath,
                    FolderPairId: item.FolderPairId,
                    DisplayName: item.DisplayName,
                    JobDefinitionName: item.JobDefinitionName));
            }

            var destinationSpace = destinationSpaceScheduler.Schedule(plans);
            if (!destinationSpace.IsSafe || destinationSpace.RequiresReordering)
            {
                return Results.BadRequest(new
                {
                    error = "destination-space",
                    detail = DestinationSpaceScheduler.FormatBlockReason(destinationSpace),
                    findings = destinationSpace.Findings
                });
            }

            var group = await groupStore.CreateAsync(children, ct);
            var submitResults = new List<SubmitResultDto>(submitRequests.Count);
            foreach (var submitRequest in submitRequests)
            {
                try
                {
                    await SubmitProtocol.WriteAsync(submitRequest, options.SubmitFolder, ct);
                }
                catch (IOException ex)
                {
                    return Results.Conflict(new { error = "submit-run-id-collision", runId = submitRequest.RunId, detail = ex.Message });
                }
                submitResults.Add(new SubmitResultDto(
                    submitRequest.RunId,
                    Path.Combine(options.SubmitFolder, SubmitProtocol.SubmitFileName(submitRequest.RunId))));
            }

            return Results.Ok(new SubmitGroupResultDto(group.GroupId, group.GroupFolder, submitResults));
        });

        app.MapPost("/job-groups/{groupId}/cancel", async (
            string groupId,
            IJobGroupStore groupStore,
            IJobStore jobStore,
            IJobPauseController pause,
            CancellationToken ct) =>
            await ControlJobGroupAsync(groupId, groupStore, jobStore, pause, JobGroupControlAction.Cancel, ct));

        app.MapPost("/job-groups/{groupId}/pause", async (
            string groupId,
            IJobGroupStore groupStore,
            IJobStore jobStore,
            IJobPauseController pause,
            CancellationToken ct) =>
            await ControlJobGroupAsync(groupId, groupStore, jobStore, pause, JobGroupControlAction.Pause, ct));

        app.MapPost("/job-groups/{groupId}/resume", async (
            string groupId,
            IJobGroupStore groupStore,
            IJobStore jobStore,
            IJobPauseController pause,
            CancellationToken ct) =>
            await ControlJobGroupAsync(groupId, groupStore, jobStore, pause, JobGroupControlAction.Resume, ct));

        app.MapPost("/jobs/{runId}/cancel", async (
            string runId, IJobStore jobStore, IJobPauseController pause, CancellationToken ct) =>
        {
            JobHandle job;
            try { job = await jobStore.LoadJobAsync(runId, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
            catch (Exception ex) when (IsJobArtifactNotMaterialized(ex)) { return Results.NotFound(new { error = "unknown-run-id", runId }); }
            if (JobStatuses.IsTerminal(job.Metadata.Status))
                return Results.BadRequest(new { error = "job-terminal", runId, status = job.Metadata.Status.ToString() });

            pause.RequestCancel(runId);
            return Results.Ok(new JobControlResult(runId, "cancel-requested", pause.IsPaused(runId), pause.IsCancelRequested(runId)));
        });

        app.MapPost("/jobs/{runId}/pause", async (
            string runId, IJobStore jobStore, IJobPauseController pause, CancellationToken ct) =>
        {
            JobHandle job;
            try { job = await jobStore.LoadJobAsync(runId, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
            catch (Exception ex) when (IsJobArtifactNotMaterialized(ex)) { return Results.NotFound(new { error = "unknown-run-id", runId }); }
            if (JobStatuses.IsTerminal(job.Metadata.Status))
                return Results.BadRequest(new { error = "job-terminal", runId, status = job.Metadata.Status.ToString() });

            pause.Pause(runId);
            return Results.Ok(new JobControlResult(runId, "paused", pause.IsPaused(runId), pause.IsCancelRequested(runId)));
        });

        app.MapPost("/jobs/{runId}/resume", async (
            string runId, IJobStore jobStore, IJobPauseController pause, CancellationToken ct) =>
        {
            JobHandle job;
            try { job = await jobStore.LoadJobAsync(runId, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
            catch (Exception ex) when (IsJobArtifactNotMaterialized(ex)) { return Results.NotFound(new { error = "unknown-run-id", runId }); }
            if (JobStatuses.IsTerminal(job.Metadata.Status))
                return Results.BadRequest(new { error = "job-terminal", runId, status = job.Metadata.Status.ToString() });

            pause.Resume(runId);
            return Results.Ok(new JobControlResult(runId, "resumed", pause.IsPaused(runId), pause.IsCancelRequested(runId)));
        });
    }

    private enum JobGroupControlAction
    {
        Cancel,
        Pause,
        Resume
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private static bool IsJobArtifactNotMaterialized(Exception ex) =>
        ex is DirectoryNotFoundException or FileNotFoundException;

    private static IResult GetHealth(
        OrchestratorServiceOptions options,
        WizardWorkspaceOptions workspace,
        RuntimeConfigurationStore configuration,
        OrchestratorRecoveryStatus recoveryStatus)
    {
        var recovery = recoveryStatus.Snapshot;
        return Results.Ok(new OrchestratorHealth(
        Status: "ok",
        Role: "orchestrator",
        Version: DisplayVersion,
        TopologyRole: "orchestrator",
        OrchestratorId: options.OrchestratorId,
        EndpointId: options.EndpointId,
        KeyId: options.KeyId,
        ServiceConfigPath: options.ServiceConfigPath,
        ServiceCommandLine: options.ServiceCommandLine,
        SubmitFolder: options.SubmitFolder,
        JobsRoot: options.JobsRoot,
        ProfilesFolder: options.ProfilesFolder,
        ScratchFolder: workspace.ResolveScratchFolder(),
        DeepVerificationRoot: workspace.ResolveDeepVerificationRoot(),
        EndpointJobRoots: options.EndpointJobRoots.RootsByEndpointId,
        Configuration: configuration.GetSnapshot(),
        ExecutionMode: "EndpointWork",
        RecoveryStatus: recovery.Status,
        RecoveryMessage: recovery.Message));
    }

    private static async Task<IResult> ControlJobGroupAsync(
        string groupId,
        IJobGroupStore groupStore,
        IJobStore jobStore,
        IJobPauseController pause,
        JobGroupControlAction action,
        CancellationToken ct)
    {
        JobGroupRecord group;
        try { group = await groupStore.LoadAsync(groupId, ct); }
        catch (DirectoryNotFoundException) { return Results.NotFound(new { error = "unknown-group-id", groupId }); }
        catch (InvalidDataException ex) { return Results.BadRequest(new { error = "invalid-group-id", detail = ex.Message }); }

        var targetRunIds = new List<string>(group.Children.Count);
        foreach (var child in group.Children)
        {
            try
            {
                var job = await jobStore.LoadJobAsync(child.RunId, ct);
                if (JobStatuses.IsTerminal(job.Metadata.Status))
                    continue;
            }
            catch (Exception ex) when (IsJobArtifactNotMaterialized(ex))
            {
                // A created group child may still be waiting in the submit queue. Marking the
                // controller now ensures the child observes pause/cancel as soon as it is claimed.
            }

            targetRunIds.Add(child.RunId);
        }

        if (targetRunIds.Count == 0)
            return Results.BadRequest(new { error = "job-group-terminal", groupId });

        foreach (var runId in targetRunIds)
        {
            switch (action)
            {
                case JobGroupControlAction.Cancel:
                    pause.RequestCancel(runId);
                    break;
                case JobGroupControlAction.Pause:
                    pause.Pause(runId);
                    break;
                case JobGroupControlAction.Resume:
                    pause.Resume(runId);
                    break;
            }
        }

        var outcome = action switch
        {
            JobGroupControlAction.Cancel => "group-cancel-requested",
            JobGroupControlAction.Pause => "group-paused",
            JobGroupControlAction.Resume => "group-resumed",
            _ => "group-control-updated"
        };

        return Results.Ok(new JobControlResult(
            groupId,
            outcome,
            targetRunIds.All(pause.IsPaused),
            targetRunIds.Any(pause.IsCancelRequested)));
    }

    internal static async Task<IResult> GetJobEventsAsync(
        string runId,
        int? since,
        IJobStore jobStore,
        OrchestratorJobReconciliationService reconciliation,
        OrchestratorServiceOptions options,
        CancellationToken ct)
    {
        JobHandle job;
        try { job = await jobStore.LoadJobAsync(runId, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Results.StatusCode(ClientClosedRequestStatusCode);
        }
        catch (Exception ex) when (IsJobArtifactNotMaterialized(ex)) { return Results.NotFound(new { error = "unknown-run-id", runId }); }

        try
        {
            await ReconcileNonTerminalJobAsync(job, reconciliation, options, ct);
            var skip = since.GetValueOrDefault(0);
            var pathByActionId = job.Plan.Actions.ToDictionary(
                action => action.ActionId,
                action => action.RelativePath.Value,
                StringComparer.Ordinal);
            var events = new List<ActionEventDto>();
            var idx = 0;
            await foreach (var ev in job.EventLog.ReadAllAsync(ct))
            {
                if (idx >= skip)
                {
                    var progress = ReadActionProgress(ev);
                    events.Add(new ActionEventDto(
                        Index: idx,
                        ActionId: ev.ActionId,
                        Timestamp: ev.Timestamp,
                        FromState: ev.FromState,
                        ToState: ev.ToState,
                        Message: ev.Message,
                        RelativePath: pathByActionId.GetValueOrDefault(ev.ActionId),
                        BytesProcessed: progress.BytesProcessed,
                        TotalBytes: progress.TotalBytes));
                }
                idx++;
            }
            return Results.Ok(events);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Results.StatusCode(ClientClosedRequestStatusCode);
        }
    }

    private static async Task ReconcileNonTerminalJobAsync(
        JobHandle job,
        OrchestratorJobReconciliationService reconciliation,
        OrchestratorServiceOptions options,
        CancellationToken ct)
    {
        if (JobStatuses.IsTerminal(job.Metadata.Status))
            return;

        var roots = options.EndpointJobRoots.RootsByEndpointId.Values
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (roots.Length == 0)
            return;

        await reconciliation.ReconcileAsync(job, roots, ct);
    }

    private static string DisplayVersion =>
        typeof(OrchestratorHttpEndpoints).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion
        ?? typeof(OrchestratorHttpEndpoints).Assembly.GetName().Version?.ToString()
        ?? "0.0.0";

    private static string ShortRunId(string runId) =>
        runId.Length <= 8 ? runId : runId[..8];

    private static FolderPairDto ToFolderPairDto(SyncPlan plan, string id, string displayName) =>
        new(
            Id: id,
            DisplayName: displayName,
            IsEnabled: true,
            LeftPath: plan.LeftRoot,
            RightPath: plan.RightRoot,
            LeftEndpointId: null,
            RightEndpointId: null,
            SyncMode: plan.SyncMode.ToString(),
            CompareMode: plan.CompareMode.ToString(),
            VerificationMode: VerificationMode.ModifiedAndNewFilesOnly.ToString(),
            DeletePolicy: DeletePolicy.ReportOnly.ToString(),
            ConflictPolicy: ConflictPolicy.LeaveUnresolved.ToString());

    private static IReadOnlyList<DestinationVolumeFreeSpaceDto> GetDestinationFreeSpace(
        SyncPlan plan,
        IFileSystem fileSystem)
    {
        if (string.IsNullOrWhiteSpace(plan.RightRoot))
            return [];

        var volume = DestinationVolumeLabel(plan.RightRoot);
        long? available;
        try
        {
            available = fileSystem.GetAvailableFreeSpace(plan.RightRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            available = null;
        }

        return [new DestinationVolumeFreeSpaceDto(volume, available)];
    }

    private static string DestinationVolumeLabel(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            return string.IsNullOrWhiteSpace(root) ? path : root;
        }
        catch (ArgumentException)
        {
            return path;
        }
    }

    private static async Task<JobGroupSummaryDto> ToGroupDtoAsync(
        JobGroupRecord group,
        IJobStore jobStore,
        IReadOnlyDictionary<string, JobSummary>? jobSummaries,
        IClock clock,
        IJobPauseController pause,
        IPerformanceHistoryStore? performanceHistoryStore,
        ISyncPlanReader? planReader,
        bool includeExecutionProgress,
        CancellationToken ct)
    {
        var children = new List<JobGroupChildDto>(group.Children.Count);
        var progressSnapshots = new List<JobExecutionProgressDto>(group.Children.Count);
        string? displayName = null;
        string? jobDefinitionName = null;
        var now = clock.UtcNow;
        foreach (var child in group.Children)
        {
            JobStatus status = JobStatus.Created;
            string? jobFolder = null;
            DateTimeOffset? lastUpdatedAt = null;
            var failedActions = 0;
            var verificationFailedActions = 0;
            try
            {
                if (!includeExecutionProgress &&
                    jobSummaries is not null &&
                    jobSummaries.TryGetValue(child.RunId, out var summary))
                {
                    status = summary.Status;
                    jobFolder = summary.JobFolder;
                    lastUpdatedAt = summary.LastUpdatedAt;
                    displayName ??= summary.DisplayName;
                    jobDefinitionName ??= summary.JobDefinitionName;
                    children.Add(new JobGroupChildDto(
                        RunId: child.RunId,
                        PlanPath: child.PlanPath,
                        FolderPairId: child.FolderPairId,
                        DisplayName: child.DisplayName,
                        Status: status,
                        JobFolder: jobFolder,
                        LastUpdatedAt: lastUpdatedAt,
                        IsPaused: pause.IsPaused(child.RunId),
                        FailedActions: summary.FailedActions,
                        VerificationFailedActions: summary.VerificationFailedActions));
                    continue;
                }

                var job = await jobStore.LoadJobAsync(child.RunId, ct);
                status = job.Metadata.Status;
                jobFolder = job.JobFolder;
                lastUpdatedAt = job.Metadata.LastUpdatedAt;
                failedActions = job.Metadata.FailedActions;
                verificationFailedActions = job.Metadata.VerificationFailedActions;
                displayName ??= job.Metadata.DisplayName;
                jobDefinitionName ??= job.Metadata.ProfileId;
                if (includeExecutionProgress)
                {
                    var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, ct);
                    var history = performanceHistoryStore is null
                        ? null
                        : await TryLoadPerformanceHistoryAsync(
                            performanceHistoryStore,
                            job.Plan,
                            job.Metadata.ProfileId,
                            job.Metadata.FolderPairId,
                            job.Metadata.ExecutionDispatchProof?.ExecutorKind,
                            ct);
                    progressSnapshots.Add(
                        await JobExecutionProgressCalculator.CalculateAsync(job, now, states, ct, history));
                }
            }
            catch (Exception ex) when (IsJobArtifactNotMaterialized(ex))
            {
                // Submit file has been written but the orchestrator has not claimed it into a job yet.
                if (includeExecutionProgress && planReader is not null)
                    await TryAddPendingPlanProgressAsync(
                        planReader,
                        performanceHistoryStore,
                        child,
                        progressSnapshots,
                        ct);
            }

            children.Add(new JobGroupChildDto(
                RunId: child.RunId,
                PlanPath: child.PlanPath,
                FolderPairId: child.FolderPairId,
                DisplayName: child.DisplayName,
                Status: status,
                JobFolder: jobFolder,
                LastUpdatedAt: lastUpdatedAt,
                IsPaused: pause.IsPaused(child.RunId),
                FailedActions: failedActions,
                VerificationFailedActions: verificationFailedActions));
        }

        return new JobGroupSummaryDto(
            GroupId: group.GroupId,
            CreatedAt: group.CreatedAt,
            LastUpdatedAt: children.Select(c => c.LastUpdatedAt).Where(d => d is not null).DefaultIfEmpty(group.LastUpdatedAt).Max(),
            Status: JobGroupStatus.Aggregate(children.Select(c => c.Status)),
            GroupFolder: group.GroupFolder,
            Children: children,
            DisplayName: displayName,
            JobDefinitionName: jobDefinitionName,
            ExecutionProgress: includeExecutionProgress
                ? JobExecutionProgressAggregator.Aggregate(progressSnapshots)
                : null,
            IsPaused: children.Count > 0 && children.All(c => c.IsPaused));
    }

    private static async Task TryAddPendingPlanProgressAsync(
        ISyncPlanReader planReader,
        IPerformanceHistoryStore? performanceHistoryStore,
        JobGroupChildRecord child,
        ICollection<JobExecutionProgressDto> progressSnapshots,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(child.PlanPath) || !File.Exists(child.PlanPath))
            return;

        try
        {
            var plan = await planReader.ReadAsync(child.PlanPath, ct);
            var history = performanceHistoryStore is null
                ? null
                : await TryLoadPerformanceHistoryAsync(
                    performanceHistoryStore,
                    plan,
                    child.JobDefinitionName,
                    child.FolderPairId,
                    transferMode: null,
                    ct);
            progressSnapshots.Add(JobExecutionProgressCalculator.FromPendingPlan(plan, history));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Group status must remain readable even if a queued child's plan artifact disappeared
            // or became unreadable; review-plan loading reports that problem explicitly.
        }
    }

    private static async Task<PerformanceHistoryRecord?> TryLoadPerformanceHistoryAsync(
        IPerformanceHistoryStore performanceHistoryStore,
        SyncPlan plan,
        string? profileId,
        string? folderPairId,
        string? transferMode,
        CancellationToken ct)
    {
        var key = PerformanceHistoryKeyBuilder.TryBuild(
            plan,
            profileId,
            folderPairId,
            transferMode);
        if (key is null)
            return null;

        try
        {
            return await performanceHistoryStore.TryLoadAsync(key, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static (long? BytesProcessed, long? TotalBytes) ReadActionProgress(ActionEvent ev)
    {
        if (ev.Details is null)
            return (null, null);

        var bytesKey = ev.ToState == ActionState.DestinationVerifying ? "verifyBytes" : "bytesCopied";
        var totalKey = ev.ToState == ActionState.DestinationVerifying ? "verifyTotalBytes" : "totalBytes";

        return (
            ReadPositiveLong(ev.Details, bytesKey),
            ReadPositiveLong(ev.Details, totalKey));
    }

    private static long? ReadPositiveLong(IReadOnlyDictionary<string, string> details, string key)
    {
        return details.TryGetValue(key, out var raw) &&
            long.TryParse(
                raw,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var value) &&
            value >= 0
                ? value
                : null;
    }
}
