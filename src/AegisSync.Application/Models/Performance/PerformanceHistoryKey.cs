namespace AegisSync.Application;

// Keeps historical samples scoped to comparable endpoints and workloads.
public sealed record PerformanceHistoryKey(
    string ProfileId,
    string FolderPairId,
    string SyncDirection,
    string? SourceEndpointId,
    string? DestinationEndpointId,
    string SourceRootIdentity,
    string DestinationRootIdentity,
    string HashAlgorithm,
    string TransferMode);

// Carries display labels for the workload represented by a history key.
public sealed record PerformanceHistoryDescription(
    string? SourcePath = null,
    string? DestinationPath = null);
