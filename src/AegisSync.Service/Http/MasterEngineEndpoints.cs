using AegisSync.Application;
using AegisSync.Domain;
using AegisSync.Infrastructure;
using AegisSync.Service.Roles;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace AegisSync.Service.Http;

// Phase 8.1 (ADR-017): engine-driving HTTP endpoints layered on top of ADR-014.
// Each handler is a thin adapter around an Application service:
//   POST /scan       → ScanService
//   POST /plan       → ChecksumComparer/FastComparer + OneWayLeftToRightPlanGenerator
//   POST /preflight  → PreflightService
//   GET  /profiles   → JsonProfileRepository (lists *.profile.json from MasterServiceOptions.ProfilesFolder)
//   GET  /profiles/{name}
//   POST /profiles
//
// Manifests, diffs, and plans land in MasterServiceOptions.ScratchFolder; the wizard refers
// to them by path through subsequent calls. Disk artefacts persist until manually cleaned.
public static class MasterEngineEndpoints
{
    public static void MapAll(WebApplication app)
    {
        app.MapPost("/wizard/tasks/scan", (
            ScanRequestDto request,
            WizardTaskManager tasks) =>
        {
            if (string.IsNullOrWhiteSpace(request.Folder))
                return Results.BadRequest(new { error = "folder-required" });
            if (!Directory.Exists(request.Folder) && !request.AllowMissingAsEmpty)
                return Results.BadRequest(new { error = "folder-not-found", folder = request.Folder });

            return Results.Ok(tasks.StartScan(request));
        });

        app.MapPost("/wizard/tasks/plan", (
            PlanRequestDto request,
            WizardTaskManager tasks) =>
        {
            if (!File.Exists(request.LeftManifestPath))
                return Results.BadRequest(new { error = "left-manifest-not-found", path = request.LeftManifestPath });
            if (!File.Exists(request.RightManifestPath))
                return Results.BadRequest(new { error = "right-manifest-not-found", path = request.RightManifestPath });

            return Results.Ok(tasks.StartPlan(request));
        });

        app.MapPost("/wizard/tasks/preflight", (
            PreflightRequestDto request,
            WizardTaskManager tasks) =>
        {
            return Results.Ok(tasks.StartPreflight(request));
        });

        app.MapGet("/wizard/tasks", (
            WizardTaskManager tasks) =>
        {
            return Results.Ok(tasks.List());
        });

        app.MapGet("/wizard/tasks/{taskId}", (
            string taskId,
            WizardTaskManager tasks) =>
        {
            var task = tasks.Get(taskId);
            return task is null
                ? Results.NotFound(new { error = "wizard-task-not-found", taskId })
                : Results.Ok(task);
        });

        app.MapPost("/wizard/tasks/{taskId}/cancel", (
            string taskId,
            WizardTaskManager tasks) =>
        {
            var task = tasks.Cancel(taskId);
            return task is null
                ? Results.NotFound(new { error = "wizard-task-not-found", taskId })
                : Results.Ok(task);
        });

        app.MapDelete("/wizard/tasks/completed", (
            WizardTaskManager tasks) =>
        {
            return Results.Ok(new { deleted = tasks.ClearTerminal() });
        });

        app.MapDelete("/wizard/tasks", (
            WizardTaskManager tasks) =>
        {
            return Results.Ok(new { deleted = tasks.ClearAll() });
        });

        app.MapPost("/scan", async (
            ScanRequestDto request,
            MasterServiceOptions options,
            ScanService scanService,
            IClock clock,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Folder))
                return Results.BadRequest(new { error = "folder-required" });
            if (!Directory.Exists(request.Folder) && !request.AllowMissingAsEmpty)
                return Results.BadRequest(new { error = "folder-not-found", folder = request.Folder });

            var scratch = ResolveScratchFolder(options);
            Directory.CreateDirectory(scratch);

            // Manifest filename: <utc-timestamp>-<safe-folder-name>.manifest.jsonl
            var ts = clock.UtcNow.ToString("yyyyMMddTHHmmssfff");
            var safeName = MakeSafeFileSegment(request.Folder);
            var manifestPath = Path.Combine(scratch, $"{ts}-{safeName}.manifest.jsonl");

            if (!Directory.Exists(request.Folder) && request.AllowMissingAsEmpty)
            {
                await WriteEmptyManifestAsync(manifestPath, request.Folder, clock, ct);
            }
            else
            {
                await scanService.ScanAsync(
                    new ScanRequest(
                        RootPath: request.Folder,
                        OutputPath: manifestPath,
                        ComputeHash: request.Hash),
                    ct);
            }

            // Read back counts + total size by parsing manifest footer/entries.
            var (fileCount, errorCount, totalBytes) = await SummariseManifestAsync(manifestPath, ct);
            return Results.Ok(new ScanResultDto(manifestPath, fileCount, errorCount, totalBytes));
        });

        app.MapPost("/plan", async (
            PlanRequestDto request,
            MasterServiceOptions options,
            IManifestReader manifestReader,
            ISyncPlanWriter planWriter,
            IClock clock,
            CancellationToken ct) =>
        {
            if (!File.Exists(request.LeftManifestPath))
                return Results.BadRequest(new { error = "left-manifest-not-found", path = request.LeftManifestPath });
            if (!File.Exists(request.RightManifestPath))
                return Results.BadRequest(new { error = "right-manifest-not-found", path = request.RightManifestPath });
            if (!Enum.TryParse<SyncMode>(request.SyncMode, ignoreCase: true, out var syncMode))
                return Results.BadRequest(new { error = "unknown-sync-mode", value = request.SyncMode });
            if (syncMode is not (SyncMode.OneWayLeftToRight or SyncMode.VerifyOnly))
                return Results.BadRequest(new { error = "sync-mode-not-implemented", value = syncMode.ToString() });
            if (!Enum.TryParse<CompareMode>(request.CompareMode, ignoreCase: true, out var compareMode))
                return Results.BadRequest(new { error = "unknown-compare-mode", value = request.CompareMode });

            var leftDoc = await manifestReader.ReadAsync(request.LeftManifestPath, ct);
            var rightDoc = await manifestReader.ReadAsync(request.RightManifestPath, ct);

            DiffResult diff;
            try
            {
                diff = compareMode == CompareMode.Fast
                    ? new FastComparer().Compare(leftDoc.Entries, rightDoc.Entries)
                    : new ChecksumComparer().Compare(leftDoc.Entries, rightDoc.Entries);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = "compare-failed", detail = ex.Message });
            }

            var plan = new OneWayLeftToRightPlanGenerator(clock).Generate(
                diff, syncMode, leftDoc.Header.RootPath, rightDoc.Header.RootPath);

            var scratch = ResolveScratchFolder(options);
            Directory.CreateDirectory(scratch);
            var ts = clock.UtcNow.ToString("yyyyMMddTHHmmssfff");
            var planPath = Path.Combine(scratch, $"{ts}-{plan.RunIdCandidate}.plan.json");
            await planWriter.WriteAsync(plan, planPath, ct);

            var byType = plan.Actions.GroupBy(a => a.Type).ToDictionary(g => g.Key, g => g.Count());
            var totalCopyBytes = plan.Actions
                .Where(a => a.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite)
                .Sum(a => a.ExpectedSizeBytes ?? 0L);

            return Results.Ok(new PlanResultDto(
                PlanPath: planPath,
                LeftRoot: plan.LeftRoot,
                RightRoot: plan.RightRoot,
                SyncMode: plan.SyncMode.ToString(),
                CompareMode: plan.CompareMode.ToString(),
                TotalActions: plan.Actions.Count,
                CopyNew: byType.GetValueOrDefault(SyncActionType.CopyNew),
                CopyOverwrite: byType.GetValueOrDefault(SyncActionType.CopyOverwrite),
                Verify: byType.GetValueOrDefault(SyncActionType.Verify),
                Report: byType.GetValueOrDefault(SyncActionType.Report),
                TotalCopyBytes: totalCopyBytes,
                Actions: plan.Actions.Select(a => new PlanActionDto(
                    ActionId: a.ActionId,
                    RelativePath: a.RelativePath.Value,
                    Type: a.Type.ToString(),
                    Reason: a.Reason.ToString(),
                    ExpectedSizeBytes: a.ExpectedSizeBytes,
                    Approval: a.Approval.ToString())).ToArray()));
        });

        app.MapPost("/plan/approvals", async (
            PlanApprovalRequestDto request,
            ISyncPlanReader planReader,
            ISyncPlanWriter planWriter,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.PlanPath))
                return Results.BadRequest(new { error = "plan-path-required" });
            if (!File.Exists(request.PlanPath))
                return Results.BadRequest(new { error = "plan-not-found", path = request.PlanPath });

            var approvals = new Dictionary<string, PlanActionApproval>(StringComparer.Ordinal);
            foreach (var item in request.Actions)
            {
                if (string.IsNullOrWhiteSpace(item.ActionId))
                    return Results.BadRequest(new { error = "action-id-required" });
                if (!Enum.TryParse<PlanActionApproval>(item.Approval, ignoreCase: true, out var approval))
                    return Results.BadRequest(new { error = "unknown-approval", actionId = item.ActionId, value = item.Approval });
                approvals[item.ActionId] = approval;
            }

            var plan = await planReader.ReadAsync(request.PlanPath, ct);
            var updated = plan with
            {
                Actions = plan.Actions.Select(a => approvals.TryGetValue(a.ActionId, out var approval)
                    ? a with { Approval = approval }
                    : a).ToArray()
            };

            await planWriter.WriteAsync(updated, request.PlanPath, ct);
            return Results.Ok(PlanToDto(updated, request.PlanPath));
        });

        app.MapPost("/preflight", async (
            PreflightRequestDto request,
            MasterServiceOptions options,
            IProfileRepository profileRepo,
            ISyncPlanReader planReader,
            PreflightService preflight,
            CancellationToken ct) =>
        {
            SyncProfile profile;
            if (!string.IsNullOrWhiteSpace(request.ProfilePath))
            {
                if (!File.Exists(request.ProfilePath))
                    return Results.BadRequest(new { error = "profile-not-found", path = request.ProfilePath });
                profile = await profileRepo.ReadAsync(request.ProfilePath, ct);
                if (!string.IsNullOrWhiteSpace(request.FolderPairId))
                {
                    var pair = profile.FolderPairs.FirstOrDefault(p =>
                        string.Equals(p.Id, request.FolderPairId, StringComparison.Ordinal));
                    if (pair is null)
                        return Results.BadRequest(new { error = "folder-pair-not-found", folderPairId = request.FolderPairId });
                    profile = new SyncProfile
                    {
                        SchemaVersion = profile.SchemaVersion,
                        Id = profile.Id,
                        Name = profile.Name,
                        FolderPairs = [pair],
                        Endpoints = profile.Endpoints
                    };
                }
            }
            else if (!string.IsNullOrWhiteSpace(request.LeftPath) && !string.IsNullOrWhiteSpace(request.RightPath))
            {
                // Synthesize a one-pair ephemeral profile for ad-hoc wizard runs.
                profile = new SyncProfile
                {
                    Id = "wizard-adhoc",
                    Name = "Wizard ad-hoc",
                    FolderPairs =
                    [
                        new FolderPair
                        {
                            Id = "pair-1",
                            DisplayName = "Pair 1",
                            IsEnabled = true,
                            LeftPath = request.LeftPath,
                            RightPath = request.RightPath,
                            SyncMode = SyncMode.OneWayLeftToRight,
                            CompareMode = CompareMode.Checksum
                        }
                    ]
                };
            }
            else
            {
                return Results.BadRequest(new { error = "missing-input", detail = "Provide profilePath OR both leftPath and rightPath." });
            }

            SyncPlan? plan = null;
            if (!string.IsNullOrWhiteSpace(request.PlanPath))
            {
                if (!File.Exists(request.PlanPath))
                    return Results.BadRequest(new { error = "plan-not-found", path = request.PlanPath });
                plan = await planReader.ReadAsync(request.PlanPath, ct);
            }

            var results = preflight.Run(profile, options.JobsRoot, plan, options.EndpointJobsFolder);
            return Results.Ok(new PreflightResultDto(
                results.Select(r => new PreflightIssueDto(
                    Severity: r.Severity.ToString(),
                    Code: r.Code,
                    Message: r.Message,
                    Subject: r.Subject)).ToArray()));
        });

        app.MapGet("/profiles", async (
            MasterServiceOptions options,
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
                        FolderPairCount: profile.FolderPairs.Count));
                }
                catch (Exception)
                {
                    // Skip unreadable profiles; they show up via /profiles individually.
                }
            }
            return Results.Ok(summaries);
        });

        app.MapGet("/profiles/{name}", async (
            string name,
            MasterServiceOptions options,
            IProfileRepository profileRepo,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(options.ProfilesFolder))
                return Results.BadRequest(new { error = "profiles-folder-not-configured" });
            if (!IsSafeProfileName(name))
                return Results.BadRequest(new { error = "unsafe-profile-name", name });

            var path = Path.Combine(options.ProfilesFolder, name + ".profile.json");
            if (!File.Exists(path))
                return Results.NotFound(new { error = "profile-not-found", name });

            var profile = await profileRepo.ReadAsync(path, ct);
            return Results.Ok(ProfileToDto(profile));
        });

        app.MapPost("/profiles", async (
            SaveProfileRequestDto request,
            MasterServiceOptions options,
            IProfileRepository profileRepo,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(options.ProfilesFolder))
                return Results.BadRequest(new { error = "profiles-folder-not-configured" });
            if (!IsSafeProfileName(request.Name))
                return Results.BadRequest(new { error = "unsafe-profile-name", name = request.Name });

            Directory.CreateDirectory(options.ProfilesFolder);
            var path = Path.Combine(options.ProfilesFolder, request.Name + ".profile.json");
            var profile = DtoToProfile(request.Profile);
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
            await profileRepo.WriteAsync(profile, path, ct);
            return Results.Ok(new { name = request.Name, path });
        });
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static string ResolveScratchFolder(MasterServiceOptions options) =>
        string.IsNullOrWhiteSpace(options.ScratchFolder)
            ? Path.Combine(options.JobsRoot, "WizardScratch")
            : options.ScratchFolder;

    private static string MakeSafeFileSegment(string raw)
    {
        var stem = Path.GetFileName(raw.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(stem))
            stem = raw.Replace(':', '_').Replace('\\', '_').Replace('/', '_');
        foreach (var ch in Path.GetInvalidFileNameChars())
            stem = stem.Replace(ch, '_');
        if (stem.Length > 32) stem = stem[..32];
        return stem;
    }

    private static bool IsSafeProfileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name is "." or "..") return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return !name.Contains(Path.DirectorySeparatorChar)
            && !name.Contains(Path.AltDirectorySeparatorChar);
    }

    private static async Task<(int FileCount, int ErrorCount, long TotalBytes)> SummariseManifestAsync(
        string manifestPath, CancellationToken ct)
    {
        var fileCount = 0;
        var errorCount = 0;
        var totalBytes = 0L;

        using var reader = new StreamReader(manifestPath);
        string? line;
        while ((line = await reader.ReadLineAsync(ct)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("type", out var typeEl)) continue;
                var typeName = typeEl.GetString();
                if (typeName == "file")
                {
                    fileCount++;
                    if (root.TryGetProperty("sizeBytes", out var sz) && sz.ValueKind == JsonValueKind.Number)
                        totalBytes += sz.GetInt64();
                }
                else if (typeName == "error")
                {
                    errorCount++;
                }
            }
            catch { /* skip malformed lines */ }
        }
        return (fileCount, errorCount, totalBytes);
    }

    private static async Task WriteEmptyManifestAsync(
        string manifestPath,
        string rootPath,
        IClock clock,
        CancellationToken ct)
    {
        await using var session = new JsonlManifestWriter().Open(manifestPath);
        await session.WriteHeaderAsync(new ManifestHeader
        {
            RunId = Guid.NewGuid().ToString("N"),
            FolderPairId = "pair-1",
            RootPath = rootPath,
            ScannedAt = clock.UtcNow
        }, ct);
        await session.WriteFooterAsync(new ManifestFooter
        {
            TotalFiles = 0,
            TotalErrors = 0,
            CompletedAt = clock.UtcNow
        }, ct);
    }

    private static ProfileDto ProfileToDto(SyncProfile profile) => new(
        SchemaVersion: profile.SchemaVersion,
        Id: profile.Id,
        Name: profile.Name,
        FolderPairs: profile.FolderPairs.Select(p => new FolderPairDto(
            Id: p.Id,
            DisplayName: p.DisplayName,
            IsEnabled: p.IsEnabled,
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

    private static SyncProfile DtoToProfile(ProfileDto dto) => new()
    {
        SchemaVersion = string.IsNullOrWhiteSpace(dto.SchemaVersion) ? "1" : dto.SchemaVersion,
        Id = dto.Id,
        Name = dto.Name,
        FolderPairs = dto.FolderPairs.Select(p => new FolderPair
        {
            Id = p.Id,
            DisplayName = p.DisplayName,
            IsEnabled = p.IsEnabled,
            LeftPath = p.LeftPath,
            RightPath = p.RightPath,
            LeftEndpointId = p.LeftEndpointId,
            RightEndpointId = p.RightEndpointId,
            SyncMode = Enum.TryParse<SyncMode>(p.SyncMode, ignoreCase: true, out var sm) ? sm : SyncMode.VerifyOnly,
            CompareMode = Enum.TryParse<CompareMode>(p.CompareMode, ignoreCase: true, out var cm) ? cm : CompareMode.Fast,
            VerificationMode = Enum.TryParse<VerificationMode>(p.VerificationMode, ignoreCase: true, out var vm) ? vm : VerificationMode.ModifiedAndNewFilesOnly,
            DeletePolicy = Enum.TryParse<DeletePolicy>(p.DeletePolicy, ignoreCase: true, out var dp) ? dp : DeletePolicy.ReportOnly,
            ConflictPolicy = Enum.TryParse<ConflictPolicy>(p.ConflictPolicy, ignoreCase: true, out var cp) ? cp : ConflictPolicy.LeaveUnresolved
        }).ToArray(),
        Endpoints = dto.Endpoints.Select(e => new EndpointDefinition { Id = e.Id, MachineName = e.MachineName }).ToArray()
    };

    private static PlanResultDto PlanToDto(SyncPlan plan, string planPath)
    {
        var byType = plan.Actions.GroupBy(a => a.Type).ToDictionary(g => g.Key, g => g.Count());
        var totalCopyBytes = plan.Actions
            .Where(a => a.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite)
            .Sum(a => a.ExpectedSizeBytes ?? 0L);

        return new PlanResultDto(
            PlanPath: planPath,
            LeftRoot: plan.LeftRoot,
            RightRoot: plan.RightRoot,
            SyncMode: plan.SyncMode.ToString(),
            CompareMode: plan.CompareMode.ToString(),
            TotalActions: plan.Actions.Count,
            CopyNew: byType.GetValueOrDefault(SyncActionType.CopyNew),
            CopyOverwrite: byType.GetValueOrDefault(SyncActionType.CopyOverwrite),
            Verify: byType.GetValueOrDefault(SyncActionType.Verify),
            Report: byType.GetValueOrDefault(SyncActionType.Report),
            TotalCopyBytes: totalCopyBytes,
            Actions: plan.Actions.Select(a => new PlanActionDto(
                ActionId: a.ActionId,
                RelativePath: a.RelativePath.Value,
                Type: a.Type.ToString(),
                Reason: a.Reason.ToString(),
                ExpectedSizeBytes: a.ExpectedSizeBytes,
                Approval: a.Approval.ToString())).ToArray());
    }
}
