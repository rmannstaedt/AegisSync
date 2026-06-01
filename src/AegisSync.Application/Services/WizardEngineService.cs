namespace AegisSync.Application;

public sealed class WizardEngineService
{
    private readonly ScanService _scanService;
    private readonly IManifestReader _manifestReader;
    private readonly IManifestWriter _manifestWriter;
    private readonly ISyncPlanWriter _planWriter;
    private readonly IProfileRepository _profileRepo;
    private readonly ISyncPlanReader _planReader;
    private readonly PreflightService _preflight;
    private readonly IFileSystem _fileSystem;
    private readonly IClock _clock;

    public WizardEngineService(
        ScanService scanService,
        IManifestReader manifestReader,
        IManifestWriter manifestWriter,
        ISyncPlanWriter planWriter,
        IProfileRepository profileRepo,
        ISyncPlanReader planReader,
        PreflightService preflight,
        IFileSystem fileSystem,
        IClock clock)
    {
        _scanService = scanService;
        _manifestReader = manifestReader;
        _manifestWriter = manifestWriter;
        _planWriter = planWriter;
        _profileRepo = profileRepo;
        _planReader = planReader;
        _preflight = preflight;
        _fileSystem = fileSystem;
        _clock = clock;
    }

    public async Task<ScanResultDto> ScanAsync(
        ScanRequestDto request,
        WizardWorkspaceOptions workspace,
        CancellationToken cancellationToken = default,
        IProgress<ScanProgress>? progress = null)
    {
        var scratch = workspace.ResolveScratchFolder();
        _fileSystem.EnsureDirectory(scratch);

        var ts = _clock.UtcNow.ToString("yyyyMMddTHHmmssfff");
        var manifestPath = Path.Combine(scratch, $"{ts}-{MakeSafeFileSegment(request.Folder)}.manifest.jsonl");

        if (!_fileSystem.DirectoryExists(request.Folder))
        {
            if (!request.AllowMissingAsEmpty)
                throw new WizardEngineValidationException(
                    "folder-not-found",
                    $"Folder '{request.Folder}' was not found.",
                    request.Folder);

            await WriteEmptyManifestAsync(manifestPath, request.Folder, cancellationToken);
            return new ScanResultDto(manifestPath, 0, 0, 0);
        }

        var summary = await _scanService.ScanAsync(
            new ScanRequest(
                RootPath: request.Folder,
                OutputPath: manifestPath,
                ComputeHash: request.Hash),
            cancellationToken,
            progress);

        return new ScanResultDto(
            manifestPath,
            summary.FileCount,
            summary.ErrorCount,
            summary.TotalBytes);
    }

    public async Task<PlanResultDto> PlanAsync(
        PlanRequestDto request,
        WizardWorkspaceOptions workspace,
        CancellationToken cancellationToken = default,
        IProgress<string>? stageProgress = null)
    {
        stageProgress?.Report("Reading manifests...");
        var leftDoc = await _manifestReader.ReadAsync(request.LeftManifestPath, cancellationToken);
        var rightDoc = await _manifestReader.ReadAsync(request.RightManifestPath, cancellationToken);

        if (!Enum.TryParse<SyncMode>(request.SyncMode, ignoreCase: true, out var syncMode))
            throw new WizardEngineValidationException(
                "unknown-sync-mode",
                $"Unknown sync mode '{request.SyncMode}'.",
                request.SyncMode);
        if (syncMode is not (SyncMode.OneWayLeftToRight or SyncMode.VerifyOnly))
            throw new WizardEngineValidationException(
                "sync-mode-not-implemented",
                $"Sync mode '{syncMode}' is not implemented.",
                syncMode.ToString());
        if (!Enum.TryParse<CompareMode>(request.CompareMode, ignoreCase: true, out var compareMode))
            throw new WizardEngineValidationException(
                "unknown-compare-mode",
                $"Unknown compare mode '{request.CompareMode}'.",
                request.CompareMode);

        stageProgress?.Report("Comparing manifests...");
        var diff = compareMode == CompareMode.Fast
            ? new FastComparer().Compare(leftDoc.Entries, rightDoc.Entries)
            : new ChecksumComparer().Compare(leftDoc.Entries, rightDoc.Entries);

        stageProgress?.Report("Building plan...");
        var plan = new OneWayLeftToRightPlanGenerator(_clock).Generate(
            diff,
            syncMode,
            leftDoc.Header.RootPath,
            rightDoc.Header.RootPath);

        var scratch = workspace.ResolveScratchFolder();
        _fileSystem.EnsureDirectory(scratch);
        var ts = _clock.UtcNow.ToString("yyyyMMddTHHmmssfff");
        var planPath = Path.Combine(scratch, $"{ts}-{plan.RunIdCandidate}.plan.json");
        await _planWriter.WriteAsync(plan, planPath, cancellationToken);

        return PlanToDto(plan, planPath);
    }

    public async Task<PlanResultDto> SavePlanApprovalsAsync(
        PlanApprovalRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var plan = await _planReader.ReadAsync(request.PlanPath, cancellationToken);
        var updated = ApplyApprovals(plan, request);

        await _planWriter.WriteAsync(updated, request.PlanPath, cancellationToken);
        return PlanToDto(updated, request.PlanPath);
    }

