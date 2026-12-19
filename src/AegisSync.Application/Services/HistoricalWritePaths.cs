namespace AegisSync.Application;

// Copy dispatch translates the full path. A nested mapping can redirect a copy
// even when both jobs use the same roots and mapping revision.
internal static class HistoricalWritePaths
{
    internal static IEnumerable<(SyncAction Action, RelativeFilePath Path, bool CanProve)> ForDifferences(
        SyncPlan plan, EndpointPathNamespaces mappings, WriteScope scope,
        IReadOnlySet<RelativeFilePath> differences, CancellationToken ct)
    {
        if ((plan.EndpointPathRevision ?? "") != (mappings.Revision ?? ""))
            throw new InvalidDataException("The historical endpoint mappings have changed.");

        foreach (var action in plan.Actions)
        {
            ct.ThrowIfCancellationRequested();
            if (!PlanExecutionAdmission.IsApprovedWrite(action)) continue;
            var source = TwoWayOperations.SourceFor(plan, action);
            var receiver = source.Opposite();
            if (scope == WriteScope.LeftReceiverOnly && receiver != EndpointSide.Left ||
                scope == WriteScope.RightReceiverOnly && receiver != EndpointSide.Right)
                continue;

            var path = action.RelativePath;
            // Mirror dispatch maps the root once and sends the original
            // relative path. Only copies translate the full file address.
            var copy = PlanExecutionAdmission.IsApprovedCopy(action);
            if (!copy || mappings.Revision is null)
            {
                if (differences.Contains(path)) yield return (action, path, copy);
                continue;
            }

            // Resolve before filtering. The inventory may only contain the
            // actual receiver name. A redirected write cannot prove a copy.
            var target = Resolve(plan, mappings, receiver, path);
            if (target != path && differences.Contains(target))
                yield return (action, target, false);
            if (differences.Contains(path))
                yield return (action, path, target == path &&
                    (!plan.SyncMode.IsOneWay() || Resolve(plan, mappings, source, path) == path));
        }
    }

    private static RelativeFilePath Resolve(SyncPlan plan, EndpointPathNamespaces mappings,
        EndpointSide side, RelativeFilePath path)
    {
        try
        {
            var endpoint = ManagedEndpointRoles.ForSide(side);
            var root = TwoWayOperations.RootFor(plan, side);
            var mappedRoot = mappings.Resolve(endpoint, root);
            var target = mappings.Resolve(endpoint, TwoWayOperations.TargetPath(root, path));
            if (TwoWayReviewService.PathEquals(target, TwoWayOperations.TargetPath(mappedRoot, path)))
                return path;

            // RelativeFilePath rejects a different volume or traversal outside the tree.
            return RelativeFilePath.Parse(Path.GetRelativePath(mappedRoot, target));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw new InvalidDataException("The historical endpoint path cannot be placed in its tree.", ex);
        }
    }
}
