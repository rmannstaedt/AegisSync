namespace AegisSync.Domain;

// Defines the two reviewed roots and synchronization policy associated with a saved job.
public sealed class FolderPair
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool IsEnabled { get; init; } = true;
    public string LeftPath { get; init; } = string.Empty;
    public string RightPath { get; init; } = string.Empty;
    // Managed runs use the configured FIREBIRD and AEGIS roles when these values are omitted.
    public string? LeftEndpointId { get; init; }
    public string? RightEndpointId { get; init; }
    public SyncMode SyncMode { get; init; } = SyncMode.VerifyOnly;
    public CompareMode CompareMode { get; init; } = CompareMode.Fast;
    public VerificationMode VerificationMode { get; init; } = VerificationMode.ModifiedAndNewFilesOnly;
    public DeletePolicy DeletePolicy { get; init; } = DeletePolicy.ReportOnly;
    public ConflictPolicy ConflictPolicy { get; init; } = ConflictPolicy.LeaveUnresolved;

    public string SourcePath => SyncMode.SourceSide() == EndpointSide.Left ? LeftPath : RightPath;
    public string DestinationPath => SyncMode.DestinationSide() == EndpointSide.Right ? RightPath : LeftPath;
}
