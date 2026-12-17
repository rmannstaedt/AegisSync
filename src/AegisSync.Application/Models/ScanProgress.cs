namespace AegisSync.Application;

// Carries observed scan counts and work estimates while enumeration continues.
public sealed record ScanProgress(
    int FilesProcessed,
    int ErrorCount,
    long BytesProcessed,
    string? CurrentPath,
    long CurrentItemBytesProcessed = 0,
    long? CurrentItemTotalBytes = null,
    long? TotalBytesExpected = null,
    int? TotalFilesExpected = null,
    string? Stage = null)
{
    public string? FileWait { get; init; }
}
