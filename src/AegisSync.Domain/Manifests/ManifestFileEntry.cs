namespace AegisSync.Domain;

// Records observed path and metadata with optional checksum proof.
public sealed record ManifestFileEntry
{
    public required RelativeFilePath RelativePath { get; init; }
    public long SizeBytes { get; init; }
    public DateTimeOffset LastModifiedUtc { get; init; }
    public string? Checksum { get; init; }
    public string? ChecksumAlgorithm { get; init; }
    public FileStatus Status { get; init; } = FileStatus.Ok;
}
