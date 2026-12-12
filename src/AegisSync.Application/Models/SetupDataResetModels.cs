namespace AegisSync.Application;

// Binds the selected cleanup targets to the preview the user confirmed.
public sealed record SetupDataResetRequest(IReadOnlyList<SetupDataResetTarget> Targets, string? PreviewRevision = null);

// Identifies an application storage area that can be assessed for cleanup.
public sealed record SetupDataResetTarget(
    string Name,
    string Path,
    SetupDataResetTargetKind Kind);

// Identifies an application-created directory eligible for owned-root cleanup.
public sealed record SetupDataOwnershipMarker(
    string SchemaVersion,
    string Application,
    string Category,
    string Purpose,
    DateTimeOffset CreatedAt)
{
    public const string FileName = ".aegissync-owned-root.json";
    public const string CurrentSchemaVersion = "1";
    public const string ApplicationName = "AegisSync";

    public static SetupDataOwnershipMarker Create(
        SetupDataResetTargetKind kind,
        string purpose,
        DateTimeOffset createdAt) =>
        new(
            CurrentSchemaVersion,
            ApplicationName,
            kind.ToString(),
            purpose,
            createdAt);

    public bool IsValidFor(SetupDataResetTargetKind kind) =>
        string.Equals(SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal) &&
        string.Equals(Application, ApplicationName, StringComparison.Ordinal) &&
        string.Equals(Category, kind.ToString(), StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(Purpose) &&
        CreatedAt != default;
}

// Defines the recognized kinds for setup data reset target.
public enum SetupDataResetTargetKind
{
    SubmitQueue,
    JobsRoot,
    EndpointJobsRoot,
    Profiles,
    WizardScratch,
    DeepVerificationReports
}

// Defines the operating modes for setup data reset cleanup.
public enum SetupDataResetCleanupMode
{
    OwnedRootContents,
    OwnedArtifactsOnly
}

// Defines the lifecycle states for setup data reset path.
public enum SetupDataResetPathStatus
{
    Cleared,
    Missing,
    Skipped,
    Rejected
}

// Defines the lifecycle states for setup data reset preview path.
public enum SetupDataResetPreviewPathStatus
{
    WouldDelete,
    Missing,
    Empty,
    Rejected
}

// Defines the recognized kinds for setup data reset preview item.
public enum SetupDataResetPreviewItemKind
{
    File,
    Directory
}

// Describes the normalized scope and mode evaluated for one cleanup target.
public sealed record SetupDataResetCleanupTarget(
    string Name,
    string Path,
    SetupDataResetTargetKind Kind,
    SetupDataResetCleanupMode Mode);

// Reports actual deletions and any reason a target was skipped or rejected.
public sealed record SetupDataResetCleanupResult(
    bool WasPresent,
    int DeletedEntries,
    SetupDataResetPathStatus Status,
    string? Reason = null);

// Identifies a specific file or directory presented in the cleanup preview.
public sealed record SetupDataResetPreviewItem(
    string Path,
    SetupDataResetPreviewItemKind Kind);

// Captures a previewed object's identity so cleanup can detect replacements.
public sealed record SetupDataResetEntrySnapshot(SetupDataResetPreviewItem Entry, string Identity);

// Carries the approved entries and their captured identities into cleanup.
public sealed record SetupDataResetCleanupPreview(
    bool WasPresent,
    IReadOnlyList<SetupDataResetPreviewItem> Entries,
    SetupDataResetPreviewPathStatus Status,
    string? Reason = null,
    IReadOnlyList<SetupDataResetEntrySnapshot>? Snapshot = null);

// Reports the observed effect of cleanup on one configured storage area.
public sealed record SetupDataResetPathResult(
    string Name,
    string Path,
    SetupDataResetTargetKind Kind,
    SetupDataResetCleanupMode? Mode,
    SetupDataResetPathStatus Status,
    bool WasPresent,
    int DeletedEntries,
    string? Reason = null);

// Returns the reset outcome and any active work that prevented cleanup.
public sealed record SetupDataResetResult(
    string? ErrorCode,
    IReadOnlyList<string> ActiveRunIds,
    IReadOnlyList<string> ActiveWizardTaskIds,
    IReadOnlyList<SetupDataResetPathResult> Paths,
    Guid? OperationId = null)
{
    public bool Succeeded => ErrorCode is null;
}

// Exposes the proposed scope and eligibility of one configured storage area.
public sealed record SetupDataResetPathPreview(
    string Name,
    string Path,
    SetupDataResetTargetKind Kind,
    SetupDataResetCleanupMode? Mode,
    SetupDataResetPreviewPathStatus Status,
    bool WasPresent,
    IReadOnlyList<SetupDataResetPreviewItem> Entries,
    string? Reason = null);

// Returns previewed paths and the revision needed to confirm that exact scope.
public sealed record SetupDataResetPreviewResult(
    string? ErrorCode,
    IReadOnlyList<string> ActiveRunIds,
    IReadOnlyList<string> ActiveWizardTaskIds,
    IReadOnlyList<SetupDataResetPathPreview> Paths,
    string? Revision = null)
{
    public bool Succeeded => ErrorCode is null;
}

// Defines the states for setup data cleanup.
public enum SetupDataCleanupState { InProgress, Completed, Interrupted }

// Journals the approved targets and confirmed results of a cleanup that may be interrupted.
public sealed record SetupDataCleanupAttempt(
    Guid OperationId,
    string PreviewRevision,
    SetupDataCleanupState State,
    IReadOnlyList<string> Scope,
    IReadOnlyList<SetupDataResetPathResult> Results);
