namespace AegisSync.Application;

// Groups performance history by comparable storage, workload and verification settings.
public static class PerformanceHistoryKeyBuilder
{
    public const string DefaultHashAlgorithm = "SHA-256";
    public const string DefaultTransferMode = JobExecutionDispatchProof.EndpointPreconditionedExecutorKind;
    internal const string MixedDirection = "TwoWayMixed";

    public static PerformanceHistoryKey? TryBuild(
        SyncPlan plan,
        string? profileId,
        string? folderPairId,
        string? transferMode = null)
    {
        profileId = plan.JobDefinitionId ?? profileId;
        if (string.IsNullOrWhiteSpace(profileId) ||
            string.IsNullOrWhiteSpace(folderPairId))
        {
            return null;
        }

        var (direction, source) = RouteFor(plan);
        if (direction is null)
            return null;

        var mode = string.IsNullOrWhiteSpace(transferMode) ? DefaultTransferMode : transferMode.Trim();
        var receiver = source?.Opposite();
        return new PerformanceHistoryKey(
            ProfileId: profileId.Trim(),
            FolderPairId: folderPairId.Trim(),
            SyncDirection: direction,
            SourceEndpointId: mode == DefaultTransferMode && source is { } from ? EndpointFor(plan, from) : null,
            DestinationEndpointId: mode == DefaultTransferMode && receiver is { } to ? EndpointFor(plan, to) : null,
            SourceRootIdentity: NormalizeRootIdentity(TwoWayOperations.RootFor(plan, source ?? EndpointSide.Left)),
            DestinationRootIdentity: NormalizeRootIdentity(TwoWayOperations.RootFor(plan, receiver ?? EndpointSide.Right)),
            HashAlgorithm: HashAlgorithmFor(plan.Actions.Where(PlanExecutionAdmission.IsApprovedCopy)),
            TransferMode: mode);
    }

    public static PerformanceHistoryDescription Description(SyncPlan plan) =>
        RouteFor(plan).Source is { } source
            ? new(TwoWayOperations.RootFor(plan, source), TwoWayOperations.RootFor(plan, source.Opposite()))
            : new();

    private static (string? Direction, EndpointSide? Source) RouteFor(SyncPlan plan)
    {
        if (plan.SyncMode != SyncMode.TwoWay)
            return (plan.SyncMode.ToString(), plan.SourceSide);

        EndpointSide? source = null;
        foreach (var action in plan.Actions.Where(PlanExecutionAdmission.IsApprovedCopy))
        {
            if (action.TwoWayReview?.SourceSide is not (EndpointSide.Left or EndpointSide.Right))
                return (null, null);
            var side = TwoWayOperations.SourceFor(plan, action);
            if (source is not null && source != side)
                return (MixedDirection, null);
            source = side;
        }

        return source switch
        {
            EndpointSide.Left => ("TwoWayLeftToRight", source),
            EndpointSide.Right => ("TwoWayRightToLeft", source),
            _ => (null, null)
        };
    }

    private static string EndpointFor(SyncPlan plan, EndpointSide side) =>
        side == EndpointSide.Left ? plan.LeftEndpointId : plan.RightEndpointId;

    private static string NormalizeRootIdentity(string root) =>
        string.IsNullOrWhiteSpace(root)
            ? "(unknown)"
            : root.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string HashAlgorithmFor(IEnumerable<SyncAction> actions)
    {
        foreach (var algorithm in actions
                     .Select(a => a.ExpectedChecksumAlgorithm)
                     .Where(a => !string.IsNullOrWhiteSpace(a))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            return algorithm!.Trim();
        }

        return DefaultHashAlgorithm;
    }
}
