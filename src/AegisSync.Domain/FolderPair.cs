namespace AegisSync.Domain;

public sealed class FolderPair
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool IsEnabled { get; init; } = true;
    public string LeftPath { get; init; } = string.Empty;
    public string RightPath { get; init; } = string.Empty;
    public string? LeftEndpointId { get; init; }    // null = local machine
    public string? RightEndpointId { get; init; }   // null = local machine
    public SyncMode SyncMode { get; init; } = SyncMode.VerifyOnly;
    public CompareMode CompareMode { get; init; } = CompareMode.Fast;
    public VerificationMode VerificationMode { get; init; } = VerificationMode.ModifiedAndNewFilesOnly;
    public DeletePolicy DeletePolicy { get; init; } = DeletePolicy.ReportOnly;
    public ConflictPolicy ConflictPolicy { get; init; } = ConflictPolicy.LeaveUnresolved;
}
