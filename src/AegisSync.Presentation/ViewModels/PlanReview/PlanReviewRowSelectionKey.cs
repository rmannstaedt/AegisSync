namespace AegisSync.Presentation;

// Identifies a review row across refreshed projections.
internal sealed record PlanReviewRowSelectionKey(
    SyncPlanRowKind Kind,
    string PlanPath,
    string ActionId,
    string RelativePath,
    string ContextText)
{
    public static PlanReviewRowSelectionKey? From(SyncPlanRowViewModel? row)
    {
        if (row is null)
            return null;

        if (row.Action is { } action)
        {
            return new PlanReviewRowSelectionKey(
                row.Kind,
                action.PlanPath,
                action.ActionId,
                row.RelativePath,
                "");
        }

        return new PlanReviewRowSelectionKey(
            row.Kind,
            "",
            "",
            row.RelativePath,
            row.FolderContextText);
    }

    public SyncPlanRowViewModel? Find(IEnumerable<SyncPlanRowViewModel> rows) =>
        rows.FirstOrDefault(Matches);

    private bool Matches(SyncPlanRowViewModel row)
    {
        if (row.Kind != Kind)
            return false;

        if (row.Action is { } action)
        {
            return string.Equals(action.PlanPath, PlanPath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(action.ActionId, ActionId, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(row.RelativePath, RelativePath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(row.FolderContextText, ContextText, StringComparison.OrdinalIgnoreCase);
    }
}
