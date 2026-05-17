namespace AegisSync.Domain;

public sealed record ManifestErrorEntry
{
    public required RelativeFilePath RelativePath { get; init; }
    public string Error { get; init; } = string.Empty;
}
