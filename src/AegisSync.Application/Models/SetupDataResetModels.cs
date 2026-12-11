namespace AegisSync.Application;

public sealed record SetupDataResetRequest(IReadOnlyList<SetupDataResetTarget> Targets, string? PreviewRevision = null);

public sealed record SetupDataResetTarget(
    string Name,
    string Path,
    SetupDataResetTargetKind Kind);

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

public enum SetupDataResetTargetKind
{
    SubmitQueue,
    JobsRoot,
    EndpointJobsRoot,
    Profiles,
    WizardScratch,
    DeepVerificationReports
}

public enum SetupDataResetCleanupMode
{
    OwnedRootContents,
    OwnedArtifactsOnly
}

public enum SetupDataResetPathStatus
{
    Cleared,
    Missing,
    Skipped,
    Rejected
}

public enum SetupDataResetPreviewPathStatus
{
    WouldDelete,
    Missing,
    Empty,
    Rejected
}

public enum SetupDataResetPreviewItemKind
{
    File,
    Directory
}

public sealed record SetupDataResetCleanupTarget(
    string Name,
    string Path,
    SetupDataResetTargetKind Kind,
    SetupDataResetCleanupMode Mode);

public sealed record SetupDataResetCleanupResult(
    bool WasPresent,
    int DeletedEntries,
    SetupDataResetPathStatus Status,
    string? Reason = null);

public sealed record SetupDataResetPreviewItem(
    string Path,
    SetupDataResetPreviewItemKind Kind);

public sealed record SetupDataResetEntrySnapshot(SetupDataResetPreviewItem Entry, string Identity);

public sealed record SetupDataResetCleanupPreview(
    bool WasPresent,
    IReadOnlyList<SetupDataResetPreviewItem> Entries,
    SetupDataResetPreviewPathStatus Status,
    string? Reason = null,
    IReadOnlyList<SetupDataResetEntrySnapshot>? Snapshot = null);

public sealed record SetupDataResetPathResult(
    string Name,
    string Path,
    SetupDataResetTargetKind Kind,
    SetupDataResetCleanupMode? Mode,
    SetupDataResetPathStatus Status,
    bool WasPresent,
    int DeletedEntries,
    string? Reason = null);

public sealed record SetupDataResetResult(
    string? ErrorCode,
    IReadOnlyList<string> ActiveRunIds,
    IReadOnlyList<string> ActiveWizardTaskIds,
    IReadOnlyList<SetupDataResetPathResult> Paths,
    Guid? OperationId = null)
{
    public bool Succeeded => ErrorCode is null;
}

public sealed record SetupDataResetPathPreview(
    string Name,
    string Path,
    SetupDataResetTargetKind Kind,
    SetupDataResetCleanupMode? Mode,
    SetupDataResetPreviewPathStatus Status,
    bool WasPresent,
    IReadOnlyList<SetupDataResetPreviewItem> Entries,
    string? Reason = null);

public sealed record SetupDataResetPreviewResult(
    string? ErrorCode,
    IReadOnlyList<string> ActiveRunIds,
    IReadOnlyList<string> ActiveWizardTaskIds,
    IReadOnlyList<SetupDataResetPathPreview> Paths,
    string? Revision = null)
{
    public bool Succeeded => ErrorCode is null;
}

public enum SetupDataCleanupState { InProgress, Completed, Interrupted }

public sealed record SetupDataCleanupAttempt(
    Guid OperationId,
    string PreviewRevision,
    SetupDataCleanupState State,
    IReadOnlyList<string> Scope,
    IReadOnlyList<SetupDataResetPathResult> Results);
