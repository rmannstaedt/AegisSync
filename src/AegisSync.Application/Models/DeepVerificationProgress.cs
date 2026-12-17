namespace AegisSync.Application;

// Reports compared files and bytes while deep verification runs.
public sealed record DeepVerificationProgress(
    string PairId,
    DeepVerificationSide Side,
    int FilesProcessed,
    int Errors,
    long BytesProcessed,
    string? CurrentPath,
    long? TotalBytesExpected = null,
    int? TotalFilesExpected = null,
    IReadOnlyList<DeepVerificationActivity>? Activities = null);

// Identifies the side and file involved in an observed verification step.
public sealed record DeepVerificationActivity(
    string RelativePath,
    string State,
    string Message,
    DateTimeOffset Timestamp,
    DeepVerificationSide Side = DeepVerificationSide.Both,
    string? FolderPairId = null);
