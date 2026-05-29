namespace AegisSync.Application;

public sealed record ScanSummary(
    int FileCount,
    int ErrorCount,
    long TotalBytes);
