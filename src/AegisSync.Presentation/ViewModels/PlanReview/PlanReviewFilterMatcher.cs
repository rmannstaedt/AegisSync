namespace AegisSync.Presentation;

// Evaluates typed filters against the review rows.
internal static class PlanReviewFilterMatcher
{
    public static IReadOnlyList<PlanActionReviewViewModel> Apply(
        IEnumerable<PlanActionReviewViewModel> actions,
        PlanReviewFilterCriteria criteria)
    {
        var query = actions;
        if (!string.IsNullOrWhiteSpace(criteria.FilterText))
        {
            var needle = criteria.FilterText.Trim();
            query = query.Where(a =>
                a.RelativePath.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                a.ActionId.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                a.FolderPairDisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                a.ParentPath.Contains(needle, StringComparison.OrdinalIgnoreCase));
        }

        if (criteria.Types.Count > 0)
            query = query.Where(action => criteria.Types.Contains(action.IsSkipped ? nameof(SyncActionType.Skip) : action.Type));
        if (!string.IsNullOrWhiteSpace(criteria.ReasonFilter) && criteria.ReasonFilter != PlanReviewFilterOptions.AllReasons)
            query = query.Where(a => string.Equals(a.ReasonLabel, criteria.ReasonFilter, StringComparison.OrdinalIgnoreCase));

        return query.ToArray();
    }
}
