namespace AegisSync.Application;

public sealed record DiffEntry(
    RelativeFilePath RelativePath,
    DiffKind Kind,
    ManifestFileEntry? Left,
    ManifestFileEntry? Right);
