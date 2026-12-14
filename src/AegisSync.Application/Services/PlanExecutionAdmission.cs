namespace AegisSync.Application;

// Explains why an approved plan cannot advance to execution.
public sealed record PlanAdmissionRejection(
    string Code,
    string Message,
    object? Findings = null);

// Checks plan shape, reviewed revision, safety findings and approved path conflicts before execution.
public sealed class PlanExecutionAdmission(IPlanSafetyGuard safetyGuard, EndpointPathNamespaces? endpointPaths = null)
{
    // Admission binds the chosen actions and any safety override to the exact reviewed revision.
    public PlanAdmissionRejection? CheckReviewed(
        SyncPlan plan,
        string? revision,
        string? approvedSafetyAssessment,
        bool endpointExecution)
    {
        if (CheckShape(plan, endpointExecution) is { } invalid)
            return invalid;

        if (endpointExecution && endpointPaths is not null &&
            !string.Equals(plan.EndpointPathRevision, endpointPaths.Revision, StringComparison.Ordinal))
            return Invalid("Endpoint path mappings changed. Prepare and review the plan again.");

        if (CheckRevision(plan, revision) is { } stale)
            return stale;

        return CheckSafety(plan, approvedSafetyAssessment);
    }

    public PlanAdmissionRejection? CheckExplicitPlan(SyncPlan plan, bool endpointExecution) =>
        CheckShape(plan, endpointExecution) ?? CheckSafety(plan, approvedSafetyAssessment: null);

    public static PlanAdmissionRejection? CheckRevision(SyncPlan plan, string? revision)
    {
        if (string.IsNullOrWhiteSpace(revision))
            return new("plan-review-required", "Prepare and review the plan again before running.");

        return string.Equals(revision, PlanRevision.Compute(plan), StringComparison.Ordinal)
            ? null
            : new("plan-revision-changed", "The plan changed since it was reviewed. Prepare and review it again before running.");
    }

    public static PlanAdmissionRejection? CheckDestinationSpace(
        DestinationSpaceScheduler scheduler,
        IReadOnlyList<SyncPlan> plans,
        bool endpointBatches = false)
    {
        if (!plans.Any(DestinationSpaceScheduler.HasSpaceAffectingActions))
            return null;

        return CheckDestinationSpace(endpointBatches ? scheduler.ScheduleEndpointBatches(plans) : scheduler.Schedule(plans));
    }

