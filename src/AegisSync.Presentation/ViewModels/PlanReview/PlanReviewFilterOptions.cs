namespace AegisSync.Presentation;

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
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(reason => new PlanActionReasonFilterOption(
                reason,
                PlanActionReviewViewModel.ToReasonLabel(reason))));

        return filters;
    }
}
