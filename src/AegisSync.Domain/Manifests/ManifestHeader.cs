namespace AegisSync.Domain;

public sealed record ManifestHeader
{
    public string SchemaVersion { get; init; } = "1";
    public string RunId { get; init; } = string.Empty;
    public DateTimeOffset ScannedAt { get; init; }
    public string FolderPairId { get; init; } = string.Empty;
    public string RootPath { get; init; } = string.Empty;
}
