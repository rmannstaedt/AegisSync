namespace AegisSync.Service.Http;

// Phase 8 (ADR-014): minimal-API surface for the master service's loopback HTTP control channel.
// Endpoints are pure thin handlers around Application services and the file-based submit queue.
public static class MasterHttpEndpoints
{
    public static void MapAll(WebApplication app)
    {
        app.MapGet("/healthz", () => Results.Ok(new MasterHealth(
            Status: "ok",
            Role: "master",
            Version: typeof(MasterHttpEndpoints).Assembly.GetName().Version?.ToString() ?? "0.0.0")));

        app.MapGet("/jobs", async (IJobStore jobStore, CancellationToken ct) =>
        {
            var summaries = await jobStore.ListJobsAsync(ct);
            var dtos = new List<JobSummaryDto>(summaries.Count);
            foreach (var s in summaries.OrderByDescending(s => s.CreatedAt))
            {
                // CreatedAt is the only timestamp the JobSummary carries today;
                // LastUpdatedAt requires loading job metadata.
                var job = await jobStore.LoadJobAsync(s.RunId, ct);
                dtos.Add(new JobSummaryDto(
                    RunId: s.RunId,
                    CreatedAt: s.CreatedAt,
                    LastUpdatedAt: job.Metadata.LastUpdatedAt,
                    Status: s.Status,
                    JobFolder: s.JobFolder));
            }
            return Results.Ok(dtos);
        });

        app.MapGet("/jobs/{runId}", async (
            string runId, IJobStore jobStore, IJobPauseController pause, CancellationToken ct) =>
        {
            JobHandle job;
            try { job = await jobStore.LoadJobAsync(runId, ct); }
            catch (DirectoryNotFoundException) { return Results.NotFound(new { error = "unknown-run-id", runId }); }

            var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, ct);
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
                IsCancelRequested: pause.IsCancelRequested(job.RunId)));
        });

        app.MapGet("/jobs/{runId}/events", async (
            string runId, int? since, IJobStore jobStore, CancellationToken ct) =>
        {
            JobHandle job;
            try { job = await jobStore.LoadJobAsync(runId, ct); }
            catch (DirectoryNotFoundException) { return Results.NotFound(new { error = "unknown-run-id", runId }); }

            var skip = since.GetValueOrDefault(0);
            var events = new List<ActionEventDto>();
            var idx = 0;
            await foreach (var ev in job.EventLog.ReadAllAsync(ct))
            {
                if (idx >= skip)
                {
                    events.Add(new ActionEventDto(
                        Index: idx,
                        ActionId: ev.ActionId,
                        Timestamp: ev.Timestamp,
                        FromState: ev.FromState,
                        ToState: ev.ToState,
                        Message: ev.Message));
                }
                idx++;
            }
            return Results.Ok(events);
        });

        app.MapGet("/jobs/{runId}/report", async (
            string runId, IJobStore jobStore, CancellationToken ct) =>
        {
            JobHandle job;
            try { job = await jobStore.LoadJobAsync(runId, ct); }
            catch (DirectoryNotFoundException) { return Results.NotFound(new { error = "unknown-run-id", runId }); }

            var reportPath = Path.Combine(job.JobFolder, "reports", "report.json");
            if (!File.Exists(reportPath)) return Results.NotFound(new { error = "no-report-yet", runId });

            await using var stream = File.OpenRead(reportPath);
            var report = await JsonSerializer.DeserializeAsync<RunReport>(stream, JsonOptions, ct);
            return Results.Ok(report);
        });

        app.MapPost("/jobs/submit", async (
            SubmitDto request,
            MasterServiceOptions options,
            ISyncPlanReader planReader,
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

            var runId = string.IsNullOrWhiteSpace(plan.RunIdCandidate)
                ? Guid.NewGuid().ToString("N")
                : plan.RunIdCandidate;
            try
            {
                EndpointJobLayout.EnsureSafeSegment(runId);
            }
            catch (InvalidDataException ex)
            {
                return Results.BadRequest(new { error = "unsafe-run-id", detail = ex.Message });
            }
            var submitRequest = new SubmitRequest
            {
                RunId = runId,
                PlanPath = request.PlanPath,
                EndpointJobsFolder = request.EndpointJobsFolder ?? "",
                SubmittedAt = clock.UtcNow
            };
            await SubmitProtocol.WriteAsync(submitRequest, options.SubmitFolder, ct);
            var submitFile = Path.Combine(options.SubmitFolder, SubmitProtocol.SubmitFileName(runId));
            return Results.Ok(new SubmitResultDto(runId, submitFile));
        });

        app.MapPost("/jobs/{runId}/cancel", async (
            string runId, IJobStore jobStore, IJobPauseController pause, CancellationToken ct) =>
        {
            JobHandle job;
            try { job = await jobStore.LoadJobAsync(runId, ct); }
            catch (DirectoryNotFoundException) { return Results.NotFound(new { error = "unknown-run-id", runId }); }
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
            catch (DirectoryNotFoundException) { return Results.NotFound(new { error = "unknown-run-id", runId }); }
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
            catch (DirectoryNotFoundException) { return Results.NotFound(new { error = "unknown-run-id", runId }); }
            if (JobStatuses.IsTerminal(job.Metadata.Status))
                return Results.BadRequest(new { error = "job-terminal", runId, status = job.Metadata.Status.ToString() });

            pause.Resume(runId);
            return Results.Ok(new JobControlResult(runId, "resumed", pause.IsPaused(runId), pause.IsCancelRequested(runId)));
        });
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };
}
