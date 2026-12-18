namespace AegisSync.Application;

public interface IRecoveryHoursProvider
{
    int RecoveryHours { get; }
}

// Identifies the approved plan revision and the queue entry that owns its run.
public sealed record OrchestratorPlanSubmissionRequest
{
    public required string RunId { get; init; }
    public required string PlanPath { get; init; }
    public DateTimeOffset SubmittedAt { get; init; }
    public bool RecoveredClaim { get; init; }
    public int RecoveryHours { get; init; } = AutomaticRecovery.DefaultHours;
    public bool SafetyOverrideApproved { get; init; }
    public string? PlanRevision { get; init; }
    public string? SafetyAssessmentRevision { get; init; }
    public string? JobDefinitionName { get; init; }
    public string? JobName { get; init; }
    public string? FolderPairId { get; init; }
    public string? GroupId { get; init; }
}
