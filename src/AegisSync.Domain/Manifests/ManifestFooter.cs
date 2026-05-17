namespace AegisSync.Domain;

public sealed record ManifestFooter
{
    public int TotalFiles { get; init; }
    public int TotalErrors { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}
