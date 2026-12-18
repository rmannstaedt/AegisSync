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
    private readonly TwoWayReviewService? _twoWayReview;
    private readonly IReviewInventoryStore? _reviewInventories;
    private readonly IReviewArtifacts? _artifacts;

    public WizardEngineService(
        IManifestReader manifestReader,
        ISyncPlanWriter planWriter,
        IProfileRepository profileRepo,
        ISyncPlanReader planReader,
        PreflightService preflight,
        IFileSystem fileSystem,
        IClock clock,
        EndpointPathNamespaces? endpointPaths = null,
        TwoWayReviewService? twoWayReview = null,
        IReviewInventoryStore? reviewInventories = null,
        IReviewArtifacts? artifacts = null)
    {
        _manifestReader = manifestReader;
        _planWriter = planWriter;
        _profileRepo = profileRepo;
        _planReader = planReader;
        _preflight = preflight;
        _fileSystem = fileSystem;
        _clock = clock;
        _endpointPaths = endpointPaths ?? EndpointPathNamespaces.Shared;
        _twoWayReview = twoWayReview;
        _reviewInventories = reviewInventories;
        _artifacts = artifacts;
    }

    public async Task<PlanResultDto> PlanAsync(
        PlanRequestDto request,
        WizardWorkspaceOptions workspace,
        CancellationToken cancellationToken = default,
        IProgress<string>? stageProgress = null,
        string? jobDefinitionId = null,
        bool requireTrackedSource = false)
    {
        stageProgress?.Report("Reading manifests...");
        var leftDoc = await _manifestReader.ReadAsync(request.LeftManifestPath, cancellationToken);
        var rightDoc = await _manifestReader.ReadAsync(request.RightManifestPath, cancellationToken);

        if (!StrictEnumParser.TryParse<SyncMode>(request.SyncMode, out var syncMode))
            throw new WizardEngineValidationException(
                "unknown-sync-mode",
                $"Unknown sync mode '{request.SyncMode}'.",
                request.SyncMode);
        if (!syncMode.IsOneWay())
            throw new WizardEngineValidationException(
                "sync-mode-not-implemented",
                $"Sync mode '{syncMode}' is not implemented.",
                syncMode.ToString());
        if (requireTrackedSource &&
            (syncMode.SourceSide() == EndpointSide.Left ? leftDoc : rightDoc).Header.ObservedRoot?.Present != true)
            throw new WizardEngineValidationException("source-root-unavailable", "The source folder changed during preparation.");
        if (!StrictEnumParser.TryParse<CompareMode>(request.CompareMode, out var compareMode))
            throw new WizardEngineValidationException(
                "unknown-compare-mode",
                $"Unknown compare mode '{request.CompareMode}'.",
                request.CompareMode);

        if (!StrictEnumParser.TryParse<DeletePolicy>(request.DeletePolicy, out var deletePolicy))
            throw new WizardEngineValidationException("unknown-delete-policy", $"Unknown removal policy '{request.DeletePolicy}'.", request.DeletePolicy);
        if (!string.IsNullOrWhiteSpace(jobDefinitionId))
            deletePolicy = DeletePolicies.ForSavedPair(syncMode);
        var mirror = deletePolicy == DeletePolicy.Delete;
        if (mirror && (!syncMode.IsOneWay() || string.IsNullOrWhiteSpace(jobDefinitionId)))
            throw new WizardEngineValidationException("mirror-job-required", "Mirror requires a saved one-way job definition.");

        stageProgress?.Report("Comparing manifests and building plan...");
        var plan = (mirror
            ? new OneWayMirrorPlanner(_clock).Generate(leftDoc, rightDoc, syncMode, compareMode)
            : new OneWayPlanGenerator(_clock).Generate(
                ManifestComparison.Compare(leftDoc, rightDoc, compareMode), syncMode,
                leftDoc.Header.RootPath, rightDoc.Header.RootPath)) with
        {
            EndpointPathRevision = _endpointPaths.Revision,
            JobDefinitionId = jobDefinitionId,
            ReviewedFolderPairId = jobDefinitionId is null ? null : leftDoc.Header.FolderPairId,
            ReviewedDeletePolicy = deletePolicy
        };

        return await WriteReviewAsync(plan, workspace, cancellationToken);
    }

    public async Task<PlanResultDto> PlanTwoWayAsync(FolderPair pair, string? definitionId,
        string leftManifest, string rightManifest, PlanApprovalRequestDto? previous,
        WizardWorkspaceOptions workspace, CancellationToken ct,
        DirectionalReviewDefaults? defaults = null, IReadOnlyList<TwoWayChoiceDto>? directions = null,
        DateTimeOffset? selectionStartedAt = null)
    {
        var left = await _manifestReader.ReadAsync(leftManifest, ct);
        var right = await _manifestReader.ReadAsync(rightManifest, ct);
        SyncPlan? earlier = null;
        if (previous is not null)
        {
            try { earlier = await _planReader.ReadAsync(previous.PlanPath, ct); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
            if (earlier is not null && PlanExecutionAdmission.CheckRevision(earlier, previous.PlanRevision) is not null)
                earlier = null;
        }
        return await PlanTwoWayFromInventoriesAsync(pair, definitionId, left, right, earlier, workspace, ct,
            defaults, directions, selectionStartedAt);
    }

    private async Task<PlanResultDto> PlanTwoWayFromInventoriesAsync(FolderPair pair, string? definitionId,
        ManifestDocument left, ManifestDocument right, SyncPlan? earlier, WizardWorkspaceOptions workspace, CancellationToken ct,
        DirectionalReviewDefaults? defaults, IReadOnlyList<TwoWayChoiceDto>? directions, DateTimeOffset? selectionStartedAt)
    {
        var service = _twoWayReview ?? throw new InvalidOperationException("Two-way Review is unavailable.");
        var plan = await service.PrepareAsync(pair, definitionId, left, right, earlier, ct, defaults, directions, selectionStartedAt);
        return await WriteReviewAsync(plan, workspace, ct);
    }

    public async Task<PlanResultDto> SavePlanApprovalsAsync(
        PlanApprovalRequestDto request,
        WizardWorkspaceOptions workspace,
        CancellationToken cancellationToken = default)
    {
        var plan = await ReadReviewedPlanAsync(request, cancellationToken);
        if (plan.SyncMode == SyncMode.TwoWay)
            return await ReviseTwoWayReviewAsync(plan, request, workspace, cancellationToken);
        if (request.TwoWayChoices is { Count: > 0 })
            throw new WizardEngineValidationException("invalid-two-way-choice", "Direction choices apply to two-way folder pairs.");

        var updated = ApplyApprovals(plan, request);
        if (updated.Actions.SequenceEqual(plan.Actions))
            return SyncPlanDtoMapper.ToDto(plan, request.PlanPath);

        var result = await WriteReviewAsync(updated, workspace, cancellationToken);
        if (plan.SyncMode.IsOneWay() && _reviewInventories is not null && workspace.ReviewTaskId is not null &&
            await _reviewInventories.ReadAsync(request.PlanPath, request.PlanRevision!, cancellationToken) is { } inventory)
            await _reviewInventories.SaveAsync(result.PlanPath, result.PlanRevision!, inventory, cancellationToken);
        return result;
    }

    // Direction edits have no endpoint worker. They can only use the inventories behind this plan revision.
    internal async Task<PlanResultDto> SaveDirectionChoicesAsync(PlanApprovalRequestDto request,
        WizardWorkspaceOptions workspace, CancellationToken ct)
    {
        var plan = await ReadReviewedPlanAsync(request, ct);
        if (plan.SyncMode == SyncMode.TwoWay)
            return await ReviseTwoWayReviewAsync(plan, request, workspace, ct);

        if (!plan.SyncMode.IsOneWay() || request.Actions.Count != 0 ||
            plan.ReviewedDeletePolicy != DeletePolicy.Delete || _reviewInventories is null ||
            await _reviewInventories.ReadAsync(request.PlanPath, request.PlanRevision!, ct) is not { } evidence ||
            evidence.Pair.CompareMode != plan.CompareMode || evidence.Pair.SyncMode != plan.SyncMode ||
            evidence.Pair.Id != plan.ReviewedFolderPairId ||
            !TwoWayReviewService.PathEquals(evidence.Pair.LeftPath, plan.LeftRoot) ||
            !TwoWayReviewService.PathEquals(evidence.Pair.RightPath, plan.RightRoot))
            throw new WizardEngineValidationException("review-inventory-unavailable",
                "The saved comparison is unavailable. Select Refresh in Review before changing directions.");

        var left = await _manifestReader.ReadAsync(evidence.LeftManifest, ct);
        var right = await _manifestReader.ReadAsync(evidence.RightManifest, ct);
        return await PlanTwoWayFromInventoriesAsync(evidence.Pair, plan.JobDefinitionId, left, right, earlier: null,
            workspace, ct, new(plan.SyncMode, DeletePolicy.Delete), request.TwoWayChoices, evidence.SelectionStartedAt);
    }

    private async Task<SyncPlan> ReadReviewedPlanAsync(PlanApprovalRequestDto request, CancellationToken ct)
    {
        var plan = await _planReader.ReadAsync(request.PlanPath, ct);
        if (PlanExecutionAdmission.CheckRevision(plan, request.PlanRevision) is { } rejection)
            throw new WizardEngineValidationException(rejection.Code, rejection.Message);
        return plan;
    }

    private async Task<PlanResultDto> ReviseTwoWayReviewAsync(SyncPlan plan, PlanApprovalRequestDto request,
        WizardWorkspaceOptions workspace, CancellationToken ct)
    {
        if (request.Actions.Count != 0)
            throw new WizardEngineValidationException("two-way-choices-required", "Change a two-way action through its Review direction choice.");
        var service = _twoWayReview ?? throw new InvalidOperationException("Two-way Review is unavailable.");
        var revised = await service.ReviseAsync(plan, request.TwoWayChoices ?? [], ct);
        return PlanRevision.Compute(revised) == request.PlanRevision
            ? SyncPlanDtoMapper.ToDto(plan, request.PlanPath)
            : await WriteReviewAsync(revised, workspace, ct);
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
            if (plan.SyncMode == SyncMode.TwoWay && plan.Actions.Any(action => action.TwoWayReview?.NeedsResolution == true))
                return new PreflightResultDto([new("Error", "PREFLIGHT_TWO_WAY_CONFLICT", "Resolve every two-way conflict before running.", null)]);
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

    private async Task<PlanResultDto> WriteReviewAsync(SyncPlan plan, WizardWorkspaceOptions workspace, CancellationToken ct)
    {
        var scratch = workspace.ResolveScratchFolder();
        _fileSystem.EnsureDirectory(scratch);
        var ts = _clock.UtcNow.ToString("yyyyMMddTHHmmssfff");
        var planPath = Path.Combine(scratch, $"{ts}-{plan.RunIdCandidate}-{NewScratchArtifactId()}.plan.json");
        await _planWriter.WriteAsync(plan, planPath, ct);
        _artifacts?.Register(planPath, workspace.ReviewTaskId);
        return SyncPlanDtoMapper.ToDto(plan, planPath);
    }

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
