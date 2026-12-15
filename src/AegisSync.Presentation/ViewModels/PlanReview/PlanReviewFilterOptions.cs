namespace AegisSync.Presentation;

// Builds the available filters from the active review plans.
internal static class PlanReviewFilterOptions
{
    public const string AllReasons = "All reasons";

    public static IReadOnlyList<PlanActionTypeFilterOption> CreateTypeFilters() =>
    [
        new(SyncActionType.CopyNew, "Copy new", "Show files to copy to a missing destination."),
        new(SyncActionType.CopyOverwrite, "Overwrite", "Show files that will replace an existing copy."),
        new(SyncActionType.Conflict, "Conflict", "Show differences that still need a decision."),
        new(SyncActionType.Delete, "Remove file", "Show files scheduled for removal."),
        new(SyncActionType.CreateDirectory, "Create folder", "Show folders scheduled for creation."),
        new(SyncActionType.RemoveEmptyDirectory, "Remove folder", "Show folders scheduled for removal once empty."),
        new(SyncActionType.Skip, "Skip", "Show files and folders marked to be skipped.")
    ];

    public static IEnumerable<string> BuildReasonFilters(IEnumerable<PlanActionReviewViewModel> actions) =>
        actions.Select(action => (Label: action.ReasonLabel, action.Reason))
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Label))
            .DistinctBy(entry => entry.Label, StringComparer.OrdinalIgnoreCase)
            .OrderBy(entry => ReasonSortKey(entry.Reason))
            .ThenBy(entry => entry.Label, StringComparer.OrdinalIgnoreCase)
            .Select(entry => entry.Label)
            .Prepend(AllReasons);

    private static int ReasonSortKey(string reason) => reason switch
    {
        "MissingLeft" => 10,
        "MissingRight" => 20,
        "NewerLeft" => 30,
        "NewerRight" => 40,
        "SyncConflict" => 50,
        "SizeDiffers" => 60,
        "HashDiffers" => 70,
        "Unstable" => 80,
        "NameConflict" => 90,
        "Same" => 100,
        _ => 1_000
    };
}
