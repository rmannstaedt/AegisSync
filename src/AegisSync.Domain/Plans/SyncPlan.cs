namespace AegisSync.Domain;

public sealed record SyncPlan
{
    public string SchemaVersion { get; init; } = "1";
    public string RunIdCandidate { get; init; } = string.Empty;
    public string LeftRoot { get; init; } = string.Empty;
    public string RightRoot { get; init; } = string.Empty;
    public SyncMode SyncMode { get; init; } = SyncMode.VerifyOnly;
    public CompareMode CompareMode { get; init; } = CompareMode.Fast;
    public DateTimeOffset GeneratedAt { get; init; }
    public IReadOnlyList<SyncAction> Actions { get; init; } = [];
}
