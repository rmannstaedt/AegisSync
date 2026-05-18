namespace AegisSync.Domain;

public sealed record JobMetadata
{
    public required string RunId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public string? ProfileId { get; init; }
    public string SchemaVersion { get; init; } = "1";
}
