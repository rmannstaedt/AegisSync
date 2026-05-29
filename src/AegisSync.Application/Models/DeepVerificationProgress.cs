namespace AegisSync.Application;

public sealed record DeepVerificationProgress(
    string PairId,
    DeepVerificationSide Side,
    int FilesProcessed,
    int Errors,
    long BytesProcessed,
    string? CurrentPath);
