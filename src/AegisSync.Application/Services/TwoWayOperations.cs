namespace AegisSync.Application;

// Names repeatable signed buckets inside one run and maps them to their owning endpoint.
public static class TwoWayOperations
{
    public static EndpointSide SourceFor(SyncPlan plan, SyncAction action) =>
        plan.SyncMode == SyncMode.TwoWay
            ? action.TwoWayReview?.SourceSide ?? throw new InvalidDataException("A two-way write has no approved direction.")
            : plan.SourceSide;

    public static string RootFor(SyncPlan plan, EndpointSide side) => side == EndpointSide.Left ? plan.LeftRoot : plan.RightRoot;

    public static string TargetPath(string root, RelativeFilePath relative) =>
        relative == RelativeFilePath.ConfiguredRoot ? Path.GetFullPath(root) : Path.GetFullPath(Path.Combine(root, relative.Value));

    public static EndpointOperationId Copy(string runId, EndpointSide source, bool onSource) =>
        EndpointOperationId.Parse($"{runId}-tw-{Side(source)}-copy-{Role(onSource)}");

    public static EndpointOperationId DirectoryOrRemoval(string runId, EndpointSide source, bool create, bool onSource) =>
        EndpointOperationId.Parse($"{runId}-tw-{Side(source)}-{(create ? "create" : "remove")}-{Role(onSource)}");

    public static EndpointOperationId Scan(string runId, EndpointSide side, bool settling) =>
        EndpointOperationId.Parse($"{runId}-tw-{Side(side)}-{(settling ? "settle" : "probe")}");

    public static IReadOnlyList<JobEndpointOperation> Routes(SyncPlan plan)
    {
        var routes = new List<JobEndpointOperation>();
        foreach (var side in new[] { EndpointSide.Left, EndpointSide.Right })
        {
            var endpoint = ManagedEndpointRoles.ForSide(side);
            var receiver = ManagedEndpointRoles.ForSide(side.Opposite());
            routes.Add(new(PreparationRootOperation.For(Scan(plan.RunIdCandidate, side, settling: false), 0).Value, endpoint.Value));
            routes.Add(new(PreparationRootOperation.For(Scan(plan.RunIdCandidate, side, settling: true), 0).Value, endpoint.Value));
            var actions = plan.Actions.Where(action => PlanExecutionAdmission.IsApprovedWrite(action) &&
                action.TwoWayReview?.SourceSide == side).ToArray();
            if (actions.Any(action => action.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite))
            {
                routes.Add(new(Copy(plan.RunIdCandidate, side, onSource: true).Value, endpoint.Value));
                routes.Add(new(Copy(plan.RunIdCandidate, side, onSource: false).Value, receiver.Value));
            }
            foreach (var create in new[] { true, false })
            {
                if (!actions.Any(action => create ? action.Type == SyncActionType.CreateDirectory : MirrorActions.IsRemoval(action)))
                    continue;
                routes.Add(new(DirectoryOrRemoval(plan.RunIdCandidate, side, create, onSource: true).Value, endpoint.Value));
                routes.Add(new(DirectoryOrRemoval(plan.RunIdCandidate, side, create, onSource: false).Value, receiver.Value));
            }
        }
        return routes;
    }

    private static string Side(EndpointSide side) => side.ToString().ToLowerInvariant();
    private static string Role(bool onSource) => onSource ? "source" : "destination";
}

// Names the endpoint-owned request for a single root of a preparation job.
public static class PreparationRootOperation
{
    internal const string ReviewPreparationPrefix = "prep-";

    public static EndpointOperationId For(EndpointOperationId request, int rootIndex) =>
        EndpointOperationId.Parse($"{request.Value}-{rootIndex + 1:D4}");
}
