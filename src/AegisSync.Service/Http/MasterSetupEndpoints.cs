namespace AegisSync.Service.Http;

public static class MasterSetupEndpoints
{
    public static void MapAll(WebApplication app)
    {
        app.MapGet("/setup/data/preview", async (
            HttpRequest request,
            MasterServiceOptions options,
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
                result.Paths.Select(ToPreviewDto).ToArray()));
        });

        app.MapDelete("/setup/data", async (
            HttpRequest request,
            MasterServiceOptions options,
            WizardWorkspaceOptions workspace,
            SetupDataResetService resetService,
            CancellationToken ct) =>
        {
            var result = await resetService.ResetAsync(
                new SetupDataResetRequest(BuildClearTargets(options, workspace, ReadRequestedTargetKinds(request))),
                ct);

            if (!result.Succeeded)
            {
                return Results.Conflict(new
                {
                    error = result.ErrorCode,
                    runIds = result.ActiveRunIds,
                    taskIds = result.ActiveWizardTaskIds,
                    paths = result.Paths.Select(p => new
                    {
                        p.Name,
                        p.Path,
                        status = p.Status.ToString(),
                        p.Reason
                    }).ToArray()
                });
            }

            return Results.Ok(new ClearAllDataResultDto(
                result.Paths.Select(ToDto).ToArray()));
        });
    }

    private static IReadOnlyList<SetupDataResetTarget> BuildClearTargets(
        MasterServiceOptions options,
        WizardWorkspaceOptions workspace,
        IReadOnlySet<string> requestedTargetKinds)
    {
        var targets = new List<SetupDataResetTarget>
        {
            Target(
                "Submit queue",
                options.SubmitFolder,
                SetupDataResetTargetKind.SubmitQueue,
                SubmitProtocol.DefaultSubmitFolder),
            Target(
                "Jobs",
                options.JobsRoot,
                SetupDataResetTargetKind.JobsRoot,
                FileSystemJobStore.DefaultRoot),
            Target(
                "Scratch",
                workspace.ResolveScratchFolder(),
                SetupDataResetTargetKind.WizardScratch,
                Path.Combine(FileSystemJobStore.DefaultRoot, "WizardScratch"),
                ProgramDataAegisSyncRoot("WizardScratch"))
        };

        foreach (var root in options.EndpointJobRoots.RootsByEndpointId
            .OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase))
        {
            targets.Add(Target(
                $"Endpoint jobs ({root.Key})",
                root.Value,
                SetupDataResetTargetKind.EndpointJobsRoot,
                ProgramDataAegisSyncRoot("EndpointJobs")));
        }

        if (!string.IsNullOrWhiteSpace(options.EndpointJobsFolder))
        {
            targets.Add(Target(
                "Endpoint jobs",
                options.EndpointJobsFolder,
                SetupDataResetTargetKind.EndpointJobsRoot,
                ProgramDataAegisSyncRoot("EndpointJobs")));
        }

        if (!string.IsNullOrWhiteSpace(options.ProfilesFolder))
        {
            targets.Add(Target(
                "Profiles",
                options.ProfilesFolder,
                SetupDataResetTargetKind.Profiles,
                ProgramDataAegisSyncRoot("Profiles")));
        }

        if (!string.IsNullOrWhiteSpace(workspace.DeepVerificationRoot))
        {
            targets.Add(Target(
                "Deep verification reports",
                workspace.ResolveDeepVerificationRoot(),
                SetupDataResetTargetKind.DeepVerificationReports,
                ProgramDataAegisSyncRoot("DeepVerification")));
        }

        var filtered = requestedTargetKinds.Count == 0
            ? targets
            : targets
                .Where(t => requestedTargetKinds.Contains(t.Kind.ToString()))
                .ToList();

        return filtered
            .Where(r => !string.IsNullOrWhiteSpace(r.Path))
            .GroupBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToArray();
    }

    private static IReadOnlySet<string> ReadRequestedTargetKinds(HttpRequest request) =>
        request.Query.TryGetValue("target", out var values)
            ? values
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private static SetupDataResetTarget Target(
        string name,
        string path,
        SetupDataResetTargetKind kind,
        params string[] knownOwnedRoots) =>
        new(
            name,
            Path.GetFullPath(path),
            kind,
            knownOwnedRoots.Any(root => PathsEqual(path, root)));

    private static string ProgramDataAegisSyncRoot(string child) =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AegisSync",
            child);

    private static bool PathsEqual(string left, string right) =>
        string.Equals(
            TrimSeparators(Path.GetFullPath(left)),
            TrimSeparators(Path.GetFullPath(right)),
            StringComparison.OrdinalIgnoreCase);

    private static string TrimSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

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
}
