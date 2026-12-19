namespace AegisSync.Service.Http;

// ADR-017: engine-driving HTTP endpoints layered on top of ADR-014.
// Handlers validate the HTTP contract and delegate run-preparation/plan/preflight workflow to
// Application services. Profile endpoints remain host-local profile management adapters.
public static class OrchestratorEngineEndpoints
{
    private const int ClientClosedRequestStatusCode = 499;

    public static void MapAll(WebApplication app)
    {
        app.MapPost("/wizard/tasks/plan", (
            PlanRequestDto request,
            WizardTaskService tasks) =>
        {
            if (!File.Exists(request.LeftManifestPath))
                return Results.BadRequest(new { error = "left-manifest-not-found", path = request.LeftManifestPath });
            if (!File.Exists(request.RightManifestPath))
                return Results.BadRequest(new { error = "right-manifest-not-found", path = request.RightManifestPath });

            return Results.Ok(tasks.StartPlan(request));
        }).AddEndpointFilter(WithSetupWorkGateAsync);

        app.MapPost("/wizard/tasks/review-direction", async (PlanApprovalRequestDto request, WizardTaskService tasks,
            ReviewLifetime reviews, HttpContext context, CancellationToken ct) =>
        {
            if (request.TwoWayChoices is not { Count: > 0 } || request.Actions.Count != 0 ||
                string.IsNullOrWhiteSpace(request.PlanRevision))
                return Results.BadRequest(new { error = "review-direction-required" });
            if (!File.Exists(request.PlanPath))
                return Results.BadRequest(new { error = "plan-not-found", path = request.PlanPath });
            var desktop = ReviewCaller.Read(context);
            var owner = (await reviews.RequireOwnerAsync(desktop, [request.PlanPath], ct)).SingleOrDefault();
            return Results.Ok(tasks.StartReviewDirectionChange(request, owner?.TaskId, desktop) with { Review = null });
        }).AddEndpointFilter(WithSetupWorkGateAsync);

        app.MapPost("/wizard/tasks/preflight", (
            PreflightRequestDto request,
            WizardTaskService tasks) =>
        {
            if (string.IsNullOrWhiteSpace(request.ProfilePath))
                return Results.BadRequest(new
                {
                    error = "profile-required",
                    detail = "Run preparation requires a saved job definition/profile."
                });
            if (!File.Exists(request.ProfilePath))
                return Results.BadRequest(new { error = "profile-not-found", path = request.ProfilePath });
            if (!string.IsNullOrWhiteSpace(request.PlanPath) && !File.Exists(request.PlanPath))
                return Results.BadRequest(new { error = "plan-not-found", path = request.PlanPath });

            return Results.Ok(tasks.StartPreflight(request));
        }).AddEndpointFilter(WithSetupWorkGateAsync);

        app.MapPost("/wizard/tasks/run-preparation", async (
            RunPreparationRequestDto request, HttpContext context, JobAdmissionService admission,
            OrchestratorServiceOptions options,
            IProfileRepository profileRepo,
            WizardTaskService tasks,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.JobDefinitionName))
                return Results.BadRequest(new
                {
                    error = "job-definition-required",
                    detail = "Run preparation requires a saved job definition."
                });
            if (string.IsNullOrWhiteSpace(options.ProfilesFolder))
                return Results.BadRequest(new { error = "profiles-folder-not-configured" });
            if (!IsSafeProfileName(request.JobDefinitionName))
                return Results.BadRequest(new { error = "unsafe-profile-name", name = request.JobDefinitionName });
            var profilePath = Path.Combine(options.ProfilesFolder, request.JobDefinitionName + ".profile.json");
            if (!File.Exists(profilePath))
                return Results.NotFound(new { error = "profile-not-found", name = request.JobDefinitionName });
            var profile = await profileRepo.ReadAsync(profilePath, ct);
            if (request.JobDefinitionId is { } expected &&
                !string.Equals(expected, profile.Id, StringComparison.Ordinal))
                return ProfileChanged(request.JobDefinitionName);

            var definitionValidation = ValidateRunPreparationMatchesDefinition(request, profile);
            if (definitionValidation is not null)
                return definitionValidation;

            if (request.FolderPairs.Count == 0)
                return Results.BadRequest(new { error = "folder-pairs-required" });
            foreach (var pair in request.FolderPairs)
            {
                if (string.IsNullOrWhiteSpace(pair.LeftPath))
                    return Results.BadRequest(new { error = "left-path-required", folderPairId = pair.Id });
                if (string.IsNullOrWhiteSpace(pair.RightPath))
                    return Results.BadRequest(new { error = "right-path-required", folderPairId = pair.Id });
            }

            await RequireIdleAsync(admission, tasks, ct);
            return Results.Ok(tasks.StartRunPreparation(request with { JobDefinitionId = profile.Id }, ct, ReviewCaller.Read(context)) with { Review = null });
        }).AddEndpointFilter(WithSetupWorkGateAsync);

        app.MapPost("/wizard/tasks/deep-verification", async (
            JobAdmissionService admission,
            DeepVerificationRequestDto request,
            OrchestratorServiceOptions options,
            IProfileRepository profileRepo,
            WizardTaskService tasks,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(options.ProfilesFolder))
                return Results.BadRequest(new { error = "profiles-folder-not-configured" });
            if (!IsSafeProfileName(request.ProfileName))
                return Results.BadRequest(new { error = "unsafe-profile-name", name = request.ProfileName });

            var path = Path.Combine(options.ProfilesFolder, request.ProfileName + ".profile.json");
            var profile = await ReadProfileIfPresentAsync(profileRepo, path, ct);
            if (profile is null)
                return Results.NotFound(new { error = "profile-not-found", name = request.ProfileName });
            if (request.JobDefinitionId is { } expected && !string.Equals(expected, profile.Id, StringComparison.Ordinal))
                return ProfileChanged(request.ProfileName);

            await RequireIdleAsync(admission, tasks, ct);
            return Results.Ok(tasks.StartDeepVerification(request.ProfileName, profile, ct));
        }).AddEndpointFilter(WithSetupWorkGateAsync);

        app.MapGet("/wizard/tasks", (
            WizardTaskService tasks, CancellationToken ct) =>
        {
            return Results.Ok(tasks.List(ct).Select(t => t with { Review = null }));
        });

        app.MapGet("/wizard/tasks/{taskId}", (
            string taskId,
            WizardTaskService tasks) =>
        {
            var task = tasks.Get(taskId);
            return task is null
                ? Results.NotFound(new { error = "wizard-task-not-found", taskId })
                : Results.Ok(task with { Review = null });
        });

        app.MapGet("/wizard/tasks/{taskId}/report/markdown", (
            string taskId, WizardTaskService tasks, WizardWorkspaceOptions workspace, IDeepVerificationReportStore reports) =>
        {
            if (!EndpointJobLayout.IsSafeSegment(taskId) ||
                tasks.Get(taskId) is not { Status: "Succeeded", DeepVerificationResult: not null })
                return Results.NotFound(new { error = "no-deep-verification-report", taskId });

            var report = reports.OpenMarkdown(Path.Combine(workspace.ResolveDeepVerificationRoot(), taskId));
            return report is null
                ? Results.NotFound(new { error = "no-deep-verification-report", taskId })
                : Results.File(report, "text/markdown; charset=utf-8");
        });

        app.MapPost("/wizard/tasks/{taskId}/cancel", (HttpContext context,
            string taskId,
            WizardTaskService tasks) =>
        {
            var task = tasks.CancelOwned(taskId, ReviewCaller.Read(context));
            return task is null
                ? Results.NotFound(new { error = "wizard-task-not-found", taskId })
                : Results.Ok(task with { Review = null });
        });

        app.MapDelete("/wizard/review", async (WizardTaskService tasks, HttpContext context, CancellationToken ct) =>
        {
            if (ReviewCaller.Read(context) is not { } desktop) return Results.BadRequest();
            await tasks.ReconcileReviewsAsync(desktop, false, ct);
            return Results.NoContent();
        }).AddEndpointFilter(WithSetupWorkGateAsync);

        app.MapDelete("/wizard/tasks/completed", (
            WizardTaskService tasks, CancellationToken ct) =>
        {
            return Results.Ok(new { deleted = tasks.ClearTerminal(ct) });
        }).AddEndpointFilter(WithSetupWorkGateAsync);

        app.MapDelete("/wizard/tasks", async (
            WizardTaskService tasks, CancellationToken ct) =>
        {
            return Results.Ok(new { deleted = await tasks.ClearAllAsync(ct) });
        }).AddEndpointFilter(WithSetupWorkGateAsync);

        app.MapPost("/plan", async (
            PlanRequestDto request,
            WizardWorkspaceOptions workspace,
            WizardEngineService engine,
            CancellationToken ct) =>
        {
            if (!File.Exists(request.LeftManifestPath))
                return Results.BadRequest(new { error = "left-manifest-not-found", path = request.LeftManifestPath });
            if (!File.Exists(request.RightManifestPath))
                return Results.BadRequest(new { error = "right-manifest-not-found", path = request.RightManifestPath });
            if (!StrictEnumParser.TryParse<SyncMode>(request.SyncMode, out var syncMode))
                return Results.BadRequest(new { error = "unknown-sync-mode", value = request.SyncMode });
            if (!syncMode.IsOneWay())
                return Results.BadRequest(new { error = "sync-mode-not-implemented", value = syncMode.ToString() });
            if (!StrictEnumParser.TryParse<CompareMode>(request.CompareMode, out _))
                return Results.BadRequest(new { error = "unknown-compare-mode", value = request.CompareMode });

            try
            {
                return Results.Ok(await engine.PlanAsync(request, workspace, ct));
            }
            catch (WizardEngineValidationException ex)
            {
                return Results.BadRequest(new { error = ex.ErrorCode, value = ex.Value });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = "compare-failed", detail = ex.Message });
            }
        }).AddEndpointFilter(WithSetupWorkGateAsync);

        app.MapPost("/plan/approvals", async (
            PlanApprovalRequestDto request, ReviewLifetime reviews, HttpContext context,
            WizardEngineService engine,
            WizardWorkspaceOptions workspace,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.PlanPath))
                return Results.BadRequest(new { error = "plan-path-required" });
            if (!File.Exists(request.PlanPath))
                return Results.BadRequest(new { error = "plan-not-found", path = request.PlanPath });

            foreach (var item in request.Actions)
            {
                if (string.IsNullOrWhiteSpace(item.ActionId))
                    return Results.BadRequest(new { error = "action-id-required" });
                if (!StrictEnumParser.TryParse<PlanActionApproval>(item.Approval, out _))
                    return Results.BadRequest(new { error = "unknown-approval", actionId = item.ActionId, value = item.Approval });
            }

            try
            {
                var owner = (await reviews.RequireOwnerAsync(ReviewCaller.Read(context), [request.PlanPath], ct)).SingleOrDefault();
                return Results.Ok(await engine.SavePlanApprovalsAsync(request,
                    reviews.BindWorkspace(workspace, owner?.TaskId), ct));
            }
            catch (InvalidDataException ex)
            {
                return Results.Conflict(new { error = "plan-revision-changed", detail = ex.Message });
            }
            catch (WizardEngineValidationException ex)
            {
                return Results.BadRequest(new { error = ex.ErrorCode, value = ex.Value, detail = ex.Message });
            }
        }).AddEndpointFilter(WithSetupWorkGateAsync);

        app.MapPost("/plans/destination-space", async (
            DestinationSpaceCheckRequestDto request,
            WizardEngineService engine,
            CancellationToken ct) =>
        {
            if (request.Plans.Count == 0)
                return Results.BadRequest(new { error = "plans-required" });

            foreach (var plan in request.Plans)
            {
                if (string.IsNullOrWhiteSpace(plan.PlanPath))
                    return Results.BadRequest(new { error = "plan-path-required" });
                if (!File.Exists(plan.PlanPath))
                    return Results.BadRequest(new { error = "plan-not-found", path = plan.PlanPath });

                foreach (var item in plan.Actions)
                {
                    if (string.IsNullOrWhiteSpace(item.ActionId))
                        return Results.BadRequest(new { error = "action-id-required" });
                    if (!StrictEnumParser.TryParse<PlanActionApproval>(item.Approval, out _))
                        return Results.BadRequest(new { error = "unknown-approval", actionId = item.ActionId, value = item.Approval });
                }
            }

            try
            {
                return Results.Ok(await engine.CheckDestinationSpaceAsync(request, ct));
            }
            catch (WizardEngineValidationException ex)
            {
                return Results.BadRequest(new { error = ex.ErrorCode, value = ex.Value });
            }
        });

        app.MapPost("/preflight", async (
            PreflightRequestDto request,
            WizardWorkspaceOptions workspace,
            WizardEngineService engine,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.ProfilePath))
            {
                return Results.BadRequest(new
                {
                    error = "profile-required",
                    detail = "Run preparation requires a saved job definition/profile."
                });
            }
            if (!File.Exists(request.ProfilePath))
                return Results.BadRequest(new { error = "profile-not-found", path = request.ProfilePath });
            if (!string.IsNullOrWhiteSpace(request.PlanPath) && !File.Exists(request.PlanPath))
                return Results.BadRequest(new { error = "plan-not-found", path = request.PlanPath });

            try
            {
                return Results.Ok(await engine.PreflightAsync(request, workspace, ct));
            }
            catch (WizardEngineValidationException ex) when (ex.ErrorCode == "folder-pair-not-found")
            {
                return Results.BadRequest(new { error = ex.ErrorCode, folderPairId = ex.Value });
            }
            catch (WizardEngineValidationException ex) when (ex.ErrorCode == "profile-required")
            {
                return Results.BadRequest(new { error = ex.ErrorCode, detail = ex.Message });
            }
        });

        app.MapGet("/profiles", async (
            OrchestratorServiceOptions options,
            IProfileRepository profileRepo,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(options.ProfilesFolder))
                return Results.BadRequest(new { error = "profiles-folder-not-configured" });
            if (!Directory.Exists(options.ProfilesFolder))
                return Results.Ok(Array.Empty<ProfileSummaryDto>());

            var summaries = new List<ProfileSummaryDto>();
            foreach (var path in Directory.EnumerateFiles(options.ProfilesFolder, "*.profile.json"))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var profile = await profileRepo.ReadAsync(path, ct);
                    var name = Path.GetFileName(path);
                    if (name.EndsWith(".profile.json", StringComparison.OrdinalIgnoreCase))
                        name = name[..^".profile.json".Length];
                    summaries.Add(new ProfileSummaryDto(
                        Name: name,
                        Path: path,
                        Id: profile.Id,
                        DisplayName: profile.Name,
                        FolderPairCount: profile.FolderPairs.Count,
                        Revision: ProfileRevision(ProfileToDto(profile)),
                        DefinitionId: profile.Id));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return Results.StatusCode(ClientClosedRequestStatusCode);
                }
                catch (FileBusyException) { throw; }
                catch (Exception)
                {
                    // Skip unreadable profiles; they show up via /profiles individually.
                }
            }
            return Results.Ok(summaries);
        });

        app.MapGet("/profiles/{name}", async (
            string name,
            OrchestratorServiceOptions options,
            IProfileRepository profileRepo,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(options.ProfilesFolder))
                return Results.BadRequest(new { error = "profiles-folder-not-configured" });
            if (!IsSafeProfileName(name))
                return Results.BadRequest(new { error = "unsafe-profile-name", name });

            var path = Path.Combine(options.ProfilesFolder, name + ".profile.json");
            try
            {
                var profile = await ReadProfileIfPresentAsync(profileRepo, path, ct);
                if (profile is null)
                    return Results.NotFound(new { error = "profile-not-found", name });

                var dto = ProfileToDto(profile);
                return Results.Ok(dto with { Revision = ProfileRevision(dto) });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(ClientClosedRequestStatusCode);
            }
        });

        app.MapDelete("/profiles/{name}", async (
            string name,
            string? expectedRevision,
            OrchestratorServiceOptions options,
            IProfileRepository profileRepo,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(options.ProfilesFolder))
                return Results.BadRequest(new { error = "profiles-folder-not-configured" });
            if (!IsSafeProfileName(name))
                return Results.BadRequest(new { error = "unsafe-profile-name", name });

            var path = Path.Combine(options.ProfilesFolder, name + ".profile.json");
            var profile = await ReadProfileIfPresentAsync(profileRepo, path, ct);
            if (profile is null)
                return Results.NotFound(new { error = "profile-not-found", name });
            if (!string.Equals(expectedRevision, ProfileRevision(ProfileToDto(profile)), StringComparison.Ordinal))
                return ProfileChanged(name);

            ct.ThrowIfCancellationRequested();
            File.Delete(path);
            return Results.Ok(new { name });
        }).AddEndpointFilter(WithSetupWorkGateAsync);

        app.MapPost("/profiles", async (
            SaveProfileRequestDto request,
            OrchestratorServiceOptions options,
            IProfileRepository profileRepo,
            IClock clock,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(options.ProfilesFolder))
                return Results.BadRequest(new { error = "profiles-folder-not-configured" });
            if (!IsSafeProfileName(request.Name))
                return Results.BadRequest(new { error = "unsafe-profile-name", name = request.Name });

            var path = Path.Combine(options.ProfilesFolder, request.Name + ".profile.json");
            var existing = await ReadProfileIfPresentAsync(profileRepo, path, ct);
            SyncProfile profile;
            try
            {
                profile = DtoToProfile(request.Profile, existing?.Id ?? Guid.NewGuid().ToString("N"));
            }
            catch (ProfileDtoValidationException ex)
            {
                return Results.BadRequest(new
                {
                    error = "invalid-profile-value",
                    field = ex.Field,
                    value = ex.Value,
                    detail = ex.Message
                });
            }

            var validation = ProfileValidator.Validate(profile)
                .Where(r => r.Severity == PreflightSeverity.Error)
                .ToArray();
            if (validation.Length > 0)
            {
                return Results.BadRequest(new
                {
                    error = "profile-validation-failed",
                    issues = validation.Select(r => new
                    {
                        severity = r.Severity.ToString(),
                        code = r.Code,
                        message = r.Message,
                        subject = r.Subject
                    }).ToArray()
                });
            }
            var currentRevision = existing is null ? null : ProfileRevision(ProfileToDto(existing));
            if (!string.Equals(request.ExpectedRevision, currentRevision, StringComparison.Ordinal))
                return ProfileChanged(request.Name);

            var revision = ProfileRevision(ProfileToDto(profile));
            FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
                options.ProfilesFolder,
                SetupDataResetTargetKind.Profiles,
                "Saved sync profile root.",
                clock.UtcNow);
            Directory.CreateDirectory(options.ProfilesFolder);
            await profileRepo.WriteAsync(profile, path, ct);
            return Results.Ok(new SaveProfileResultDto(request.Name, path, revision, profile.Id));
        }).AddEndpointFilter(WithSetupWorkGateAsync);
    }

    private static async Task RequireIdleAsync(JobAdmissionService admission, WizardTaskService tasks, CancellationToken ct)
    {
        var active = await admission.FindIncumbentAsync(ct);
        if (active is not null)
            throw new WizardTaskStartBlockedException("job-active", "Running", null,
                $"The Orchestrator is running job '{active}'. Wait for it to finish.");
        await tasks.ReconcileReviewsAsync(null, false, ct);
    }

    private static async ValueTask<object?> WithSetupWorkGateAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var gate = context.HttpContext.RequestServices.GetRequiredService<ISetupWorkGate>();
        await using var lease = await gate.EnterAsync(context.HttpContext.RequestAborted);
        return await next(context);
    }

    private static IResult? ValidateRunPreparationMatchesDefinition(
        RunPreparationRequestDto request,
        SyncProfile profile)
    {
        var savedPairs = profile.FolderPairs
            .ToDictionary(p => p.Id, StringComparer.Ordinal);

        foreach (var pair in request.FolderPairs)
        {
            if (!savedPairs.TryGetValue(pair.Id, out var savedPair))
            {
                return Results.BadRequest(new
                {
                    error = "folder-pair-not-found",
                    folderPairId = pair.Id
                });
            }

            if (!PathsEqual(savedPair.LeftPath, pair.LeftPath)
                || !PathsEqual(savedPair.RightPath, pair.RightPath)
                || !SameEndpoint(savedPair.LeftEndpointId, pair.LeftEndpointId)
                || !SameEndpoint(savedPair.RightEndpointId, pair.RightEndpointId)
                || !StrictEnumParser.TryParse<SyncMode>(pair.SyncMode, out var direction)
                || direction != savedPair.SyncMode
                || !StrictEnumParser.TryParse<DeletePolicy>(pair.DeletePolicy, out _))
            {
                return Results.BadRequest(new
                {
                    error = "folder-pair-definition-mismatch",
                    folderPairId = pair.Id
                });
            }
        }

        if (request.FolderPairs.Count != savedPairs.Count ||
            request.FolderPairs.Select(pair => pair.Id).Distinct(StringComparer.Ordinal).Count() != savedPairs.Count)
            return Results.BadRequest(new { error = "folder-pair-scope-changed",
                detail = "Prepare all listed pairs. Use Skip in Review to exclude a pair for this run." });

        return null;
    }

    private static bool PathsEqual(string? left, string? right) =>
        string.Equals(
            left?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            right?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private static bool SameEndpoint(string? left, string? right) =>
        string.Equals(left ?? "", right ?? "", StringComparison.Ordinal);

    private static bool IsSafeProfileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name is "." or "..") return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return !name.Contains(Path.DirectorySeparatorChar)
            && !name.Contains(Path.AltDirectorySeparatorChar);
    }

    private static async Task<SyncProfile?> ReadProfileIfPresentAsync(
        IProfileRepository profiles, string path, CancellationToken cancellationToken)
    {
        try { return await profiles.ReadAsync(path, cancellationToken); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static string ProfileRevision(ProfileDto profile) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(profile)));

    private static IResult ProfileChanged(string name) => Results.Conflict(new
    {
        error = "profile-revision-conflict",
        name,
        detail = "The saved job already exists or has changed. Reload the job before editing or deleting it."
    });

    private static ProfileDto ProfileToDto(SyncProfile profile) => new(
        SchemaVersion: profile.SchemaVersion,
        Id: profile.Id,
        Name: profile.Name,
        FolderPairs: profile.FolderPairs.Select(p => new FolderPairDto(
            Id: p.Id,
            DisplayName: p.DisplayName,
            IsEnabled: true,
            LeftPath: p.LeftPath,
            RightPath: p.RightPath,
            LeftEndpointId: p.LeftEndpointId,
            RightEndpointId: p.RightEndpointId,
            SyncMode: p.SyncMode.ToString(),
            CompareMode: p.CompareMode.ToString(),
            VerificationMode: p.VerificationMode.ToString(),
            DeletePolicy: p.DeletePolicy.ToString(),
            ConflictPolicy: p.ConflictPolicy.ToString())).ToArray(),
        Endpoints: profile.Endpoints.Select(e => new EndpointDefinitionDto(e.Id, e.MachineName)).ToArray());

    private static SyncProfile DtoToProfile(ProfileDto dto, string definitionId)
    {
        if (dto is null)
            throw new ProfileDtoValidationException("profile", null, "Profile payload is required.");
        if (dto.FolderPairs is null)
            throw new ProfileDtoValidationException("profile.folderPairs", null, "Profile folderPairs is required.");

        var folderPairs = new List<FolderPair>();
        for (var i = 0; i < dto.FolderPairs.Count; i++)
        {
            var p = dto.FolderPairs[i]
                ?? throw new ProfileDtoValidationException($"profile.folderPairs[{i}]", null, "Profile folder pair is required.");
            var mode = ParseProfileEnum<SyncMode>(p.SyncMode, $"profile.folderPairs[{i}].syncMode");
            _ = ParseProfileEnum<DeletePolicy>(p.DeletePolicy, $"profile.folderPairs[{i}].deletePolicy");
            folderPairs.Add(new FolderPair
            {
                Id = p.Id,
                DisplayName = p.DisplayName,
                IsEnabled = true,
                LeftPath = p.LeftPath,
                RightPath = p.RightPath,
                LeftEndpointId = p.LeftEndpointId,
                RightEndpointId = p.RightEndpointId,
                SyncMode = mode,
                CompareMode = ParseProfileEnum<CompareMode>(p.CompareMode, $"profile.folderPairs[{i}].compareMode"),
                VerificationMode = ParseProfileEnum<VerificationMode>(p.VerificationMode, $"profile.folderPairs[{i}].verificationMode"),
                DeletePolicy = DeletePolicies.ForSavedPair(mode),
                ConflictPolicy = ParseProfileEnum<ConflictPolicy>(p.ConflictPolicy, $"profile.folderPairs[{i}].conflictPolicy")
            });
        }

        return new SyncProfile
        {
            SchemaVersion = string.IsNullOrWhiteSpace(dto.SchemaVersion) ? SyncProfile.CurrentSchemaVersion : dto.SchemaVersion,
            Id = definitionId,
            Name = dto.Name,
            FolderPairs = folderPairs,
            Endpoints = (dto.Endpoints ?? [])
                .Select(e => new EndpointDefinition { Id = e.Id, MachineName = e.MachineName })
                .ToArray()
        };
    }

    private static T ParseProfileEnum<T>(string? value, string field) where T : struct, Enum
    {
        if (!StrictEnumParser.TryParse<T>(value, out var parsed))
        {
            throw new ProfileDtoValidationException(
                field,
                value,
                $"Invalid profile value for '{field}': '{value}'. Valid values: {string.Join(", ", Enum.GetNames<T>())}.");
        }

        return parsed;
    }

    // Identifies the profile field and invalid value rejected by the control boundary.
    private sealed class ProfileDtoValidationException(string field, string? value, string message)
        : Exception(message)
    {
        public string Field { get; } = field;
        public string? Value { get; } = value;
    }
}