    // Check physical parents as well as approved root names. A nested mount or alias can change ownership.
    public static PlanAdmissionRejection? CheckPhysicalWritePaths(
        IFileSystem fileSystem, IReadOnlyList<SyncPlan> plans, DestinationStagingRoots? stagingRoots = null,
        bool endpointExecution = false)
    {
        var writePlans = plans.Where(HasDestinationWrites).ToArray();
        if (writePlans.Length == 0)
            return null;

        var physicalPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sources = plans.Select(plan => Resolve(plan.SourceRoot)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        foreach (var plan in writePlans)
        {
            var endpointStagingRoot = stagingRoots?.GetConfiguredRoot(plan.DestinationEndpointId);
            var destination = Resolve(plan.DestinationRoot);
            if (Overlaps(Resolve(plan.SourceRoot), destination))
                return Invalid("The physical source and destination roots overlap.");
            var mirror = plan.Actions.Any(MirrorActions.IsApproved);
            if (endpointExecution && mirror)
            {
                var rootStaging = DestinationVolumeStagingPaths.ResolveStagingRoot(
                    Path.Combine(plan.DestinationRoot, ".aegissync-mirror"), endpointStagingRoot, fileSystem);
                if (Overlaps(destination, Resolve(rootStaging)))
                    return Invalid($"Mirror holding root '{rootStaging}' must be outside the destination tree.");
            }

            foreach (var action in plan.Actions.Where(IsApprovedWrite))
            {
                var target = Path.Combine(plan.DestinationRoot, action.RelativePath.Value);
                var directory = Path.GetDirectoryName(target)!;
                var physicalDirectory = Resolve(directory);
                var physicalTarget = MirrorActions.IsMirrorAction(action) ? Resolve(target) :
                    Path.Combine(physicalDirectory, Path.GetFileName(target));
                if (!PathAllowlist.Contains(destination, physicalDirectory) || !PathAllowlist.Contains(destination, physicalTarget) ||
                    sources.Any(source => Overlaps(source, physicalTarget)))
                    return Invalid($"Destination '{directory}' does not stay within the approved physical destination tree.");

                if (endpointExecution && action.Type is not (SyncActionType.CreateDirectory or SyncActionType.RemoveEmptyDirectory))
                {
                    var staging = DestinationVolumeStagingPaths.ResolveStagingRoot(target, endpointStagingRoot, fileSystem);
                    var physicalStaging = Resolve(staging);
                    if (sources.Any(source => Overlaps(source, physicalStaging)))
                        return Invalid($"Staging root '{staging}' overlaps an authoritative source.");
                    if (mirror && Overlaps(destination, physicalStaging))
                        return Invalid($"Mirror holding root '{staging}' must be outside the destination tree.");
                }
            }
        }

        return null;

        static bool Overlaps(string left, string right) =>
            PathAllowlist.Contains(left, right) || PathAllowlist.Contains(right, left);

        string Resolve(string path)
        {
            if (!physicalPaths.TryGetValue(path, out var physical))
            {
                physical = PathAllowlist.Normalize(fileSystem.ResolveStorageLocation(path).CanonicalPath);
                physicalPaths.Add(path, physical);
            }
            return physical;
        }
    }

    internal static PlanAdmissionRejection? CheckDestinationSpace(DestinationSpaceScheduleResult space) =>
        space.IsSafe && !space.RequiresReordering
            ? null
            : new("destination-space", DestinationSpaceScheduler.FormatBlockReason(space), space.Findings);

    public static PlanAdmissionRejection? CheckShape(SyncPlan plan, bool endpointExecution)
    {
        if (endpointExecution && CheckManagedBinding(plan) is { } binding)
            return binding;

        if (!plan.SyncMode.IsOneWay() && plan.SyncMode != SyncMode.VerifyOnly)
            return Invalid($"Sync mode '{plan.SyncMode}' cannot be executed.");
        if (!Enum.IsDefined(plan.CompareMode))
            return Invalid($"Compare mode '{plan.CompareMode}' cannot be executed.");
        if (!EndpointPathSafety.IsSafeAbsolutePath(plan.LeftRoot) ||
            !EndpointPathSafety.IsSafeAbsolutePath(plan.RightRoot))
            return Invalid("The plan must identify two valid absolute roots.");

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var writePaths = new HashSet<RelativeFilePath>();
        foreach (var action in plan.Actions)
        {
            if (!EndpointJobLayout.IsSafeSegment(action.ActionId) || !ids.Add(action.ActionId))
                return Invalid($"Action ID '{action.ActionId}' is invalid or duplicated.");
            if (action.RelativePath is null ||
                action.RelativePath.Value.Split('/').Any(segment => !EndpointJobLayout.IsSafeSegment(segment)))
                return Invalid($"Action '{action.ActionId}' has an invalid relative path.");
            if (action.Approval is not (PlanActionApproval.Process or PlanActionApproval.Ignore) ||
                !Enum.IsDefined(action.Type) || !Enum.IsDefined(action.Reason))
                return Invalid($"Action '{action.ActionId}' has an unsupported approval, type, or reason.");
            if (action.Approval == PlanActionApproval.Ignore)
                continue;
            if (endpointExecution && action.Type == SyncActionType.Verify)
                return Invalid($"Action '{action.ActionId}' requests standalone verification, which this execution mode does not support.");
            if (!IsApprovedWrite(action))
                continue;

            if (!plan.SyncMode.IsOneWay())
                return Invalid($"Action '{action.ActionId}' requests a destination write in a verify-only plan.");
            if (!writePaths.Add(action.RelativePath))
                return Invalid($"More than one action targets '{action.RelativePath.Value}'.");
            if (MirrorActions.IsMirrorAction(action))
            {
                if (!endpointExecution || string.IsNullOrWhiteSpace(plan.JobDefinitionId) || plan.CompareMode != CompareMode.Checksum)
                    return Invalid("Mirror actions require a reviewed, saved one-way endpoint job.");
                if (action.Type == SyncActionType.Delete &&
                    (action.Reason != plan.SourceSide.MissingReason() || action.ExpectedDestinationSizeBytes is null or < 0 ||
                     action.ExpectedDestinationLastModifiedUtc is null ||
                     !MirrorActions.IsSha256(action.ExpectedDestinationChecksum, action.ExpectedDestinationChecksumAlgorithm)))
                    return Invalid($"Removal of '{action.RelativePath}' is missing verified destination evidence.");
                continue;
            }
            if (action.ExpectedSizeBytes is null or < 0 || action.ExpectedLastModifiedUtc is null)
                return Invalid($"Action '{action.ActionId}' is missing a valid source size or timestamp.");
            if (action.Type == SyncActionType.CopyOverwrite &&
                (action.ExpectedDestinationSizeBytes is null or < 0 || action.ExpectedDestinationLastModifiedUtc is null))
                return Invalid($"Action '{action.ActionId}' is missing a valid destination size or timestamp for overwrite.");
        }

        return writePaths.Count > 0 ? CheckRootOverlap(plan) : null;
    }

    internal static PlanAdmissionRejection? CheckRootOverlap(SyncPlan plan) =>
        new PathAllowlist([plan.LeftRoot]).IsAllowed(plan.RightRoot) ||
        new PathAllowlist([plan.RightRoot]).IsAllowed(plan.LeftRoot)
            ? Invalid("Source and destination roots must not overlap.")
            : null;

    internal static PlanAdmissionRejection? CheckManagedBinding(SyncPlan plan) =>
        plan.SchemaVersion == SyncPlan.CurrentSchemaVersion &&
        ManagedEndpointRoles.Matches(plan.LeftEndpointId, plan.RightEndpointId)
            ? null
            : Invalid("The plan must bind FIREBIRD and AEGIS to the reviewed roots. Prepare and review it again.");

    public static PlanAdmissionRejection? CheckGroupPaths(IReadOnlyList<SyncPlan> plans)
    {
        var sourceRoots = plans.Select(plan => PathAllowlist.Normalize(plan.SourceRoot)).ToArray();
        var destinationRoots = plans.Select(plan => PathAllowlist.Normalize(plan.DestinationRoot)).ToArray();
        var writes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < plans.Count; index++)
        {
            var destinationRoot = destinationRoots[index];
            var otherPairs = Enumerable.Range(0, plans.Count).Where(pair => pair != index).ToArray();
            var overlappingSources = otherPairs.Where(pair => Overlaps(sourceRoots[pair], destinationRoot)).ToArray();
            var sharedDestination = otherPairs.Any(pair => Overlaps(destinationRoots[pair], destinationRoot));
            if (plans[index].Actions.Any(MirrorActions.IsApproved) && (overlappingSources.Length > 0 || sharedDestination))
                return new("group-path-conflict", $"Folder pair {index + 1} needs an exclusive destination tree for mirror changes.");
            if (overlappingSources.Length == 0 && !sharedDestination)
                continue;

            foreach (var action in plans[index].Actions.Where(IsApprovedWrite))
            {
                var target = PathAllowlist.Normalize(Path.Combine(plans[index].DestinationRoot, action.RelativePath.Value));
                foreach (var source in overlappingSources)
                {
                    if (Overlaps(sourceRoots[source], target))
                        return new("group-path-conflict",
                            $"Folder pair {index + 1} would write '{target}', which overlaps folder pair {source + 1}'s source.");
                }

                if (sharedDestination && !writes.TryAdd(target, index) && writes[target] != index)
                    return ConflictingWrites(target, index, writes[target]);
            }
        }

        // A file target can also collide with a directory needed by a different pair's target.
        foreach (var (target, pair) in writes)
        {
            for (var parent = Path.GetDirectoryName(target); parent is not null; parent = Path.GetDirectoryName(parent))
            {
                if (writes.TryGetValue(parent, out var owner) && owner != pair)
                    return ConflictingWrites(parent, pair, owner);
            }
        }

        return null;

        static bool Overlaps(string left, string right) =>
            PathAllowlist.Contains(left, right) || PathAllowlist.Contains(right, left);

        static PlanAdmissionRejection ConflictingWrites(string path, int pair, int other) =>
            new("group-path-conflict", $"Folder pairs {pair + 1} and {other + 1} have conflicting writes at '{path}'.");
    }

    internal static bool HasDestinationWrites(SyncPlan plan) => plan.Actions.Any(IsApprovedWrite);

    private static bool IsApprovedWrite(SyncAction action) =>
        action.Approval == PlanActionApproval.Process &&
        (action.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite || MirrorActions.IsMirrorAction(action));

    private PlanAdmissionRejection? CheckSafety(SyncPlan plan, string? approvedSafetyAssessment)
    {
        var assessment = safetyGuard.Assess(plan);
        if (approvedSafetyAssessment is not null)
        {
            if (!assessment.IsBlocked ||
                !string.Equals(approvedSafetyAssessment, PlanRevision.ComputeSafetyAssessment(assessment), StringComparison.Ordinal))
                return new("safety-assessment-changed", "The plan safety findings changed. Review the current findings before running.", assessment.Findings);
            return null;
        }

        return assessment.IsBlocked
            ? new("suspicious-plan",
                "Plan blocked by suspicious-batch guard: " +
                string.Join(", ", assessment.Findings.Select(finding => $"{finding.Code}: {finding.Message}")),
                assessment.Findings)
            : null;
    }

    private static PlanAdmissionRejection Invalid(string message) => new("invalid-plan", message);
}
