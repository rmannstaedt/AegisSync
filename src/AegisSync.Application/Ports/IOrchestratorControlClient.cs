namespace AegisSync.Application;

// One HTTP adapter implements the complete control channel. UI consumers request only their role.
public interface IOrchestratorControlClient : IReviewClient, ISettingsClient, IJobsClient, IReportsClient
{
    Task<MaintenanceCheck> CheckMaintenanceAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ActionEventDto>> GetEventsAsync(string runId, int since = 0, CancellationToken cancellationToken = default);
    Task<PlanResultDto> PlanAsync(PlanRequestDto request, CancellationToken cancellationToken = default);
    Task<WizardTaskDto> StartPlanTaskAsync(PlanRequestDto request, CancellationToken cancellationToken = default);
    Task<WizardTaskDto> StartPreflightTaskAsync(PreflightRequestDto request, CancellationToken cancellationToken = default);
    Task<RunPreparationResultDto> PrepareRunAsync(RunPreparationRequestDto request, CancellationToken cancellationToken = default);
    Task<WizardTaskDto> StartDeepVerificationTaskAsync(DeepVerificationRequestDto request, CancellationToken cancellationToken = default);
    Task<int> ClearWizardTasksAsync(CancellationToken cancellationToken = default);
    Task<int> ClearCompletedWizardTasksAsync(CancellationToken cancellationToken = default);
}

// Supplies the service snapshot without granting any commands.
public interface IHealthClient
{
    Task<OrchestratorHealth> GetHealthAsync(CancellationToken cancellationToken = default);
}

// Reads and edits saved definitions with their optimistic concurrency revision.
public interface IProfileClient
{
    Task<IReadOnlyList<ProfileSummaryDto>> ListProfilesAsync(CancellationToken cancellationToken = default);
    Task<ProfileDto?> GetProfileAsync(string name, CancellationToken cancellationToken = default);
    Task<SaveProfileResultDto> SaveProfileAsync(SaveProfileRequestDto request, CancellationToken cancellationToken = default);
    Task DeleteProfileAsync(string name, string? expectedRevision, CancellationToken cancellationToken = default);
}

// Supplies the job list and the saved definitions managed from that view.
public interface IJobsClient : IProfileClient, ITaskListClient, IRunListClient
{
    Task<IReadOnlyList<JobGroupSummaryDto>> ListJobGroupsAsync(CancellationToken cancellationToken = default);
}

// Settings and explicit operator maintenance actions.
public interface ISettingsClient : IHealthClient
{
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
}

// Observes one job or group without offering dispatch or cancellation.
public interface IRunObservationClient
{
    /// <summary>Start at zero. Pass the returned opaque byte position back to the same run.
    /// Discard accumulated events on reset and restart at zero after truncation or a stale boundary.</summary>
    Task<ActionEventPageDto> GetEventPageAsync(
        string runId, long position, int limit, CancellationToken cancellationToken = default);
    Task<JobStatusDto?> GetJobAsync(string runId, CancellationToken cancellationToken = default);
    Task<JobGroupSummaryDto?> GetJobGroupAsync(
        string groupId,
        CancellationToken cancellationToken = default,
        bool includeExecutionProgress = false);
}

// Reads published evidence and streams the selected report to a caller-owned destination.
public interface IRunReportClient
{
    Task<RunReport?> GetReportAsync(string runId, CancellationToken cancellationToken = default);

    Task DownloadRunMarkdownAsync(string runId, Stream destination, CancellationToken cancellationToken = default);
}

// Lists the history of completed and active runs with access to reports.
public interface IReportsClient : IRunReportClient, IRunListClient { }

// Lists run summaries without opening their journals.
public interface IRunListClient
{
    Task<IReadOnlyList<JobSummaryDto>> ListJobsAsync(CancellationToken cancellationToken = default);
}

// Cancellation and inspection of a specific preparation.
public interface ITaskClient
{
    Task<WizardTaskDto?> GetWizardTaskAsync(string taskId, CancellationToken cancellationToken = default);
    Task<WizardTaskDto> CancelWizardTaskAsync(string taskId, CancellationToken cancellationToken = default);
}

// Operator task list and targeted cancellation.
public interface ITaskListClient : ITaskClient
{
    Task<IReadOnlyList<WizardTaskDto>> ListWizardTasksAsync(CancellationToken cancellationToken = default);
}

// Runs preflight and starts the desktop's endpoint preparation.
public interface IPreparationClient : ITaskClient
{
    Task<PreflightResultDto> PreflightAsync(PreflightRequestDto request, CancellationToken cancellationToken = default);
    Task<WizardTaskDto> StartRunPreparationTaskAsync(RunPreparationRequestDto request, CancellationToken cancellationToken = default);
}

