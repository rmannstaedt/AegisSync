namespace AegisSync.Application;

// Keeps discovery records, path errors and completion evidence together for comparison.
public sealed record ManifestDocument(
    ManifestHeader Header,
    IReadOnlyList<ManifestFileEntry> Entries,
    IReadOnlyList<ManifestErrorEntry> Errors,
    ManifestFooter Footer)
{
    public IReadOnlyList<RelativeFilePath> Directories { get; init; } = [];
}
