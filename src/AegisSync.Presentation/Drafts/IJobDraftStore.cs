namespace AegisSync.Presentation;

public interface IJobDraftStore
{
    Task SaveAsync(JobDraftDto draft, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<JobDraftSummaryDto>> ListAsync(CancellationToken cancellationToken = default);
    Task<JobDraftDto?> LoadAsync(string draftId, CancellationToken cancellationToken = default);
    Task DeleteAsync(string draftId, CancellationToken cancellationToken = default);
    Task<int> ClearAllAsync(CancellationToken cancellationToken = default);
}

public sealed record JobDraftSummaryDto(
    string DraftId,
    string DisplayName,
    DateTimeOffset SavedAt,
    int PlanCount,
    int TotalActions,
    string? EndpointJobsFolder);

public sealed record JobDraftDto(
    string DraftId,
    string DisplayName,
    DateTimeOffset SavedAt,
    string? EndpointJobsFolder,
    int CurrentPairIndex,
    IReadOnlyList<WizardPairDraftDto> Pairs,
    IReadOnlyList<PlanResultDto> Plans,
    string? JobName = null);

public sealed record WizardPairDraftDto(
    string Id,
    string DisplayName,
    string LeftPath,
    string RightPath,
    string SyncMode,
    string CompareMode,
    string? ProfilePath);
