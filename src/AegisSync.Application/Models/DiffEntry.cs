namespace AegisSync.Application;

// Associates a comparison outcome with the original metadata for each available side.
public sealed record DiffEntry(
    RelativeFilePath RelativePath,
    DiffKind Kind,
    ManifestFileEntry? Left,
    ManifestFileEntry? Right);