// Controls a running job, its preparation and report downloads.
public interface IJobDetailsClient : IRunObservationClient, IRunReportClient, ITaskClient
{
    Task DownloadDeepVerificationMarkdownAsync(string taskId, Stream destination, CancellationToken cancellationToken = default);
    Task<JobControlResult> CancelAsync(string runId, CancellationToken cancellationToken = default);
    Task<JobControlResult> PauseAsync(string runId, CancellationToken cancellationToken = default);
    Task<JobControlResult> ResumeAsync(string runId, CancellationToken cancellationToken = default);
    Task<JobControlResult> CancelGroupAsync(string groupId, CancellationToken cancellationToken = default);
    Task<JobControlResult> PauseGroupAsync(string groupId, CancellationToken cancellationToken = default);
    Task<JobControlResult> ResumeGroupAsync(string groupId, CancellationToken cancellationToken = default);
}

// Coordinates an editable draft with the child preparation and job details views.
public interface IReviewClient : IPreparationClient, IProfileClient, IHealthClient, IJobDetailsClient
{
    Task<JobRunDefinitionDto?> GetJobDefinitionAsync(string runId, CancellationToken cancellationToken = default);
    Task<JobReviewPlansDto?> GetReviewPlansAsync(string runId, CancellationToken cancellationToken = default);
    Task<SubmitResultDto> SubmitAsync(SubmitDto request, CancellationToken cancellationToken = default);
    Task<SubmitGroupResultDto> SubmitGroupAsync(SubmitGroupDto request, CancellationToken cancellationToken = default);
    Task<PreflightResultDto> CheckDestinationSpaceAsync(DestinationSpaceCheckRequestDto request, CancellationToken cancellationToken = default);
    Task<PlanResultDto> SavePlanApprovalsAsync(PlanApprovalRequestDto request, CancellationToken cancellationToken = default);
    Task<PlanResultDto> ChangeReviewDirectionsAsync(PlanApprovalRequestDto request, CancellationToken cancellationToken = default);
    Task DiscardReviewAsync(CancellationToken cancellationToken = default);
}

// Projects topology, configuration, recovery status and endpoint reachability for the operator.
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
    IReadOnlyDictionary<string, string>? EndpointReachability = null,
    SchedulerSnapshot? Scheduler = null);

// Carries versioned user and workflow settings through the control surface.
public sealed record RuntimeConfigurationDto
{
    public int RecoveryHours { get; init; } = AutomaticRecovery.DefaultHours;
    public WaitLimits Waits { get; init; } = WaitLimits.Defaults;
    public string? Revision { get; init; }
    public PlanSafetyGuardOptions PlanSafety { get; init; } = new();
    public DestinationSpaceSchedulerOptions DestinationSpace { get; init; } = new();
    public UserInterfaceOptions UserInterface { get; init; } = new();

    public RuntimeConfigurationDto Validate() => this with
    {
        RecoveryHours = AutomaticRecovery.ValidateHours(RecoveryHours),
        Waits = (Waits ?? throw new ArgumentException("Missing wait limits.")).Validate(),
        PlanSafety = (PlanSafety ?? new PlanSafetyGuardOptions()).Validate(),
        DestinationSpace = (DestinationSpace ?? new DestinationSpaceSchedulerOptions()).Validate(),
        UserInterface = (UserInterface ?? new UserInterfaceOptions()).Validate()
    };
}

// Carries operator display preferences used by the desktop application.
public sealed record UserInterfaceOptions
{
    public bool PlayCompletionSounds { get; init; } = true;

    public UserInterfaceOptions Validate() => this;
}

// Reports a pending verification or prolonged silence separately from execution authority.
public sealed record EndpointObservationDto(bool Verifying, string? Endpoint = null, TimeSpan? Elapsed = null);

// Projects job identity, lifecycle and artifact references for list views.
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
    string? JobDefinitionId = null,
    EndpointObservationDto? EndpointObservation = null);

// Projects lifecycle, controls, action counts and execution progress for one run.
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
    string? JobDefinitionId = null,
    string? SubmissionFailure = null,
    string? FolderPairId = null,
    EndpointObservationDto? EndpointObservation = null);

// Reports the observed free space for a volume in the selected run.
public sealed record DestinationVolumeFreeSpaceDto(
    string Volume,
    long? AvailableFreeBytes);

