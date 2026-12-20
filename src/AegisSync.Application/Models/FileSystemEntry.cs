namespace AegisSync.Application;

// Represents discovered file metadata or an explicit error for an unreadable path.
public sealed record FileSystemEntry(
    RelativeFilePath RelativePath,
    string AbsolutePath,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc,
    string? Error = null,
    bool IsDirectory = false,
    bool Locked = false)
{
    public bool IsError => !string.IsNullOrEmpty(Error);
}
