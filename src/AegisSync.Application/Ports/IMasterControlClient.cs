namespace AegisSync.Application;

// Phase 8 (ADR-014): UI-side abstraction over the master service's HTTP control channel.
// ViewModels and Presentation.Tests talk to this; the concrete HTTP client lives in
// Infrastructure. Test fakes implement this directly.
public interface IMasterControlClient
{
    Task<MasterHealth> GetHealthAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<JobSummaryDto>> ListJobsAsync(CancellationToken cancellationToken = default);
    Task<JobStatusDto?> GetJobAsync(string runId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ActionEventDto>> GetEventsAsync(string runId, int since = 0, CancellationToken cancellationToken = default);
    Task<RunReport?> GetReportAsync(string runId, CancellationToken cancellationToken = default);
    Task<SubmitResultDto> SubmitAsync(SubmitDto request, CancellationToken cancellationToken = default);
    Task<JobControlResult> CancelAsync(string runId, CancellationToken cancellationToken = default);
    Task<JobControlResult> PauseAsync(string runId, CancellationToken cancellationToken = default);
    Task<JobControlResult> ResumeAsync(string runId, CancellationToken cancellationToken = default);
}

public sealed record MasterHealth(string Status, string Role, string Version);

public sealed record JobSummaryDto(
    string RunId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUpdatedAt,
    JobStatus Status,
    string JobFolder);

public sealed record JobStatusDto(
    string RunId,
    JobStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUpdatedAt,
    int TotalActions,
    int Approved,
    int CopyingToStaging,
    int DestinationVerifying,
    int Finalized,
    int Skipped,
    int Failed,
    int VerificationFailed,
    bool IsPaused,
    bool IsCancelRequested);

public sealed record ActionEventDto(
    int Index,
    string ActionId,
    DateTimeOffset Timestamp,
    ActionState FromState,
    ActionState ToState,
    string? Message);

public sealed record SubmitDto(string PlanPath, string EndpointJobsFolder);

public sealed record SubmitResultDto(string RunId, string SubmitFile);

public sealed record JobControlResult(string RunId, string Outcome, bool Paused, bool CancelRequested);
