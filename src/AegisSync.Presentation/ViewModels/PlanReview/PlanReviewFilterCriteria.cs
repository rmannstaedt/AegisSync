namespace AegisSync.Presentation;

// Captures the operator's active type, reason, approval and text filters.
internal sealed record PlanReviewFilterCriteria(
    string? FilterText,
    string? TypeFilter,
    string? ApprovalFilter,
    string? ReasonFilter);
