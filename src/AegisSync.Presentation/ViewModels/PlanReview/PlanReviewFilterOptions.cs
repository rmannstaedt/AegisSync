namespace AegisSync.Presentation;

// Builds the available filters from the active review plans.
internal static class PlanReviewFilterOptions
{
    public static IReadOnlyList<PlanActionTypeFilterOption> TypeFilters { get; } =
    [
        new("All", "All"),
        new("CopyNew", "Copy new"),
        new("CopyOverwrite", "Overwrite"),
        new("Verify", "Verify"),
        new("Report", "Report only")
    ];

    public static IReadOnlyList<PlanActionDecisionOption> DecisionFilters { get; } =
    [
        new("All", "All decisions"),
        new("Process", "Include (process)"),
        new("Ignore", "Skip (ignore)")
    ];

    public static IReadOnlyList<PlanActionTypeFilterOption> WithMirrorActions { get; } =
    [
        .. TypeFilters,
        new("Delete", "Remove file"),
        new("CreateDirectory", "Create folder"),
        new("RemoveEmptyDirectory", "Remove folder")
    ];

    public static IReadOnlyList<PlanActionReasonFilterOption> BuildReasonFilters(
        IEnumerable<PlanActionReviewViewModel> actions)
    {
        var filters = new List<PlanActionReasonFilterOption>
        {
            new("All", "All reasons")
        };

        filters.AddRange(actions
            .Select(a => a.Reason)
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(ReasonSortKey)
            .ThenBy(reason => reason, StringComparer.OrdinalIgnoreCase)
            .Select(reason => new PlanActionReasonFilterOption(
                reason,
                PlanActionReviewViewModel.ToReasonLabel(reason))));

        return filters;
    }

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
