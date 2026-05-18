namespace AegisSync.Application;

public sealed record FileSystemEntry(
    RelativeFilePath RelativePath,
    string AbsolutePath,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc);
