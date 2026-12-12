namespace AegisSync.Domain;

// Records scan completion time and counts used to corroborate the discovery records.
public sealed record ManifestFooter
{
    public int TotalFiles { get; init; }
    public int TotalErrors { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}