// Carries the folder pairs and saved definition identity needed to prepare another run.
public sealed record JobRunDefinitionDto(
    string RunId,
    string DisplayName,
    string? JobDefinitionName,
    IReadOnlyList<FolderPairDto> FolderPairs,
    string? JobDefinitionId = null);

// Projects committed membership and aggregated execution state for a grouped run.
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
    string? JobDefinitionId = null,
    EndpointObservationDto? EndpointObservation = null);

// Projects one group's child run and its status and artifact locations.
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
    string? ControlPhase = null,
    string? SubmissionFailure = null,
    EndpointObservationDto? EndpointObservation = null);

// Returns the reviewed plans corresponding to a committed group for retained inspection.
public sealed record JobReviewPlansDto(
    string RunId,
    string DisplayName,
    string? JobDefinitionName,
    IReadOnlyList<JobReviewPlanDto> Plans);

// Associates a reviewed plan with the matching child and folder pair.
public sealed record JobReviewPlanDto(
    int PlanIndex,
    string? FolderPairId,
    string FolderPairDisplayName,
    PlanResultDto Plan);

// Projects an action transition and related work measurements for the control client.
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

// Returns bounded action deltas and their cursor for incremental observation.
public sealed record ActionEventPageDto(
    IReadOnlyList<ActionEventDto> Events, long NextPosition, bool HasMore, bool ResetRequired = false);

// Requests admission of one approved plan with its revision and retry identity.
public sealed record SubmitDto(
    string PlanPath,
    bool SafetyOverrideApproved = false,
    string? JobDefinitionName = null,
    string? JobName = null,
    string? FolderPairId = null,
    string? PlanRevision = null,
    string? SafetyAssessmentRevision = null,
    Guid RequestId = default);

// Returns the run identifier assigned by submission admission.
public sealed record SubmitResultDto(string RunId, string SubmitFile);

// Requests a single durable admission for the ordered set of approved plans.
public sealed record SubmitGroupDto(IReadOnlyList<SubmitGroupPlanDto> Plans, Guid RequestId);

// Binds a group child to the plan revision, operator decisions and folder pair.
public sealed record SubmitGroupPlanDto(
    string PlanPath,
    string? FolderPairId,
    string? DisplayName,
    bool SafetyOverrideApproved = false,
    string? JobDefinitionName = null,
    string? JobName = null,
    string? PlanRevision = null,
    string? SafetyAssessmentRevision = null);

// Returns the committed group and its child run identifiers.
public sealed record SubmitGroupResultDto(
    string GroupId,
    string GroupFolder,
    IReadOnlyList<SubmitResultDto> Children);

// Returns the effective control state after applying a run or group command.
public sealed record JobControlResult(
    string RunId, string Outcome, bool Paused, bool CancelRequested,
    IReadOnlyList<JobControlEffect>? EffectiveControls = null);

// Identifies the control delivered or still pending for one run.
public sealed record JobControlEffect(string RunId, JobControlMode? Mode, long? Revision, bool Acknowledged);

// Returns the cleanup revision and proposed targets for user confirmation.
public sealed record ClearAllDataPreviewDto(IReadOnlyList<ClearDataPathPreviewDto> Paths, string Revision)
{
    public const string RevisionHeader = "X-AegisSync-Clear-Revision";
}

// Describes eligibility and owned entries for one cleanup target.
public sealed record ClearDataPathPreviewDto(
    string Name,
    string Path,
    string Kind,
    string CleanupMode,
    string Status,
    bool WasPresent,
    IReadOnlyList<ClearDataPreviewEntryDto> Entries,
    string? Reason = null);

// Identifies a file or directory included in the cleanup preview.
public sealed record ClearDataPreviewEntryDto(
    string Path,
    string Kind);

// Returns per-target effects and the cleanup journal identity.
public sealed record ClearAllDataResultDto(IReadOnlyList<ClearDataPathResultDto> Paths, Guid? OperationId = null);

// Reports observed cleanup effects or rejection for one target.
public sealed record ClearDataPathResultDto(
    string Name,
    string Path,
    bool WasPresent,
    int DeletedEntries,
    string Status = "Cleared",
    string? Reason = null);

// ── Wizard and profile DTOs ──────────────────────────────────────────────────

// Projects a persisted wizard task and its outcome for the UI.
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
    string? JobDefinitionId = null,
    ReviewLease? Review = null);

// Projects an observed task event for activity display.
public sealed record WizardTaskActivityDto(
    int Index,
    DateTimeOffset Timestamp,
    string RelativePath,
    string State,
    string Message,
    string? Side = null,
    string? CompletedSides = null,
    string? FolderPairId = null,
    string? FolderPairDisplayName = null);

