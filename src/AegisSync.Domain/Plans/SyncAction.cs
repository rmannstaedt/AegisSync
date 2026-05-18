namespace AegisSync.Domain;

public sealed record SyncAction
{
    public required RelativeFilePath RelativePath { get; init; }
    public required SyncActionType Type { get; init; }
    public required ActionReason Reason { get; init; }

    // Snapshot of the source-side file at plan time. For CopyNew / CopyOverwrite /
    // Verify these describe the file we expect to copy/verify. For Report (right-only),
    // these describe the right-side file being surfaced.
    public long? ExpectedSizeBytes { get; init; }
    public DateTimeOffset? ExpectedLastModifiedUtc { get; init; }
    public string? ExpectedChecksum { get; init; }
    public string? ExpectedChecksumAlgorithm { get; init; }
}
