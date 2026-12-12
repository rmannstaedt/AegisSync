namespace AegisSync.Application;

// ADR-014 + ADR-017: UI-side abstraction over the orchestrator HTTP control channel.
// ViewModels and Presentation.Tests talk to this; the concrete HTTP client lives in
// Infrastructure. Test fakes implement this directly.
public interface IOrchestratorControlClient
{
    async Task<ActionEventPageDto> GetEventPageAsync(
        string runId, long position, int limit, CancellationToken cancellationToken = default)
    {
        var all = await GetEventsAsync(runId, checked((int)position), cancellationToken);
        var events = all.Take(limit).ToArray();
        return new(events, position + events.Length, all.Count > events.Length);
    }

    // Job lifecycle.
    Task<OrchestratorHealth> GetHealthAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<JobSummaryDto>> ListJobsAsync(CancellationToken cancellationToken = default);
    Task<JobStatusDto?> GetJobAsync(string runId, CancellationToken cancellationToken = default);
    Task<JobRunDefinitionDto?> GetJobDefinitionAsync(string runId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<JobGroupSummaryDto>> ListJobGroupsAsync(CancellationToken cancellationToken = default);
    Task<JobGroupSummaryDto?> GetJobGroupAsync(
        string groupId,
        CancellationToken cancellationToken = default,
        bool includeExecutionProgress = false);
    Task<JobReviewPlansDto?> GetReviewPlansAsync(string runId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ActionEventDto>> GetEventsAsync(string runId, int since = 0, CancellationToken cancellationToken = default);
    Task<RunReport?> GetReportAsync(string runId, CancellationToken cancellationToken = default);

    Task DownloadRunMarkdownAsync(string runId, Stream destination, CancellationToken cancellationToken = default);

    Task DownloadDeepVerificationMarkdownAsync(string taskId, Stream destination, CancellationToken cancellationToken = default);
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
    Task<ClearAllDataResultDto> ClearAllDataAsync(string previewRevision, CancellationToken cancellationToken = default);
    Task<ClearAllDataResultDto> ClearAllDataAsync(
        IReadOnlyList<string> targetKinds,
        string previewRevision,
        CancellationToken cancellationToken = default);

    // Engine operations (ADR-017). The orchestrator service coordinates endpoint-owned
    // preparation and runs plan/preflight work on behalf of the UI.
    Task<PlanResultDto> PlanAsync(PlanRequestDto request, CancellationToken cancellationToken = default);
    Task<PreflightResultDto> PreflightAsync(PreflightRequestDto request, CancellationToken cancellationToken = default);
    Task<PreflightResultDto> CheckDestinationSpaceAsync(DestinationSpaceCheckRequestDto request, CancellationToken cancellationToken = default);
    Task<PlanResultDto> SavePlanApprovalsAsync(PlanApprovalRequestDto request, CancellationToken cancellationToken = default);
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

    // Profile management.
    Task<IReadOnlyList<ProfileSummaryDto>> ListProfilesAsync(CancellationToken cancellationToken = default);
    Task<ProfileDto?> GetProfileAsync(string name, CancellationToken cancellationToken = default);
    Task<SaveProfileResultDto> SaveProfileAsync(SaveProfileRequestDto request, CancellationToken cancellationToken = default);
    Task DeleteProfileAsync(string name, string? expectedRevision, CancellationToken cancellationToken = default);
}

public sealed record OrchestratorHealth(
    string Status,
    string Role,
    string Version,
    string? TopologyRole = null,
    string? OrchestratorId = null,
    string? EndpointId = null,
    string? KeyId = null,
    string? ServiceConfigPath = null,
    string? ServiceCommandLine = null,
    string? SubmitFolder = null,
    string? JobsRoot = null,
    string? ProfilesFolder = null,
    string? ScratchFolder = null,
    string? DeepVerificationRoot = null,
    IReadOnlyDictionary<string, string>? EndpointJobRoots = null,
    RuntimeConfigurationDto? Configuration = null,
    string? ExecutionMode = null,
    string? RecoveryStatus = null,
    string? RecoveryMessage = null,
    IReadOnlyDictionary<string, string>? EndpointReachability = null);

public sealed record RuntimeConfigurationDto
{
    public string? Revision { get; init; }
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
    string? JobDefinitionName = null,
    bool IsPaused = false,
    int FailedActions = 0,
    int VerificationFailedActions = 0,
    string? JobDefinitionId = null);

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
    int Finalizing = 0,
    string? ControlPhase = null,
    string? JobDefinitionId = null);

public sealed record DestinationVolumeFreeSpaceDto(
    string Volume,
    long? AvailableFreeBytes);

public sealed record JobRunDefinitionDto(
    string RunId,
    string DisplayName,
    string? JobDefinitionName,
    IReadOnlyList<FolderPairDto> FolderPairs,
    string? JobDefinitionId = null);

public sealed record JobGroupSummaryDto(
    string GroupId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUpdatedAt,
    JobStatus Status,
    string GroupFolder,
    IReadOnlyList<JobGroupChildDto> Children,
    string? DisplayName = null,
    string? JobDefinitionName = null,
    JobExecutionProgressDto? ExecutionProgress = null,
    bool IsPaused = false,
    string? ControlPhase = null,
    string? JobDefinitionId = null);

public sealed record JobGroupChildDto(
    string RunId,
    string PlanPath,
    string? FolderPairId,
    string? DisplayName,
    JobStatus Status,
    string? JobFolder,
    DateTimeOffset? LastUpdatedAt,
    bool IsPaused = false,
    int FailedActions = 0,
    int VerificationFailedActions = 0,
    string? ControlPhase = null);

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
    string? RelativePath = null,
    long? BytesProcessed = null,
    long? TotalBytes = null);

