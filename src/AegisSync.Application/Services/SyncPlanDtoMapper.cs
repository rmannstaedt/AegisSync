namespace AegisSync.Application;

// Projects reviewed plan identity and action evidence for control clients.
public static class SyncPlanDtoMapper
{
    public static PlanResultDto ToDto(SyncPlan plan, string planPath)
    {
        var twoWayReview = plan.TwoWayReview;
        var byType = plan.Actions.GroupBy(a => a.Type).ToDictionary(g => g.Key, g => g.Count());
        var totalCopyBytes = plan.Actions
            .Where(a => a.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite)
            .Sum(a => a.ExpectedSizeBytes ?? 0L);

        return new PlanResultDto(
            PlanPath: planPath,
            LeftRoot: plan.LeftRoot,
            RightRoot: plan.RightRoot,
            SyncMode: plan.SyncMode.ToString(),
            CompareMode: plan.CompareMode.ToString(),
            TotalActions: plan.Actions.Count,
            CopyNew: byType.GetValueOrDefault(SyncActionType.CopyNew),
            CopyOverwrite: byType.GetValueOrDefault(SyncActionType.CopyOverwrite),
            Verify: byType.GetValueOrDefault(SyncActionType.Verify),
            Skipped: plan.Actions.Count(action => action.Approval == PlanActionApproval.Ignore),
            TotalCopyBytes: totalCopyBytes,
            Actions: plan.Actions.Select(a => new PlanActionDto(
                a.ActionId,
                a.RelativePath.Value,
                a.Type.ToString(),
                a.Reason.ToString(),
                a.ExpectedSizeBytes,
                a.Approval.ToString(),
                a.ExpectedDestinationSizeBytes,
                a.Message,
                a.ExpectedLastModifiedUtc,
                a.ExpectedChecksum,
                a.ExpectedChecksumAlgorithm,
                a.ExpectedDestinationLastModifiedUtc,
                a.ExpectedDestinationChecksum,
                a.ExpectedDestinationChecksumAlgorithm,
                a.TwoWayReview?.SourceSide?.ToString(),
                a.TwoWayReview?.NeedsResolution == true,
                a.TwoWayReview?.IsDirectory == true,
                a.TwoWayReview?.Choice?.ToString())).ToArray(),
            PlanRevision: PlanRevision.Compute(plan),
            IsInitialTwoWayComparison: twoWayReview?.IsInitialComparison == true,
            AllowsSkip: twoWayReview is not null && plan.ReviewedDeletePolicy is not null);
    }
}