    public async Task<PreflightResultDto> CheckDestinationSpaceAsync(
        DestinationSpaceCheckRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (request.Plans.Count == 0)
            return new PreflightResultDto([]);

        var plans = new List<SyncPlan>(request.Plans.Count);
        foreach (var planRequest in request.Plans)
        {
            var plan = await _planReader.ReadAsync(planRequest.PlanPath, cancellationToken);
            plans.Add(ApplyApprovals(plan, planRequest));
        }

        var results = _preflight.RunDestinationSpaceSchedule(plans);
        return new PreflightResultDto(results.Select(r => new PreflightIssueDto(
            r.Severity.ToString(),
            r.Code,
            r.Message,
            r.Subject)).ToArray());
    }

    public async Task<PreflightResultDto> PreflightAsync(
        PreflightRequestDto request,
        WizardWorkspaceOptions workspace,
        CancellationToken cancellationToken = default)
    {
        var profile = await BuildProfileAsync(request, cancellationToken);
        var plan = string.IsNullOrWhiteSpace(request.PlanPath)
            ? null
            : await _planReader.ReadAsync(request.PlanPath, cancellationToken);
        var estimate = request.EstimatedDestinationBytes is { } estimatedBytes
            ? new DestinationCapacityEstimate(
                estimatedBytes,
                request.EstimatedDestinationReason)
            : null;

        var results = _preflight.Run(
            profile,
            workspace.JobsRoot,
            plan,
            workspace.EndpointJobsFolder,
            estimate);
        return new PreflightResultDto(results.Select(r => new PreflightIssueDto(
            r.Severity.ToString(),
            r.Code,
            r.Message,
            r.Subject)).ToArray());
    }

    private async Task<SyncProfile> BuildProfileAsync(
        PreflightRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request.ProfilePath))
        {
            var profile = await _profileRepo.ReadAsync(request.ProfilePath, cancellationToken);
            if (string.IsNullOrWhiteSpace(request.FolderPairId))
                return profile;

            var pair = profile.FolderPairs.FirstOrDefault(p =>
                string.Equals(p.Id, request.FolderPairId, StringComparison.Ordinal));
            if (pair is null)
            {
                throw new WizardEngineValidationException(
                    "folder-pair-not-found",
                    $"Folder pair '{request.FolderPairId}' was not found in the profile.",
                    request.FolderPairId);
            }

            return new SyncProfile
            {
                SchemaVersion = profile.SchemaVersion,
                Id = profile.Id,
                Name = profile.Name,
                FolderPairs = [pair],
                Endpoints = profile.Endpoints
            };
        }

        if (!string.IsNullOrWhiteSpace(request.LeftPath) && !string.IsNullOrWhiteSpace(request.RightPath))
        {
            return new SyncProfile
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

        throw new WizardEngineValidationException(
            "missing-input",
            "Provide profilePath OR both leftPath and rightPath.");
    }

    private async Task WriteEmptyManifestAsync(
        string manifestPath,
        string rootPath,
        CancellationToken cancellationToken)
    {
        await using var session = _manifestWriter.Open(manifestPath);
        await session.WriteHeaderAsync(new ManifestHeader
        {
            RunId = Guid.NewGuid().ToString("N"),
            FolderPairId = "pair-1",
            RootPath = rootPath,
            ScannedAt = _clock.UtcNow
        }, cancellationToken);
        await session.WriteFooterAsync(new ManifestFooter
        {
            TotalFiles = 0,
            TotalErrors = 0,
            CompletedAt = _clock.UtcNow
        }, cancellationToken);
    }

    private static string MakeSafeFileSegment(string raw)
    {
        var stem = Path.GetFileName(raw.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(stem))
            stem = raw.Replace(':', '_').Replace('\\', '_').Replace('/', '_');
        foreach (var ch in Path.GetInvalidFileNameChars())
            stem = stem.Replace(ch, '_');
        return stem.Length > 32 ? stem[..32] : stem;
    }

    private static SyncPlan ApplyApprovals(SyncPlan plan, PlanApprovalRequestDto request)
    {
        var approvals = new Dictionary<string, PlanActionApproval>(StringComparer.Ordinal);
        foreach (var item in request.Actions)
        {
            if (string.IsNullOrWhiteSpace(item.ActionId))
                throw new WizardEngineValidationException("action-id-required", "Action id is required.");
            if (!Enum.TryParse<PlanActionApproval>(item.Approval, ignoreCase: true, out var approval))
                throw new WizardEngineValidationException(
                    "unknown-approval",
                    $"Unknown approval '{item.Approval}' for action '{item.ActionId}'.",
                    item.Approval);
            approvals[item.ActionId] = approval;
        }

        return plan with
        {
            Actions = plan.Actions.Select(a => approvals.TryGetValue(a.ActionId, out var approval)
                ? a with { Approval = approval }
                : a).ToArray()
        };
    }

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
                a.ActionId,
                a.RelativePath.Value,
                a.Type.ToString(),
                a.Reason.ToString(),
                a.ExpectedSizeBytes,
                a.Approval.ToString(),
                a.ExpectedDestinationSizeBytes,
                a.Message)).ToArray());
    }
}
