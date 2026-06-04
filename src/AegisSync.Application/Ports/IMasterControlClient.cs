namespace AegisSync.Application;

// Phase 8 (ADR-014) + Phase 8.1 (ADR-017): UI-side abstraction over the orchestrator HTTP
// control channel. ViewModels and Presentation.Tests talk to this; the concrete HTTP client
// lives in Infrastructure. Test fakes implement this directly.
public interface IOrchestratorControlClient
{
    // Job lifecycle (Phase 8).
    Task<MasterHealth> GetHealthAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<JobSummaryDto>> ListJobsAsync(CancellationToken cancellationToken = default);
    Task<JobStatusDto?> GetJobAsync(string runId, CancellationToken cancellationToken = default);
    Task<JobRunDefinitionDto?> GetJobDefinitionAsync(string runId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<JobGroupSummaryDto>> ListJobGroupsAsync(CancellationToken cancellationToken = default);
    Task<JobGroupSummaryDto?> GetJobGroupAsync(string groupId, CancellationToken cancellationToken = default);
    Task<JobReviewPlansDto?> GetReviewPlansAsync(string runId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ActionEventDto>> GetEventsAsync(string runId, int since = 0, CancellationToken cancellationToken = default);
    Task<RunReport?> GetReportAsync(string runId, CancellationToken cancellationToken = default);
    Task<SubmitResultDto> SubmitAsync(SubmitDto request, CancellationToken cancellationToken = default);
    Task<SubmitGroupResultDto> SubmitGroupAsync(SubmitGroupDto request, CancellationToken cancellationToken = default);
    Task<JobControlResult> CancelAsync(string runId, CancellationToken cancellationToken = default);
    Task<JobControlResult> PauseAsync(string runId, CancellationToken cancellationToken = default);
    Task<JobControlResult> ResumeAsync(string runId, CancellationToken cancellationToken = default);
    Task<JobControlResult> CancelGroupAsync(string groupId, CancellationToken cancellationToken = default);
    Task<JobControlResult> PauseGroupAsync(string groupId, CancellationToken cancellationToken = default);
    Task<JobControlResult> ResumeGroupAsync(string groupId, CancellationToken cancellationToken = default);
    Task<RuntimeConfigurationDto> GetConfigurationAsync(CancellationToken cancellationToken = default);
    Task<RuntimeConfigurationDto> UpdateConfigurationAsync(
        RuntimeConfigurationDto configuration,
        CancellationToken cancellationToken = default);
    Task<ClearAllDataPreviewDto> PreviewClearAllDataAsync(CancellationToken cancellationToken = default);
    Task<ClearAllDataPreviewDto> PreviewClearAllDataAsync(
        IReadOnlyList<string> targetKinds,
        CancellationToken cancellationToken = default);
    Task<ClearAllDataResultDto> ClearAllDataAsync(CancellationToken cancellationToken = default);
    Task<ClearAllDataResultDto> ClearAllDataAsync(
        IReadOnlyList<string> targetKinds,
        CancellationToken cancellationToken = default);

    // Engine operations (Phase 8.1, ADR-017). The master service runs scan/compare/plan/preflight
    // on behalf of the UI so the WPF executable never reads or writes files directly.
    Task<ScanResultDto> ScanAsync(ScanRequestDto request, CancellationToken cancellationToken = default);
    Task<ScanEstimateDto> EstimateScanAsync(ScanEstimateRequestDto request, CancellationToken cancellationToken = default);
    Task<PlanResultDto> PlanAsync(PlanRequestDto request, CancellationToken cancellationToken = default);
    Task<PreflightResultDto> PreflightAsync(PreflightRequestDto request, CancellationToken cancellationToken = default);
    Task<PreflightResultDto> CheckDestinationSpaceAsync(DestinationSpaceCheckRequestDto request, CancellationToken cancellationToken = default);
    Task<PlanResultDto> SavePlanApprovalsAsync(PlanApprovalRequestDto request, CancellationToken cancellationToken = default);
    Task<WizardTaskDto> StartScanTaskAsync(ScanRequestDto request, CancellationToken cancellationToken = default);
    Task<WizardTaskDto> StartPlanTaskAsync(PlanRequestDto request, CancellationToken cancellationToken = default);
    Task<WizardTaskDto> StartPreflightTaskAsync(PreflightRequestDto request, CancellationToken cancellationToken = default);
    Task<WizardTaskDto> StartRunPreparationTaskAsync(RunPreparationRequestDto request, CancellationToken cancellationToken = default);
    Task<RunPreparationResultDto> PrepareRunAsync(RunPreparationRequestDto request, CancellationToken cancellationToken = default);
    Task<WizardTaskDto> StartDeepVerificationTaskAsync(DeepVerificationRequestDto request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WizardTaskDto>> ListWizardTasksAsync(CancellationToken cancellationToken = default);
    Task<WizardTaskDto?> GetWizardTaskAsync(string taskId, CancellationToken cancellationToken = default);
    Task<WizardTaskDto> CancelWizardTaskAsync(string taskId, CancellationToken cancellationToken = default);
    Task<int> ClearWizardTasksAsync(CancellationToken cancellationToken = default);
    Task<int> ClearCompletedWizardTasksAsync(CancellationToken cancellationToken = default);

    // Profile management (Phase 8.1).
    Task<IReadOnlyList<ProfileSummaryDto>> ListProfilesAsync(CancellationToken cancellationToken = default);
    Task<ProfileDto?> GetProfileAsync(string name, CancellationToken cancellationToken = default);
    Task SaveProfileAsync(SaveProfileRequestDto request, CancellationToken cancellationToken = default);
    Task DeleteProfileAsync(string name, CancellationToken cancellationToken = default);
}

// Compatibility alias retained while callers and public wording migrate away from master terminology.
public interface IMasterControlClient : IOrchestratorControlClient
{
}

public sealed record MasterHealth(
    string Status,
    string Role,
    string Version,
    string? TopologyRole = null,
    bool ReadyMarkerSigningEnabled = false,
    string? MasterId = null,
    string? EndpointId = null,
    string? KeyId = null,
    string? EndpointJobsFolder = null,
    string? ServiceConfigPath = null,
    string? ServiceCommandLine = null,
    string? MasterHttpUrl = null,
    string? SubmitFolder = null,
    string? JobsRoot = null,
    string? ProfilesFolder = null,
    string? ScratchFolder = null,
    string? DeepVerificationRoot = null,
    IReadOnlyDictionary<string, string>? EndpointJobRoots = null,
    RuntimeConfigurationDto? Configuration = null,
    string? ExecutionMode = null);

public sealed record RuntimeConfigurationDto
{
    public PlanSafetyGuardOptions PlanSafety { get; init; } = new();
    public DestinationSpaceSchedulerOptions DestinationSpace { get; init; } = new();
    public UserInterfaceOptions UserInterface { get; init; } = new();

    public RuntimeConfigurationDto Validate() => this with
    {
        PlanSafety = (PlanSafety ?? new PlanSafetyGuardOptions()).Validate(),
        DestinationSpace = (DestinationSpace ?? new DestinationSpaceSchedulerOptions()).Validate(),
        UserInterface = (UserInterface ?? new UserInterfaceOptions()).Validate()
    };
}

public sealed record UserInterfaceOptions
{
    public bool PlayCompletionSounds { get; init; } = true;

    public UserInterfaceOptions Validate() => this;
}

public sealed record JobSummaryDto(
    string RunId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUpdatedAt,
    JobStatus Status,
    string JobFolder,
    string? DisplayName = null,
    string? JobDefinitionName = null);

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
    bool IsCancelRequested,
    string? DisplayName = null,
    string? JobDefinitionName = null,
    JobExecutionProgressDto? ExecutionProgress = null,
    IReadOnlyList<DestinationVolumeFreeSpaceDto>? DestinationFreeSpace = null,
    int Finalizing = 0);

public sealed record DestinationVolumeFreeSpaceDto(
    string Volume,
    long? AvailableFreeBytes);

public sealed record JobRunDefinitionDto(
    string RunId,
    string DisplayName,
    string? JobDefinitionName,
    IReadOnlyList<FolderPairDto> FolderPairs);

public sealed record JobGroupSummaryDto(
    string GroupId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUpdatedAt,
    JobStatus Status,
    string GroupFolder,
    IReadOnlyList<JobGroupChildDto> Children,
    string? DisplayName = null,
    string? JobDefinitionName = null,
    JobExecutionProgressDto? ExecutionProgress = null);

public sealed record JobGroupChildDto(
    string RunId,
    string PlanPath,
    string EndpointJobsFolder,
    string? FolderPairId,
    string? DisplayName,
    JobStatus Status,
    string? JobFolder,
    DateTimeOffset? LastUpdatedAt);

public sealed record JobReviewPlansDto(
    string RunId,
    string DisplayName,
    string? JobDefinitionName,
    IReadOnlyList<JobReviewPlanDto> Plans);

public sealed record JobReviewPlanDto(
    int PlanIndex,
    string? FolderPairId,
    string FolderPairDisplayName,
    PlanResultDto Plan);

public sealed record ActionEventDto(
    int Index,
    string ActionId,
    DateTimeOffset Timestamp,
    ActionState FromState,
    ActionState ToState,
    string? Message,
    string? RelativePath = null);

public sealed record SubmitDto(
    string PlanPath,
    string EndpointJobsFolder,
    bool SafetyOverrideApproved = false,
    string? JobDefinitionName = null,
    string? JobName = null);

public sealed record SubmitResultDto(string RunId, string SubmitFile);

public sealed record SubmitGroupDto(IReadOnlyList<SubmitGroupPlanDto> Plans);

public sealed record SubmitGroupPlanDto(
    string PlanPath,
    string EndpointJobsFolder,
    string? FolderPairId,
    string? DisplayName,
    bool SafetyOverrideApproved = false,
    string? JobDefinitionName = null,
    string? JobName = null);

public sealed record SubmitGroupResultDto(
    string GroupId,
    string GroupFolder,
    IReadOnlyList<SubmitResultDto> Children);

public sealed record JobControlResult(string RunId, string Outcome, bool Paused, bool CancelRequested);

public sealed record ClearAllDataPreviewDto(IReadOnlyList<ClearDataPathPreviewDto> Paths);

public sealed record ClearDataPathPreviewDto(
    string Name,
    string Path,
    string Kind,
    string CleanupMode,
    string Status,
    bool WasPresent,
    IReadOnlyList<ClearDataPreviewEntryDto> Entries,
    string? Reason = null);

public sealed record ClearDataPreviewEntryDto(
    string Path,
    string Kind);

public sealed record ClearAllDataResultDto(IReadOnlyList<ClearDataPathResultDto> Paths);

public sealed record ClearDataPathResultDto(
    string Name,
    string Path,
    bool WasPresent,
    int DeletedEntries,
    string Status = "Cleared",
    string? Reason = null);

// ── Phase 8.1 DTOs ───────────────────────────────────────────────────────────

public sealed record ScanRequestDto(string Folder, bool Hash, bool AllowMissingAsEmpty = false);

public sealed record ScanEstimateRequestDto(string Folder, bool AllowMissingAsEmpty = false);

public sealed record ScanEstimateDto(
    int FileCount,
    int ErrorCount,
    long TotalBytes);

public sealed record WizardTaskDto(
    string TaskId,
    string Kind,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    WizardTaskProgressDto Progress,
    ScanResultDto? ScanResult,
    PlanResultDto? PlanResult,
    PreflightResultDto? PreflightResult,
    string? ErrorMessage,
    DeepVerificationResultDto? DeepVerificationResult = null,
    string? JobDefinitionName = null,
    RunPreparationResultDto? RunPreparationResult = null,
    RunPreparationSnapshotDto? PreparationSnapshot = null);

public sealed record WizardTaskProgressDto(
    string? Stage,
    int FilesProcessed,
    int ErrorCount,
    long BytesProcessed,
    string? CurrentPath,
    long CurrentItemBytesProcessed = 0,
    long? CurrentItemTotalBytes = null,
    long? TotalBytesExpected = null,
    int? TotalFilesExpected = null);

public sealed record ScanResultDto(
    string ManifestPath,
    int FileCount,
    int ErrorCount,
    long TotalBytes);

public sealed record PlanRequestDto(
    string LeftManifestPath,
    string RightManifestPath,
    string SyncMode,        // "OneWayLeftToRight" | "VerifyOnly"
    string CompareMode);    // "Fast" | "Checksum"

public sealed record PlanResultDto(
    string PlanPath,
    string LeftRoot,
    string RightRoot,
    string SyncMode,
    string CompareMode,
    int TotalActions,
    int CopyNew,
    int CopyOverwrite,
    int Verify,
    int Report,
    long TotalCopyBytes,
    IReadOnlyList<PlanActionDto> Actions);

public sealed record PlanActionDto(
    string ActionId,
    string RelativePath,
    string Type,
    string Reason,
    long? ExpectedSizeBytes,
    string Approval = "Process",
    long? ExpectedDestinationSizeBytes = null,
    string? Message = null);

public sealed record PlanApprovalRequestDto(
    string PlanPath,
    IReadOnlyList<PlanActionApprovalDto> Actions);

public sealed record PlanActionApprovalDto(
    string ActionId,
    string Approval);

public sealed record PreflightRequestDto(
    string? ProfilePath,
    string? LeftPath,        // ad-hoc pair: when ProfilePath is null, the wizard supplies these
    string? RightPath,
    string? PlanPath,
    string? FolderPairId = null,
    long? EstimatedDestinationBytes = null,
    string? EstimatedDestinationReason = null);

public sealed record PreflightResultDto(IReadOnlyList<PreflightIssueDto> Issues);

public sealed record PreflightIssueDto(
    string Severity,    // "Info" | "Warning" | "Error"
    string Code,
    string Message,
    string? Subject);

public sealed record DestinationSpaceCheckRequestDto(
    IReadOnlyList<PlanApprovalRequestDto> Plans);

public sealed record DeepVerificationRequestDto(string ProfileName);

public sealed record DeepVerificationResultDto(
    string RunId,
    string OutputFolder,
    string MarkdownReportPath,
    string JsonReportPath,
    int PairCount,
    int TotalEntries,
    int Matched,
    int Mismatched,
    int OnlyInLeft,
    int OnlyInRight,
    int Unstable,
    int Errors,
    int Problems);

public sealed record ProfileSummaryDto(
    string Name,        // filename without .profile.json
    string Path,
    string Id,
    string DisplayName,
    int FolderPairCount);

public sealed record ProfileDto(
    string SchemaVersion,
    string Id,
    string Name,
    IReadOnlyList<FolderPairDto> FolderPairs,
    IReadOnlyList<EndpointDefinitionDto> Endpoints);

public sealed record FolderPairDto(
    string Id,
    string DisplayName,
    bool IsEnabled,
    string LeftPath,
    string RightPath,
    string? LeftEndpointId,
    string? RightEndpointId,
    string SyncMode,
    string CompareMode,
    string VerificationMode,
    string DeletePolicy,
    string ConflictPolicy);

public sealed record EndpointDefinitionDto(string Id, string MachineName);

public sealed record SaveProfileRequestDto(string Name, ProfileDto Profile);
