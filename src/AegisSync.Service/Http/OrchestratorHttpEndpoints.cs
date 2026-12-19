using System.Reflection;

namespace AegisSync.Service.Http;

// ADR-014: minimal-API surface for the orchestrator service's loopback HTTP control channel.
// Endpoints are pure thin handlers around Application services and the file-based submit queue.
public static class OrchestratorHttpEndpoints
{
    private const int ClientClosedRequestStatusCode = 499;

    public static void MapAll(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            try { await next(context); }
            catch (WizardTaskStartBlockedException ex) when (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                await context.Response.WriteAsJsonAsync(new { error = ex.ErrorCode, status = ex.JobStatus,
                    taskId = ex.TaskId, detail = ex.Message }, context.RequestAborted);
            }
            catch (InvalidDataException ex) when (!context.Response.HasStarted &&
                (context.Request.Path.StartsWithSegments("/wizard") || context.Request.Path.StartsWithSegments("/plan")))
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(new { error = "preparation-record-unavailable", detail = ex.Message },
                    context.RequestAborted);
            }
            catch (FileBusyException ex) when (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = "1";
                await context.Response.WriteAsJsonAsync(new { error = "file-busy", message = ex.Message },
                    context.RequestAborted);
            }
        });

        app.MapGet("/health", GetHealth);

        app.MapGet("/jobs", async (OrchestratorStatusQueries queries, CancellationToken ct) =>
        {
            try { return Results.Ok(await queries.ListJobsAsync(ct)); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
        });

        app.MapGet("/job-groups", async (OrchestratorStatusQueries queries, CancellationToken ct) =>
        {
            try { return Results.Ok(await queries.ListGroupsAsync(ct)); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
        });

        app.MapGet("/job-groups/{groupId}", async (
            string groupId, bool? includeExecutionProgress, OrchestratorStatusQueries queries, CancellationToken ct) =>
        {
            try { return Results.Ok(await queries.ReadGroupAsync(groupId, includeExecutionProgress == true, ct)); }
            catch (DirectoryNotFoundException) { return Results.NotFound(new { error = "unknown-group-id", groupId }); }
            catch (InvalidDataException ex) { return Results.BadRequest(new { error = "invalid-group-id", detail = ex.Message }); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
        });

        app.MapGet("/job-groups/{groupId}/definition", async (
            string groupId,
            IJobGroupStore groupStore,
            IJobReader jobStore,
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
                        job.Metadata.FolderPairId ?? job.Plan.ReviewedFolderPairId ?? child.FolderPairId ?? $"pair-{pairs.Count + 1}",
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
                FolderPairs: pairs,
                JobDefinitionId: group.Children.Select(child => child.JobDefinitionId).Distinct(StringComparer.Ordinal)
                    .Take(2).ToArray() is [var definitionId] ? definitionId : null));
        });

        app.MapGet("/job-groups/{groupId}/review-plans", async (
            string groupId,
            IJobGroupStore groupStore,
            IJobReader jobStore,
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

        app.MapGet("/jobs/{runId}", async (string runId, OrchestratorStatusQueries queries, CancellationToken ct) =>
        {
            try { return Results.Ok(await queries.ReadJobAsync(runId, ct)); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
            catch (Exception ex) when (IsJobArtifactNotMaterialized(ex))
            {
                return Results.NotFound(new { error = "unknown-run-id", runId });
            }
        });

        app.MapGet("/jobs/{runId}/definition", async (
            string runId, IJobReader jobStore, CancellationToken ct) =>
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
                     ToFolderPairDto(job.Plan, job.Metadata.FolderPairId ?? job.Plan.ReviewedFolderPairId ?? "pair-1",
                        job.Metadata.FolderPairId ?? "Pair 1")
                 ],
                 JobDefinitionId: job.Metadata.JobDefinitionId));
        });

        app.MapGet("/jobs/{runId}/review-plans", async (
            string runId, IJobReader jobStore, CancellationToken ct) =>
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
                        job.Metadata.FolderPairId ?? job.Plan.ReviewedFolderPairId ?? "pair-1",
                        job.Metadata.FolderPairId ?? "Pair 1",
                        SyncPlanDtoMapper.ToDto(job.Plan, Path.Combine(job.JobFolder, "plan.json")))
                ]));
        });

        app.MapGet("/jobs/{runId}/events", GetJobEventsAsync);
        app.MapGet("/jobs/{runId}/event-page", async (
            string runId, long? position, int? limit, IJobEventPageReader jobStore, CancellationToken ct) =>
        {
            if (position is < 0 || limit is < 1 or > 256)
                return Results.BadRequest(new { error = "invalid-event-page" });
            try
            {
                var page = await jobStore.ReadEventPageAsync(runId, position ?? 0, limit ?? 128, ct);
                return Results.Ok(new ActionEventPageDto(page.Events.Select(ToPageEvent).ToArray(),
                    page.NextPosition, page.HasMore, page.ResetRequired));
            }
            catch (Exception ex) when (IsJobArtifactNotMaterialized(ex))
            {
                return Results.NotFound(new { error = "unknown-run-id", runId });
            }
        });

        app.MapGet("/jobs/{runId}/report", async (
            string runId, IJobReader jobStore, CancellationToken ct) =>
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

            await using var stream = new FileStream(
                reportPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
            var report = await PublishedRunReport.ReadAsync(stream, job.Metadata, ct);
            if (report is null)
                return Results.NotFound(new { error = "no-report-yet", runId });
            return Results.Ok(report);
        });

        app.MapGet("/jobs/{runId}/report/markdown", async (
            string runId, IJobReportReader jobStore, CancellationToken ct) =>
        {
            if (!EndpointJobLayout.IsSafeSegment(runId))
                return Results.NotFound(new { error = "unknown-run-id", runId });
            try
            {
                var report = await jobStore.OpenPublishedMarkdownAsync(runId, ct);
                return report is null
                    ? Results.NotFound(new { error = "no-report-yet", runId })
                    : Results.File(report, "text/markdown; charset=utf-8");
            }
            catch (Exception ex) when (IsJobArtifactNotMaterialized(ex))
            {
                return Results.NotFound(new { error = "unknown-run-id", runId });
            }
        });

        app.MapGet("/jobs/submit/{requestId:guid}/waiting", (Guid requestId, JobAdmissionService admission) =>
            Results.Ok(admission.IsRetryingAdmission(requestId, group: false)));
        app.MapGet("/job-groups/submit/{requestId:guid}/waiting", (Guid requestId, JobAdmissionService admission) =>
            Results.Ok(admission.IsRetryingAdmission(requestId, group: true)));

        app.MapPost("/jobs/submit", (
            SubmitDto request, JobAdmissionService admission, HttpContext context, CancellationToken ct) =>
            MapAdmissionAsync(() => admission.SubmitAsync(request, ct, ReviewCaller.Read(context))));

        app.MapPost("/job-groups/submit", (
            SubmitGroupDto request, JobAdmissionService admission, HttpContext context, CancellationToken ct) =>
            MapAdmissionAsync(() => admission.SubmitGroupAsync(request, ct, ReviewCaller.Read(context))));

        app.MapPost("/job-groups/{groupId}/cancel", (
            string groupId, OrchestratorControlService controls, CancellationToken ct) =>
            MapControlAsync(groupId, controls, JobControlMode.Cancel, group: true, ct));

        app.MapPost("/job-groups/{groupId}/pause", (
            string groupId, OrchestratorControlService controls, CancellationToken ct) =>
            MapControlAsync(groupId, controls, JobControlMode.Pause, group: true, ct));

        app.MapPost("/job-groups/{groupId}/resume", (
            string groupId, OrchestratorControlService controls, CancellationToken ct) =>
            MapControlAsync(groupId, controls, JobControlMode.Resume, group: true, ct));

        app.MapPost("/jobs/{runId}/cancel", (
            string runId, OrchestratorControlService controls, CancellationToken ct) =>
            MapControlAsync(runId, controls, JobControlMode.Cancel, group: false, ct));

        app.MapPost("/jobs/{runId}/pause", (
            string runId, OrchestratorControlService controls, CancellationToken ct) =>
            MapControlAsync(runId, controls, JobControlMode.Pause, group: false, ct));

        app.MapPost("/jobs/{runId}/resume", (
            string runId, OrchestratorControlService controls, CancellationToken ct) =>
            MapControlAsync(runId, controls, JobControlMode.Resume, group: false, ct));
    }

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
        RecoveryMessage: recovery.Message,
        EndpointReachability: options.EndpointAvailability?.Snapshot(options.EndpointJobRoots),
        Scheduler: options.Scheduler.Snapshot));
    }

    private static async Task<IResult> MapControlAsync(
        string id, OrchestratorControlService controls, JobControlMode mode, bool group, CancellationToken ct)
    {
        try
        {
            var result = group
                ? await controls.RequestGroupAsync(id, mode, ct)
                : await controls.RequestAsync(id, mode, ct);
            return Results.Ok(result);
        }
        catch (JobControlTerminalException ex)
        {
            return group
                ? Results.BadRequest(new { error = "job-group-terminal", groupId = id })
                : Results.BadRequest(new { error = "job-terminal", runId = id, status = ex.Status?.ToString() });
        }
        catch (Exception ex) when (IsJobArtifactNotMaterialized(ex))
        {
            return group
                ? Results.NotFound(new { error = "unknown-group-id", groupId = id })
                : Results.NotFound(new { error = "unknown-run-id", runId = id });
        }
        catch (InvalidDataException ex) when (group)
        {
            return Results.BadRequest(new { error = "invalid-group-id", detail = ex.Message });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Results.StatusCode(ClientClosedRequestStatusCode);
        }
    }

    internal static async Task<IResult> GetJobEventsAsync(
        string runId,
        int? since,
        IJobReader jobStore,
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

    private static async Task<IResult> MapAdmissionAsync<T>(Func<Task<T>> admit)
    {
        try
        {
            return Results.Ok(await admit());
        }
        catch (JobAdmissionException ex)
        {
            if (ex.InnerException is WizardTaskStartBlockedException blocked)
                return Results.Conflict(new
                {
                    error = ex.Code, status = blocked.JobStatus, taskId = blocked.TaskId,
                    detail = ex.Message, rejectedAdmission = ex.RejectedAdmission
                });

            var error = new
            {
                error = ex.Code,
                rejectedAdmission = ex.RejectedAdmission,
                planPath = ex.PlanPath,
                detail = ex.Message,
                findings = ex.Findings
            };
            return ex.IsConflict ? Results.Conflict(error) : Results.BadRequest(error);
        }
        catch (FileBusyException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Results.Conflict(new { error = "submit-write-failed", detail = ex.Message });
        }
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
            LeftEndpointId: plan.LeftEndpointId,
            RightEndpointId: plan.RightEndpointId,
            SyncMode: plan.SyncMode.ToString(),
            CompareMode: plan.CompareMode.ToString(),
            VerificationMode: VerificationMode.ModifiedAndNewFilesOnly.ToString(),
            DeletePolicy: plan.ReviewedDeletePolicy?.ToString() ?? "Unknown",
            ConflictPolicy: ConflictPolicy.LeaveUnresolved.ToString());

    private static ActionEventDto ToPageEvent(ActionEvent ev, int index)
    {
        var progress = ReadActionProgress(ev);
        return new(index, ev.ActionId, ev.Timestamp, ev.FromState, ev.ToState, ev.Message, ev.RelativePath,
            progress.BytesProcessed, progress.TotalBytes);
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
