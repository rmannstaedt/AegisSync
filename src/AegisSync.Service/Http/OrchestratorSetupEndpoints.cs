namespace AegisSync.Service.Http;

// Exposes setup preview and cleanup through the local orchestrator control surface.
public static class OrchestratorSetupEndpoints
{
    public static void MapAll(WebApplication app)
    {
        app.MapGet("/maintenance/check", async (
            OrchestratorServiceOptions options, OrchestratorRecoveryStatus recovery,
            SetupDataResetService resetService, CancellationToken ct) =>
        {
            var activity = await resetService.CheckActivityAsync(ct);
            return Results.Ok(new MaintenanceCheck
            {
                Activity = activity,
                RecoveryStatus = recovery.Snapshot.Status,
                EndpointReachability = options.EndpointAvailability?.Snapshot(options.EndpointJobRoots)
                    ?? new Dictionary<string, string>(),
                Scheduler = options.Scheduler.Snapshot,
                ObservedAtUtc = DateTimeOffset.UtcNow
            });
        });

        app.MapGet("/setup/data/preview", async (
            HttpRequest request,
            OrchestratorServiceOptions options,
            WizardWorkspaceOptions workspace,
            SetupDataResetService resetService,
            CancellationToken ct) =>
        {
            var result = await resetService.PreviewAsync(
                new SetupDataResetRequest(BuildClearTargets(options, workspace, ReadRequestedTargetKinds(request))),
                ct);

            if (!result.Succeeded)
                return SetupConflict(result.ErrorCode, result.ActiveRunIds, result.ActiveWizardTaskIds, result.Paths);

            return Results.Ok(new ClearAllDataPreviewDto(
                result.Paths.Select(ToPreviewDto).ToArray(), result.Revision!));
        });

        app.MapDelete("/setup/data", async (
            HttpRequest request,
            OrchestratorServiceOptions options,
            WizardWorkspaceOptions workspace,
            SetupDataResetService resetService,
            CancellationToken ct) =>
        {
            var result = await resetService.ResetAsync(
                new SetupDataResetRequest(
                    BuildClearTargets(options, workspace, ReadRequestedTargetKinds(request)),
                    request.Headers[ClearAllDataPreviewDto.RevisionHeader].ToString()),
                ct);

            if (!result.Succeeded)
            {
                return Results.Conflict(new
                {
                    error = result.ErrorCode,
                    detail = ClearErrorDetail(result.ErrorCode, result.OperationId),
                    runIds = result.ActiveRunIds,
                    taskIds = result.ActiveWizardTaskIds,
                    result.OperationId,
                    paths = result.Paths.Select(ToDto).ToArray()
                });
            }

            return Results.Ok(new ClearAllDataResultDto(
                result.Paths.Select(ToDto).ToArray(), result.OperationId));
        });
    }

    private static IReadOnlyList<SetupDataResetTarget> BuildClearTargets(
        OrchestratorServiceOptions options,
        WizardWorkspaceOptions workspace,
        IReadOnlySet<string> requestedTargetKinds)
    {
        var targets = new List<SetupDataResetTarget>
        {
            new("Submit queue", options.SubmitFolder, SetupDataResetTargetKind.SubmitQueue),
            new("Jobs", options.JobsRoot, SetupDataResetTargetKind.JobsRoot),
            new("Scratch", workspace.ResolveScratchFolder(), SetupDataResetTargetKind.WizardScratch)
        };

        foreach (var root in options.EndpointJobRoots.RootsByEndpointId
            .OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase))
        {
            targets.Add(new SetupDataResetTarget(
                $"Endpoint work ({root.Key})",
                root.Value,
                SetupDataResetTargetKind.EndpointJobsRoot));
        }

        if (!string.IsNullOrWhiteSpace(options.ProfilesFolder))
        {
            targets.Add(new SetupDataResetTarget(
                "Profiles",
                options.ProfilesFolder,
                SetupDataResetTargetKind.Profiles));
        }

        if (!string.IsNullOrWhiteSpace(workspace.DeepVerificationRoot))
        {
            targets.Add(new SetupDataResetTarget(
                "Deep verification reports",
                workspace.ResolveDeepVerificationRoot(),
                SetupDataResetTargetKind.DeepVerificationReports));
        }

        var filtered = requestedTargetKinds.Count == 0
            ? targets
            : targets
                .Where(t => requestedTargetKinds.Contains(t.Kind.ToString()))
                .ToList();

        return filtered
            .Where(r => !string.IsNullOrWhiteSpace(r.Path))
            .ToArray();
    }

    private static IReadOnlySet<string> ReadRequestedTargetKinds(HttpRequest request) =>
        request.Query.TryGetValue("target", out var values)
            ? values
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private static ClearDataPathResultDto ToDto(SetupDataResetPathResult result) =>
        new(
            result.Name,
            result.Path,
            result.WasPresent,
            result.DeletedEntries,
            result.Status.ToString(),
            result.Reason);

    private static ClearDataPathPreviewDto ToPreviewDto(SetupDataResetPathPreview preview) =>
        new(
            preview.Name,
            preview.Path,
            preview.Kind.ToString(),
            preview.Mode?.ToString() ?? "",
            preview.Status.ToString(),
            preview.WasPresent,
            preview.Entries
                .Select(e => new ClearDataPreviewEntryDto(e.Path, e.Kind.ToString()))
                .ToArray(),
            preview.Reason);

    private static IResult SetupConflict(
        string? errorCode,
        IReadOnlyList<string> runIds,
        IReadOnlyList<string> taskIds,
        IReadOnlyList<SetupDataResetPathPreview> paths) =>
        Results.Conflict(new
        {
            error = errorCode,
            detail = ClearErrorDetail(errorCode, null),
            runIds,
            taskIds,
            paths = paths.Select(p => new
            {
                p.Name,
                p.Path,
                status = p.Status.ToString(),
                p.Reason
            }).ToArray()
        });

    private static string? ClearErrorDetail(string? error, Guid? operationId) => error switch
    {
        "accepted-work-present" => "Wait for the accepted jobs to finish before clearing setup.",
        "work-state-unavailable" => "Work records could not be verified. Check job, task and submit records before clearing setup.",
        "clear-preview-required" or "stale-clear-preview" => "Refresh and confirm the current clear preview.",
        "clear-journal-unavailable" => "The cleanup record could not be saved.",
        "clear-interrupted" => $"Cleanup stopped before completion. Review cleanup record {operationId:N} and refresh the preview.",
        _ => null
    };
}
