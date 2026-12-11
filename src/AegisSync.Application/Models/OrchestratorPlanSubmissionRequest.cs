namespace AegisSync.Application;

public sealed record OrchestratorPlanSubmissionRequest
{
    public required string RunId { get; init; }
    public required string PlanPath { get; init; }
    public DateTimeOffset SubmittedAt { get; init; }
    public bool SafetyOverrideApproved { get; init; }
    public string? JobDefinitionName { get; init; }
    public string? JobName { get; init; }
    public string? FolderPairId { get; init; }
}
