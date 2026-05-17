namespace AegisSync.Application;

public sealed record FileSystemEntry(
    RelativeFilePath RelativePath,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc);
