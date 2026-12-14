namespace AegisSync.Application;

// Groups performance history by comparable storage, workload and verification settings.
public static class PerformanceHistoryKeyBuilder
{
    public const string DefaultHashAlgorithm = "SHA-256";
    public const string DefaultTransferMode = JobExecutionDispatchProof.EndpointPreconditionedExecutorKind;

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

        var mode = string.IsNullOrWhiteSpace(transferMode) ? DefaultTransferMode : transferMode.Trim();
        return new PerformanceHistoryKey(
            ProfileId: profileId.Trim(),
            FolderPairId: folderPairId.Trim(),
            SyncDirection: plan.SyncMode.ToString(),
            SourceEndpointId: mode == DefaultTransferMode ? plan.SourceEndpointId : null,
            DestinationEndpointId: mode == DefaultTransferMode ? plan.DestinationEndpointId : null,
            SourceRootIdentity: NormalizeRootIdentity(plan.SourceRoot),
            DestinationRootIdentity: NormalizeRootIdentity(plan.DestinationRoot),
            HashAlgorithm: HashAlgorithmFor(plan.Actions),
            TransferMode: mode);
    }

    public static PerformanceHistoryDescription Description(SyncPlan plan) =>
        new(plan.SourceRoot, plan.DestinationRoot);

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
