namespace AegisSync.Application;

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

public sealed record DeepVerificationActivity(
    string RelativePath,
    string State,
    string Message,
    DateTimeOffset Timestamp,
    DeepVerificationSide Side = DeepVerificationSide.Both);
