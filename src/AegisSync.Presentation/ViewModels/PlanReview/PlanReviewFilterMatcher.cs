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

        if (!IsAll(criteria.TypeFilter))
            query = query.Where(a => string.Equals(a.Type, criteria.TypeFilter, StringComparison.OrdinalIgnoreCase));
        if (!IsAll(criteria.ApprovalFilter))
            query = query.Where(a => string.Equals(a.Approval, criteria.ApprovalFilter, StringComparison.OrdinalIgnoreCase));
        if (!IsAll(criteria.ReasonFilter))
            query = query.Where(a => string.Equals(a.Reason, criteria.ReasonFilter, StringComparison.OrdinalIgnoreCase));

        return query.ToArray();
    }

    private static bool IsAll(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value, "All", StringComparison.OrdinalIgnoreCase);
}
