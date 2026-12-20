namespace AegisSync.Application;

// A receiver's endpoint address need not be its Orchestrator reservation.
internal static class HistoricalReceiverScope
{
    internal static WriteScope Resolve(ReviewHistoryGap gap, SyncPlan plan, TwoWayPairBinding binding,
        EndpointPathNamespaces namespaces, string revision, CancellationToken ct)
    {
        var job = gap.Metadata;
        if (!plan.Actions.Any(PlanExecutionAdmission.IsApprovedWrite))
            return WriteScope.Unrelated;
        if ((!plan.SyncMode.IsOneWay() && plan.SyncMode != SyncMode.TwoWay) ||
            !ManagedEndpointRoles.Matches(plan.LeftEndpointId, plan.RightEndpointId) ||
            job is not { Owner: JobOwner.Orchestrator,
                ExecutionDispatchProof: { PathReservation: { } paths } proof } ||
            job.JobDefinitionId != plan.JobDefinitionId || job.FolderPairId != plan.ReviewedFolderPairId ||
            job.RunId != plan.RunIdCandidate || proof.PlanRevision != revision || proof.SourceSide != plan.SourceSide ||
            plan.EndpointPathRevision != namespaces.Revision || binding.EndpointPathRevision != (namespaces.Revision ?? ""))
            return WriteScope.Unknown;

        // A two-way approval can write both trees. Excluding one receiver
        // does not establish anything about the actions aimed at the other.
        var left = false;
        var right = false;
        foreach (var action in plan.Actions)
        {
            ct.ThrowIfCancellationRequested();
            if (!PlanExecutionAdmission.IsApprovedWrite(action)) continue;
            if (plan.SyncMode == SyncMode.TwoWay && action.TwoWayReview?.SourceSide is not (EndpointSide.Left or EndpointSide.Right))
                return WriteScope.Unknown;
            if (TwoWayOperations.SourceFor(plan, action) == EndpointSide.Left) right = true;
            else left = true;
        }

        var leftScope = left ? ResolveSide(EndpointSide.Left, gap.ComparableLeft) : WriteScope.Unrelated;
        var rightScope = right ? ResolveSide(EndpointSide.Right, gap.ComparableRight) : WriteScope.Unrelated;
        return (leftScope, rightScope) switch
        {
            (WriteScope.Unknown, _) or (_, WriteScope.Unknown) => WriteScope.Unknown,
            (WriteScope.Unrelated, WriteScope.Unrelated) => WriteScope.Unrelated,
            (WriteScope.Unrelated, _) => WriteScope.RightReceiverOnly,
            (_, WriteScope.Unrelated) => WriteScope.LeftReceiverOnly,
            _ => WriteScope.ConfirmedPaths
        };

        WriteScope ResolveSide(EndpointSide side, bool comparable) =>
            comparable ? CheckReceiver(plan, binding, namespaces, side,
                side == proof.SourceSide ? paths.SourceRoot : paths.DestinationRoot) : WriteScope.Unknown;
    }

    private static WriteScope CheckReceiver(SyncPlan plan, TwoWayPairBinding binding, EndpointPathNamespaces namespaces,
        EndpointSide side, string reservation)
    {
        var receiver = ManagedEndpointRoles.ForSide(side);
        var root = TwoWayOperations.RootFor(plan, side);
        var current = side == EndpointSide.Left ? binding.LeftPath : binding.RightPath;
        var other = side == EndpointSide.Left ? binding.RightPath : binding.LeftPath;
        var physical = side == EndpointSide.Left ? binding.LeftPhysicalPath : binding.RightPhysicalPath;
        var opposite = side == EndpointSide.Left ? binding.RightPhysicalPath : binding.LeftPhysicalPath;
        try
        {
            var target = namespaces.Resolve(receiver, root);
            var reviewed = namespaces.Resolve(receiver, current);
            var peer = namespaces.Resolve(ManagedEndpointRoles.ForSide(side.Opposite()), other);
            var approved = Compare(target, reviewed, peer);
            if (approved == WriteScope.Unknown)
                return WriteScope.Unknown;

            // An unbound reservation can name a different sibling on the same
            // volume. Both origins and the relative offset must agree.
            var reserved = Compare(reservation, physical, opposite);
            if (approved != reserved ||
                !string.Equals(Path.GetRelativePath(reviewed, target), Path.GetRelativePath(physical, reservation),
                    StringComparison.OrdinalIgnoreCase))
                return WriteScope.Unknown;

            // An Orchestrator reservation alone cannot prove physical separation
            // across namespaces. HistoricalWritePaths checks individual mappings.
            return namespaces.Revision is not null && approved != WriteScope.ConfirmedPaths
                ? WriteScope.Unknown : approved;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or NotSupportedException)
        {
            return WriteScope.Unknown;
        }
    }

    private static WriteScope Compare(string destination, string current, string opposite)
    {
        if (!EndpointPathSafety.IsSafeAbsolutePath(destination) || !EndpointPathSafety.IsSafeAbsolutePath(current) ||
            !EndpointPathSafety.IsSafeAbsolutePath(opposite))
            return WriteScope.Unknown;

        var target = PathAllowlist.Normalize(destination);
        var reviewed = PathAllowlist.Normalize(current);
        if (Overlaps(PathAllowlist.Normalize(opposite))) return WriteScope.Unknown;
        if (TwoWayReviewService.PathEquals(target, reviewed)) return WriteScope.ConfirmedPaths;

        // A parent and its child use different names for the same file.
        return Overlaps(reviewed) ? WriteScope.Unknown : WriteScope.Unrelated;

        bool Overlaps(string root) => PathAllowlist.Contains(target, root) || PathAllowlist.Contains(root, target);
    }
}