// Reports the current phase and observed task progress.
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

// Projects folder-pair preparation phases and endpoint workload for display.
public sealed record RunPreparationProgressDto(
    long MetadataFilesScanned,
    long MetadataBytesScanned,
    long? MetadataFilesExpected = null,
    long? MetadataBytesExpected = null,
    long ContentFilesHashed = 0,
    long ContentBytesHashed = 0,
    long? ContentBytesExpected = null);

// Identifies the two manifests and modes used to build a review plan.
public sealed record PlanRequestDto(
    string LeftManifestPath,
    string RightManifestPath,
    string SyncMode,        // "OneWayLeftToRight" | "OneWayRightToLeft"
    string CompareMode,     // "Fast" | "Checksum"
    string DeletePolicy = "Ignore");

// Returns the plan revision, actions and totals considered by review and admission.
public sealed record PlanResultDto(
    string PlanPath,
    string LeftRoot,
    string RightRoot,
    string SyncMode,
    string CompareMode,
    int TotalActions,
    int CopyNew,
    int CopyOverwrite,
    int Skipped,
    long TotalCopyBytes,
    IReadOnlyList<PlanActionDto> Actions,
    string? PlanRevision = null,
    bool IsInitialTwoWayComparison = false,
    bool AllowsSkip = false);

// Projects an action's path, approval state and source and destination evidence for review.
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
    string? ExpectedDestinationChecksumAlgorithm = null,
    string? ReviewedSourceSide = null,
    bool NeedsResolution = false,
    bool IsTwoWayDirectory = false,
    string? TwoWayChoice = null);

// Binds explicit action choices to the exact plan revision the operator reviewed.
public sealed record PlanApprovalRequestDto(
    string PlanPath,
    IReadOnlyList<PlanActionApprovalDto> Actions,
    string? PlanRevision = null,
    IReadOnlyList<TwoWayChoiceDto>? TwoWayChoices = null);

// Carries a direction choice for a file or a folder in Review.
public sealed record TwoWayChoiceDto(string Path, bool IsFolder, string Choice);

// Associates the operator's decision with a stable action ID.
public sealed record PlanActionApprovalDto(
    string ActionId,
    string Approval);

// Supplies profile and plan inputs for a preflight check.
public sealed record PreflightRequestDto(
    string? ProfilePath,
    string? PlanPath,
    string? FolderPairId = null,
    long? EstimatedDestinationBytes = null,
    string? EstimatedDestinationReason = null);

// Returns preflight observations that the wizard uses to explain or block progression.
public sealed record PreflightResultDto(IReadOnlyList<PreflightIssueDto> Issues);

// Projects a preflight issue with its severity and affected subject.
public sealed record PreflightIssueDto(
    string Severity,    // "Info" | "Warning" | "Error"
    string Code,
    string Message,
    string? Subject);

// Supplies the reviewed plans to assess against available destination capacity.
public sealed record DestinationSpaceCheckRequestDto(
    IReadOnlyList<PlanApprovalRequestDto> Plans);

// Selects the saved definition for a standalone verification and can pin a previously seen identity.
public sealed record DeepVerificationRequestDto(string ProfileName, string? JobDefinitionId = null);

// Returns the verification totals and report handles produced by a wizard task.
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

// Projects a file discrepancy or verification failure into the issue list.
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

// Identifies and versions a saved job definition for listing and selection.
public sealed record ProfileSummaryDto(
    string Name,        // filename without .profile.json
    string Path,
    string Id,
    string DisplayName,
    int FolderPairCount,
    string? Revision = null,
    string? DefinitionId = null);

// Carries the saved job's stable identity, folder pairs and revision through the control boundary.
public sealed record ProfileDto(
    string SchemaVersion,
    string Id,
    string Name,
    IReadOnlyList<FolderPairDto> FolderPairs,
    IReadOnlyList<EndpointDefinitionDto> Endpoints,
    string? Revision = null);

// Carries the roots, roles and synchronization choices for a saved folder pair.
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

// Associates a configured endpoint identity with its machine name.
public sealed record EndpointDefinitionDto(string Id, string MachineName);

// Binds a definition save to the exact revision the editor loaded.
public sealed record SaveProfileRequestDto(string Name, ProfileDto Profile, string? ExpectedRevision = null);

// Returns the server-assigned identity and the revision needed for the next edit.
public sealed record SaveProfileResultDto(string Name, string Path, string Revision, string? DefinitionId = null);
