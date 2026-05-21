namespace AegisSync.Application;

public sealed record ScanProgress(
    int FilesProcessed,
    int ErrorCount,
    long BytesProcessed,
    string? CurrentPath);
