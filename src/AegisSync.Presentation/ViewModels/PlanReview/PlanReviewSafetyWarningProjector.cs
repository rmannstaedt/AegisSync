namespace AegisSync.Presentation;

// Projects safety findings into review and tracks the current assessment.
internal static class PlanReviewSafetyWarningProjector
{
    public static (string? WarningText, IReadOnlyDictionary<string, string> Assessments) Project(
        IReadOnlyList<SyncPlanReviewSource> sources,
        IPlanSafetyGuard safetyGuard)
    {
        var warnings = new List<string>();
        var assessments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            var assessment = Assess(source.Plan, safetyGuard);
            if (assessment is not { IsBlocked: true })
                continue;

            var warning = "Safety review: " +
                string.Join("; ", assessment.Findings.Select(f => $"{f.Code}: {f.Message}"));
            warnings.Add(sources.Count == 1 ? warning : $"{source.FolderPairDisplayName}: {warning}");
            assessments[source.Plan.PlanPath] = PlanRevision.ComputeSafetyAssessment(assessment);
        }

        return (warnings.Count == 0 ? null : string.Join(Environment.NewLine, warnings), assessments);
    }

    private static PlanSafetyAssessment? Assess(PlanResultDto plan, IPlanSafetyGuard safetyGuard)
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

        return safetyGuard.Assess(syncPlan);
    }

    private static SyncAction ToSyncAction(PlanActionDto action) => new()
    {
        ActionId = action.ActionId,
        RelativePath = action.IsTwoWayDirectory && action.RelativePath == "."
            ? RelativeFilePath.ConfiguredRoot : RelativeFilePath.Parse(action.RelativePath),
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
        Message = action.Message,
        TwoWayReview = Enum.TryParse<EndpointSide>(action.ReviewedSourceSide, out var side)
            ? new(side, action.NeedsResolution, action.IsTwoWayDirectory, null, "") : null
    };

    private static TEnum ParseOrDefault<TEnum>(string? value, TEnum fallback)
        where TEnum : struct =>
        Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed) ? parsed : fallback;
}
