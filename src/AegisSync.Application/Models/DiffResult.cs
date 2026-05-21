namespace AegisSync.Application;

public sealed record DiffResult(
    CompareMode CompareMode,
    IReadOnlyList<DiffEntry> Entries)
{
    public int CountBy(DiffKind kind) => Entries.Count(e => e.Kind == kind);
}
