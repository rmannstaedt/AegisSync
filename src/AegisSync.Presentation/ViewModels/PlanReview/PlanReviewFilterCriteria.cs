namespace AegisSync.Presentation;

internal sealed record PlanReviewFilterCriteria(
    string? FilterText,
    string? TypeFilter,
    string? ApprovalFilter,
    string? ReasonFilter);
