namespace AegisSync.Application;

public sealed record PlanAdmissionRejection(
    string Code,
    string Message,
    object? Findings = null);

public sealed class PlanExecutionAdmission(IPlanSafetyGuard safetyGuard, EndpointPathNamespaces? endpointPaths = null)
{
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
        IReadOnlyList<SyncPlan> plans)
    {
        if (!plans.Any(DestinationSpaceScheduler.HasSpaceAffectingActions))
            return null;

        return CheckDestinationSpace(scheduler.Schedule(plans));
    }

    internal static PlanAdmissionRejection? CheckDestinationSpace(DestinationSpaceScheduleResult space) =>
        space.IsSafe && !space.RequiresReordering
            ? null
            : new("destination-space", DestinationSpaceScheduler.FormatBlockReason(space), space.Findings);

    public static PlanAdmissionRejection? CheckShape(SyncPlan plan, bool endpointExecution)
    {
        if (endpointExecution && CheckManagedBinding(plan) is { } binding)
            return binding;

        if (plan.SyncMode is not (SyncMode.OneWayLeftToRight or SyncMode.VerifyOnly))
            return Invalid($"Sync mode '{plan.SyncMode}' cannot be executed.");
        if (!Enum.IsDefined(plan.CompareMode))
            return Invalid($"Compare mode '{plan.CompareMode}' cannot be executed.");
        if (!EndpointPathSafety.IsSafeAbsolutePath(plan.LeftRoot) ||
            !EndpointPathSafety.IsSafeAbsolutePath(plan.RightRoot))
            return Invalid("The plan must identify two valid absolute roots.");

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var copyPaths = new HashSet<RelativeFilePath>();
        foreach (var action in plan.Actions)
        {
            if (!EndpointJobLayout.IsSafeSegment(action.ActionId) || !ids.Add(action.ActionId))
                return Invalid($"Action ID '{action.ActionId}' is invalid or duplicated.");
            if (action.RelativePath is null ||
                action.RelativePath.Value.Split('/').Any(segment => !EndpointJobLayout.IsSafeSegment(segment)))
                return Invalid($"Action '{action.ActionId}' has an invalid relative path.");
            if (!Enum.IsDefined(action.Approval) || !Enum.IsDefined(action.Type) || !Enum.IsDefined(action.Reason))
                return Invalid($"Action '{action.ActionId}' has an unsupported approval, type, or reason.");
            if (action.Approval == PlanActionApproval.Ignore)
                continue;
            if (endpointExecution && action.Type == SyncActionType.Verify)
                return Invalid($"Action '{action.ActionId}' requests standalone verification, which this execution mode does not support.");
            if (action.Type is not (SyncActionType.CopyNew or SyncActionType.CopyOverwrite))
                continue;

            if (plan.SyncMode != SyncMode.OneWayLeftToRight)
                return Invalid($"Action '{action.ActionId}' requests a copy in a verify-only plan.");
            if (!copyPaths.Add(action.RelativePath))
                return Invalid($"More than one copy targets '{action.RelativePath.Value}'.");
            if (action.ExpectedSizeBytes is null or < 0 || action.ExpectedLastModifiedUtc is null)
                return Invalid($"Action '{action.ActionId}' is missing a valid source size or timestamp.");
            if (action.Type == SyncActionType.CopyOverwrite &&
                (action.ExpectedDestinationSizeBytes is null or < 0 || action.ExpectedDestinationLastModifiedUtc is null))
                return Invalid($"Action '{action.ActionId}' is missing a valid destination size or timestamp for overwrite.");
        }

        return copyPaths.Count > 0 ? CheckRootOverlap(plan) : null;
    }

    internal static PlanAdmissionRejection? CheckRootOverlap(SyncPlan plan) =>
        new PathAllowlist([plan.LeftRoot]).IsAllowed(plan.RightRoot) ||
        new PathAllowlist([plan.RightRoot]).IsAllowed(plan.LeftRoot)
            ? Invalid("Copy source and destination roots must not overlap.")
            : null;

    internal static PlanAdmissionRejection? CheckManagedBinding(SyncPlan plan) =>
        plan.SchemaVersion == SyncPlan.CurrentSchemaVersion &&
        ManagedEndpointRoles.Matches(plan.LeftEndpointId, plan.RightEndpointId)
            ? null
            : Invalid("The plan must bind FIREBIRD and AEGIS to the reviewed roots. Prepare and review it again.");

    public static PlanAdmissionRejection? CheckGroupPaths(IReadOnlyList<SyncPlan> plans)
    {
        var sourceRoots = plans.Select(plan => PathAllowlist.Normalize(plan.LeftRoot)).ToArray();
        var destinationRoots = plans.Select(plan => PathAllowlist.Normalize(plan.RightRoot)).ToArray();
        var writes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < plans.Count; index++)
        {
            var destinationRoot = destinationRoots[index];
            var otherPairs = Enumerable.Range(0, plans.Count).Where(pair => pair != index).ToArray();
            var overlappingSources = otherPairs.Where(pair => Overlaps(sourceRoots[pair], destinationRoot)).ToArray();
            var sharedDestination = otherPairs.Any(pair => Overlaps(destinationRoots[pair], destinationRoot));
            if (overlappingSources.Length == 0 && !sharedDestination)
                continue;

            foreach (var action in plans[index].Actions.Where(IsApprovedCopy))
            {
                var target = PathAllowlist.Normalize(Path.Combine(plans[index].RightRoot, action.RelativePath.Value));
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

    private static bool IsApprovedCopy(SyncAction action) =>
        action.Approval != PlanActionApproval.Ignore && action.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite;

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
