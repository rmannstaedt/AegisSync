namespace AegisSync.Application;

// Keeps comparison mode with the entries used to build a plan or report.
public sealed record DiffResult(
    CompareMode CompareMode,
    IReadOnlyList<DiffEntry> Entries)
{
    public int CountBy(DiffKind kind) => Entries.Count(e => e.Kind == kind);
}
