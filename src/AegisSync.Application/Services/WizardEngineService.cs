namespace AegisSync.Application;

// Builds wizard plans and preflight results and persists exact approval revisions.
public sealed class WizardEngineService
{
    private readonly IManifestReader _manifestReader;
    private readonly ISyncPlanWriter _planWriter;
    private readonly IProfileRepository _profileRepo;
    private readonly ISyncPlanReader _planReader;
    private readonly PreflightService _preflight;
    private readonly IFileSystem _fileSystem;
    private readonly IClock _clock;
    private readonly EndpointPathNamespaces _endpointPaths;

    public WizardEngineService(
        IManifestReader manifestReader,
        ISyncPlanWriter planWriter,
        IProfileRepository profileRepo,
        ISyncPlanReader planReader,
        PreflightService preflight,
        IFileSystem fileSystem,
        IClock clock,
        EndpointPathNamespaces? endpointPaths = null)
    {
        _manifestReader = manifestReader;
        _planWriter = planWriter;
        _profileRepo = profileRepo;
        _planReader = planReader;
        _preflight = preflight;
        _fileSystem = fileSystem;
        _clock = clock;
        _endpointPaths = endpointPaths ?? EndpointPathNamespaces.Shared;
    }

    public async Task<PlanResultDto> PlanAsync(
        PlanRequestDto request,
        WizardWorkspaceOptions workspace,
        CancellationToken cancellationToken = default,
        IProgress<string>? stageProgress = null,
        string? jobDefinitionId = null)
    {
        stageProgress?.Report("Reading manifests...");
        var leftDoc = await _manifestReader.ReadAsync(request.LeftManifestPath, cancellationToken);
        var rightDoc = await _manifestReader.ReadAsync(request.RightManifestPath, cancellationToken);

        if (!StrictEnumParser.TryParse<SyncMode>(request.SyncMode, out var syncMode))
            throw new WizardEngineValidationException(
                "unknown-sync-mode",
                $"Unknown sync mode '{request.SyncMode}'.",
                request.SyncMode);
        if (syncMode is not (SyncMode.OneWayLeftToRight or SyncMode.VerifyOnly))
            throw new WizardEngineValidationException(
                "sync-mode-not-implemented",
                $"Sync mode '{syncMode}' is not implemented.",
                syncMode.ToString());
        if (!StrictEnumParser.TryParse<CompareMode>(request.CompareMode, out var compareMode))
            throw new WizardEngineValidationException(
                "unknown-compare-mode",
                $"Unknown compare mode '{request.CompareMode}'.",
                request.CompareMode);

        if (!StrictEnumParser.TryParse<DeletePolicy>(request.DeletePolicy, out var deletePolicy))
            throw new WizardEngineValidationException("unknown-delete-policy", $"Unknown removal policy '{request.DeletePolicy}'.", request.DeletePolicy);
        var mirror = deletePolicy == DeletePolicy.Delete;
        if (mirror && (syncMode != SyncMode.OneWayLeftToRight || string.IsNullOrWhiteSpace(jobDefinitionId)))
            throw new WizardEngineValidationException("mirror-job-required", "Mirror requires a saved left-to-right job definition.");

        stageProgress?.Report("Comparing manifests and building plan...");
        var plan = (mirror
            ? new LeftToRightMirrorPlanner(_clock).Generate(leftDoc, rightDoc)
            : new OneWayLeftToRightPlanGenerator(_clock).Generate(
                ManifestComparison.Compare(leftDoc, rightDoc, compareMode), syncMode,
                leftDoc.Header.RootPath, rightDoc.Header.RootPath)) with
        {
            EndpointPathRevision = _endpointPaths.Revision,
            JobDefinitionId = jobDefinitionId
        };

        var scratch = workspace.ResolveScratchFolder();
        _fileSystem.EnsureDirectory(scratch);
        var ts = _clock.UtcNow.ToString("yyyyMMddTHHmmssfff");
        var planPath = Path.Combine(scratch, $"{ts}-{plan.RunIdCandidate}-{NewScratchArtifactId()}.plan.json");
        await _planWriter.WriteAsync(plan, planPath, cancellationToken);

        return SyncPlanDtoMapper.ToDto(plan, planPath);
    }

    public async Task<PlanResultDto> SavePlanApprovalsAsync(
        PlanApprovalRequestDto request,
        WizardWorkspaceOptions workspace,
        CancellationToken cancellationToken = default)
    {
        var plan = await _planReader.ReadAsync(request.PlanPath, cancellationToken);
        if (PlanExecutionAdmission.CheckRevision(plan, request.PlanRevision) is { } rejection)
            throw new WizardEngineValidationException(rejection.Code, rejection.Message);

        var updated = ApplyApprovals(plan, request);
        if (updated.Actions.SequenceEqual(plan.Actions))
            return SyncPlanDtoMapper.ToDto(plan, request.PlanPath);

        var scratch = workspace.ResolveScratchFolder();
        _fileSystem.EnsureDirectory(scratch);
        var revisionPath = Path.Combine(scratch, $"{Guid.NewGuid():N}.plan.json");
        await _planWriter.WriteAsync(updated, revisionPath, cancellationToken);
        return SyncPlanDtoMapper.ToDto(updated, revisionPath);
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

        var results = _preflight.RunDestinationSpaceSchedule(plans, endpointBatches: true);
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
            workspace.EndpointJobRoots,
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

        throw new WizardEngineValidationException(
            "profile-required",
            "Run preparation requires a saved job definition/profile.");
    }

    private static string NewScratchArtifactId() => Guid.NewGuid().ToString("N")[..12];

    private static SyncPlan ApplyApprovals(SyncPlan plan, PlanApprovalRequestDto request)
    {
        var approvals = new Dictionary<string, PlanActionApproval>(StringComparer.Ordinal);
        foreach (var item in request.Actions)
        {
            if (string.IsNullOrWhiteSpace(item.ActionId))
                throw new WizardEngineValidationException("action-id-required", "Action id is required.");
            if (!StrictEnumParser.TryParse<PlanActionApproval>(item.Approval, out var approval))
                throw new WizardEngineValidationException(
                    "unknown-approval",
                    $"Unknown approval '{item.Approval}' for action '{item.ActionId}'.",
                    item.Approval);
            if (!approvals.TryAdd(item.ActionId, approval))
                throw new WizardEngineValidationException(
                    "duplicate-action-approval", $"Action '{item.ActionId}' has more than one approval.");
        }

        var actions = plan.Actions.Select(action => approvals.Remove(action.ActionId, out var approval)
            ? action with { Approval = approval }
            : action).ToArray();
        if (approvals.Count > 0)
            throw new WizardEngineValidationException(
                "unknown-action", $"Action '{approvals.Keys.First()}' is not in the reviewed plan.");

        return plan with { Actions = actions };
    }

}
