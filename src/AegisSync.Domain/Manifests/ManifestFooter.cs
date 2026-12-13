namespace AegisSync.Domain;

// Records scan completion time and counts used to corroborate the discovery records.
public sealed record ManifestFooter
{
    public int TotalFiles { get; init; }
    public int TotalErrors { get; init; }
    // Absent in file-only manifests. Zero explicitly describes a tree with no subdirectories.
    public int? TotalDirectories { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}
