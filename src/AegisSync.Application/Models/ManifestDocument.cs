namespace AegisSync.Application;

public sealed record ManifestDocument(
    ManifestHeader Header,
    IReadOnlyList<ManifestFileEntry> Entries,
    IReadOnlyList<ManifestErrorEntry> Errors,
    ManifestFooter Footer);
