namespace AegisSync.Presentation;

// Identifies a review row across refreshed projections.
internal sealed record PlanReviewRowSelectionKey(
    string PlanPath,
    string? ActionId,
    string? FolderKey)
{
    public static PlanReviewRowSelectionKey? From(SyncPlanRowViewModel? row) => row switch
    {
        FolderTreeHeaderRowViewModel folder => new("", null, folder.FolderKey),
        FileSyncRowViewModel file => new(file.Action.PlanPath, file.Action.ActionId, null),
        _ => null
    };

    public SyncPlanRowViewModel? Find(IEnumerable<SyncPlanRowViewModel> rows) =>
        rows.FirstOrDefault(Matches);

    private bool Matches(SyncPlanRowViewModel row) => row switch
    {
        FolderTreeHeaderRowViewModel folder => string.Equals(folder.FolderKey, FolderKey, StringComparison.OrdinalIgnoreCase),
        FileSyncRowViewModel file => string.Equals(file.Action.PlanPath, PlanPath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(file.Action.ActionId, ActionId, StringComparison.OrdinalIgnoreCase),
        _ => false
    };
}
