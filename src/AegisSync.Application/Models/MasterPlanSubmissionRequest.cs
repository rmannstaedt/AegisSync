namespace AegisSync.Application;

public sealed record MasterPlanSubmissionRequest
{
    public required string RunId { get; init; }
    public required string PlanPath { get; init; }
    public string EndpointJobsFolder { get; init; } = string.Empty;
    public DateTimeOffset SubmittedAt { get; init; }
    public bool SafetyOverrideApproved { get; init; }
    public string? JobDefinitionName { get; init; }
    public string? JobName { get; init; }
}
