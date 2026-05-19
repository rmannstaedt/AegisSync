namespace AegisSync.Application;

public sealed record FileSystemEntry(
    RelativeFilePath RelativePath,
    string AbsolutePath,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc,
    string? Error = null)
{
    public bool IsError => !string.IsNullOrEmpty(Error);
}
