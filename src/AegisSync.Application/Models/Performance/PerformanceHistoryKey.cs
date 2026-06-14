namespace AegisSync.Application;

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

public sealed record PerformanceHistoryDescription(
    string? SourcePath = null,
    string? DestinationPath = null);
