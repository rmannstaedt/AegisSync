namespace AegisSync.Application;

public sealed record ScanProgress(
    int FilesProcessed,
    int ErrorCount,
    long BytesProcessed,
    string? CurrentPath,
    long CurrentItemBytesProcessed = 0,
    long? CurrentItemTotalBytes = null,
    long? TotalBytesExpected = null,
    int? TotalFilesExpected = null,
    string? Stage = null);
