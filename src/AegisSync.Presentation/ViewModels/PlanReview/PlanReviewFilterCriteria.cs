namespace AegisSync.Presentation;

// Captures the operator's active type, reason and text filters.
internal sealed record PlanReviewFilterCriteria(
    string? FilterText,
    IReadOnlySet<string> Types,
    string? ReasonFilter);
