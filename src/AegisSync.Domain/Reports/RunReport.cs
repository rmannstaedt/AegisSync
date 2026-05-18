namespace AegisSync.Domain;

public sealed record RunReport
{
    public string SchemaVersion { get; init; } = "1";
    public required string RunId { get; init; }
    public required DateTimeOffset GeneratedAt { get; init; }
    public required SyncMode SyncMode { get; init; }
    public required CompareMode CompareMode { get; init; }
    public required string LeftRoot { get; init; }
    public required string RightRoot { get; init; }
    public required RunReportSummary Summary { get; init; }
    public IReadOnlyList<ActionReportEntry> Actions { get; init; } = [];
}

public sealed record RunReportSummary
{
    public required int Planned { get; init; }
    public required int Finalized { get; init; }
    public required int Skipped { get; init; }
    public required int Failed { get; init; }
    public required int VerificationFailed { get; init; }
    public required int Reported { get; init; }
}

public sealed record ActionReportEntry
{
    public required string ActionId { get; init; }
    public required string RelativePath { get; init; }
    public required SyncActionType Type { get; init; }
    public required ActionReason Reason { get; init; }
    public required ActionState FinalState { get; init; }
    public string? Message { get; init; }
    public string? ExpectedChecksum { get; init; }
    public string? ActualChecksum { get; init; }
    // Reports v2 (Phase 5): populated when the staged executor recorded a failed-payload
    // location in the action's event detail (typically when FinalState is
    // DestinationVerificationFailed).
    public string? FailedPayloadPath { get; init; }
}
