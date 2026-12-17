namespace AegisSync.Application;

// Keeps the classification of destination mutations consistent across admission, dispatch and recovery.
internal static class MirrorActions
{
    public static bool IsMirrorAction(SyncAction action) =>
        action.Type is SyncActionType.Delete or SyncActionType.CreateDirectory or SyncActionType.RemoveEmptyDirectory;

    public static bool IsApproved(SyncAction action) =>
        action.Approval == PlanActionApproval.Process && IsMirrorAction(action);

    public static bool IsRemoval(SyncAction action) =>
        action.Type is SyncActionType.Delete or SyncActionType.RemoveEmptyDirectory;

    public static bool IsSha256(string? hash, string? algorithm) =>
        hash is { Length: 64 } && hash.All(Uri.IsHexDigit) &&
        string.Equals(algorithm, "SHA-256", StringComparison.OrdinalIgnoreCase);

    public static bool HasDestinationEvidence(SyncPlan plan, SyncAction action) =>
        action.ExpectedDestinationSizeBytes is >= 0 && action.ExpectedDestinationLastModifiedUtc is not null &&
        (IsSha256(action.ExpectedDestinationChecksum, action.ExpectedDestinationChecksumAlgorithm) ||
         (action.Type == SyncActionType.Delete && plan.MetadataOnlyRemovals ||
          action.Type == SyncActionType.CopyOverwrite &&
          (plan.CompareMode == CompareMode.Fast || action.ExpectedSizeBytes != action.ExpectedDestinationSizeBytes)) &&
         action.ExpectedDestinationChecksum is null && action.ExpectedDestinationChecksumAlgorithm is null);

    // A Deep scan digest belongs to the comparison. A new removal proves disposition through its holding path.
    public static bool MatchesRemovalResult(SyncPlan plan, SyncAction action, string? actualChecksum, string? holdingPath) =>
        plan.MetadataOnlyRemovals
            ? actualChecksum is null && !string.IsNullOrWhiteSpace(holdingPath)
            : IsSha256(action.ExpectedDestinationChecksum, action.ExpectedDestinationChecksumAlgorithm) &&
              string.Equals(action.ExpectedDestinationChecksum, actualChecksum, StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyDictionary<string, string> EventDetails(
        SyncPlan plan, string? checksum = null, string? holdingPath = null, bool retainedParent = false,
        EndpointSide? sourceSide = null)
    {
        var details = new Dictionary<string, string>
        {
            ["mirrorAction"] = "true",
            ["sourceEndpointId"] = sourceSide is null ? plan.SourceEndpointId : ManagedEndpointRoles.ForSide(sourceSide.Value).Value,
            ["destinationEndpointId"] = sourceSide is null ? plan.DestinationEndpointId : ManagedEndpointRoles.ForSide(sourceSide.Value.Opposite()).Value
        };
        if (checksum is not null)
            details["actualHash"] = checksum;
        if (holdingPath is not null)
            details["mirrorHoldingPath"] = holdingPath;
        if (retainedParent)
            details["mirrorRetainedParent"] = "true";
        return details;
    }
}