public sealed record ActionEventPageDto(
    IReadOnlyList<ActionEventDto> Events, long NextPosition, bool HasMore, bool ResetRequired = false);

public sealed record SubmitDto(
    string PlanPath,
    bool SafetyOverrideApproved = false,
    string? JobDefinitionName = null,
    string? JobName = null,
    string? FolderPairId = null,
    string? PlanRevision = null,
    string? SafetyAssessmentRevision = null,
    Guid RequestId = default);

public sealed record SubmitResultDto(string RunId, string SubmitFile);

public sealed record SubmitGroupDto(IReadOnlyList<SubmitGroupPlanDto> Plans, Guid RequestId);

public sealed record SubmitGroupPlanDto(
    string PlanPath,
    string? FolderPairId,
    string? DisplayName,
    bool SafetyOverrideApproved = false,
    string? JobDefinitionName = null,
    string? JobName = null,
    string? PlanRevision = null,
    string? SafetyAssessmentRevision = null);

public sealed record SubmitGroupResultDto(
    string GroupId,
    string GroupFolder,
    IReadOnlyList<SubmitResultDto> Children);

public sealed record JobControlResult(
    string RunId, string Outcome, bool Paused, bool CancelRequested,
    IReadOnlyList<JobControlEffect>? EffectiveControls = null);

public sealed record JobControlEffect(string RunId, JobControlMode? Mode, long? Revision, bool Acknowledged);

public sealed record ClearAllDataPreviewDto(IReadOnlyList<ClearDataPathPreviewDto> Paths, string Revision)
{
    public const string RevisionHeader = "X-AegisSync-Clear-Revision";
}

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

public sealed record ClearAllDataResultDto(IReadOnlyList<ClearDataPathResultDto> Paths, Guid? OperationId = null);

public sealed record ClearDataPathResultDto(
    string Name,
    string Path,
    bool WasPresent,
    int DeletedEntries,
    string Status = "Cleared",
    string? Reason = null);

// ── Wizard and profile DTOs ──────────────────────────────────────────────────

public sealed record WizardTaskDto(
    string TaskId,
    string Kind,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    WizardTaskProgressDto Progress,
    PlanResultDto? PlanResult,
    PreflightResultDto? PreflightResult,
    string? ErrorMessage,
    DeepVerificationResultDto? DeepVerificationResult = null,
    string? JobDefinitionName = null,
    RunPreparationResultDto? RunPreparationResult = null,
    RunPreparationSnapshotDto? PreparationSnapshot = null,
    IReadOnlyList<WizardTaskActivityDto>? Activity = null,
    RunPreparationProgressDto? RunPreparationProgress = null,
    string? JobDefinitionId = null);

public sealed record WizardTaskActivityDto(
    int Index,
    DateTimeOffset Timestamp,
    string RelativePath,
    string State,
    string Message,
    string? Side = null,
    string? CompletedSides = null);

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

public sealed record RunPreparationProgressDto(
    long MetadataFilesScanned,
    long MetadataBytesScanned,
    long? MetadataFilesExpected = null,
    long? MetadataBytesExpected = null,
    long ContentFilesHashed = 0,
    long ContentBytesHashed = 0,
    long? ContentBytesExpected = null);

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
    IReadOnlyList<PlanActionDto> Actions,
    string? PlanRevision = null);

public sealed record PlanActionDto(
    string ActionId,
    string RelativePath,
    string Type,
    string Reason,
    long? ExpectedSizeBytes,
    string Approval = "Process",
    long? ExpectedDestinationSizeBytes = null,
    string? Message = null,
    DateTimeOffset? ExpectedLastModifiedUtc = null,
    string? ExpectedChecksum = null,
    string? ExpectedChecksumAlgorithm = null,
    DateTimeOffset? ExpectedDestinationLastModifiedUtc = null,
    string? ExpectedDestinationChecksum = null,
    string? ExpectedDestinationChecksumAlgorithm = null);

public sealed record PlanApprovalRequestDto(
    string PlanPath,
    IReadOnlyList<PlanActionApprovalDto> Actions,
    string? PlanRevision = null);

public sealed record PlanActionApprovalDto(
    string ActionId,
    string Approval);

public sealed record PreflightRequestDto(
    string? ProfilePath,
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

// Selects the saved definition for a standalone verification and can pin a previously seen identity.
public sealed record DeepVerificationRequestDto(string ProfileName, string? JobDefinitionId = null);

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
    int Problems,
    IReadOnlyList<DeepVerificationIssueDto>? Issues = null);

public sealed record DeepVerificationIssueDto(
    int Index,
    string PairId,
    string DisplayName,
    string RelativePath,
    string Status,
    string? Side,
    string Message,
    long? LeftSizeBytes = null,
    long? RightSizeBytes = null);

public sealed record ProfileSummaryDto(
    string Name,        // filename without .profile.json
    string Path,
    string Id,
    string DisplayName,
    int FolderPairCount,
    string? Revision = null,
    string? DefinitionId = null);

public sealed record ProfileDto(
    string SchemaVersion,
    string Id,
    string Name,
    IReadOnlyList<FolderPairDto> FolderPairs,
    IReadOnlyList<EndpointDefinitionDto> Endpoints,
    string? Revision = null);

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

public sealed record SaveProfileRequestDto(string Name, ProfileDto Profile, string? ExpectedRevision = null);

// Returns the server-assigned identity and the revision needed for the next edit.
public sealed record SaveProfileResultDto(string Name, string Path, string Revision, string? DefinitionId = null);
