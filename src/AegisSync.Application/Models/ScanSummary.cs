namespace AegisSync.Application;

// Returns observed file, byte and error totals after a manifest write.
public sealed record ScanSummary(
    int FileCount,
    int ErrorCount,
    long TotalBytes);
