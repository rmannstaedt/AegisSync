namespace AegisSync.Domain;

// Records where discovery or hashing could not produce a trustworthy file entry.
public sealed record ManifestErrorEntry
{
    public required RelativeFilePath RelativePath { get; init; }
    public string Error { get; init; } = string.Empty;
}
