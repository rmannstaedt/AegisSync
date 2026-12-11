namespace AegisSync.Presentation;

internal static class PlanReviewSafetyWarningProjector
{
    public static string? Project(
        IReadOnlyList<SyncPlanReviewSource> sources,
        IPlanSafetyGuard safetyGuard)
    {
        var warnings = sources
            .Select(source => new
            {
                source.FolderPairDisplayName,
                Warning = Project(source.Plan, safetyGuard)
            })
            .Where(item => !string.IsNullOrWhiteSpace(item.Warning))
            .Select(item => sources.Count == 1
                ? item.Warning!
                : $"{item.FolderPairDisplayName}: {item.Warning}")
            .ToArray();

        return warnings.Length == 0 ? null : string.Join(Environment.NewLine, warnings);
    }

    private static string? Project(PlanResultDto plan, IPlanSafetyGuard safetyGuard)
    {
        SyncPlan syncPlan;
        try
        {
            syncPlan = new SyncPlan
            {
                RunIdCandidate = Path.GetFileNameWithoutExtension(plan.PlanPath),
                LeftRoot = plan.LeftRoot,
                RightRoot = plan.RightRoot,
                SyncMode = ParseOrDefault(plan.SyncMode, SyncMode.OneWayLeftToRight),
                CompareMode = ParseOrDefault(plan.CompareMode, CompareMode.Checksum),
                GeneratedAt = DateTimeOffset.UtcNow,
                Actions = plan.Actions.Select(ToSyncAction).ToArray()
            };
        }
        catch
        {
            return null;
        }

        var assessment = safetyGuard.Assess(syncPlan);
        if (!assessment.IsBlocked)
            return null;

        return "Safety review: " +
            string.Join("; ", assessment.Findings.Select(f => $"{f.Code}: {f.Message}"));
    }

    private static SyncAction ToSyncAction(PlanActionDto action) => new()
    {
        ActionId = action.ActionId,
        RelativePath = RelativeFilePath.Parse(action.RelativePath),
        Type = ParseOrDefault(action.Type, SyncActionType.Report),
        Reason = ParseOrDefault(action.Reason, ActionReason.SizeDiffers),
        ExpectedSizeBytes = action.ExpectedSizeBytes,
        ExpectedLastModifiedUtc = action.ExpectedLastModifiedUtc,
        ExpectedChecksum = action.ExpectedChecksum,
        ExpectedChecksumAlgorithm = action.ExpectedChecksumAlgorithm,
        ExpectedDestinationSizeBytes = action.ExpectedDestinationSizeBytes,
        ExpectedDestinationLastModifiedUtc = action.ExpectedDestinationLastModifiedUtc,
        ExpectedDestinationChecksum = action.ExpectedDestinationChecksum,
        ExpectedDestinationChecksumAlgorithm = action.ExpectedDestinationChecksumAlgorithm,
        Approval = ParseOrDefault(action.Approval, PlanActionApproval.Process),
        Message = action.Message
    };

    private static TEnum ParseOrDefault<TEnum>(string? value, TEnum fallback)
        where TEnum : struct =>
        Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed) ? parsed : fallback;
}
