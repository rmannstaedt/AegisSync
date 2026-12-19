namespace AegisSync.Domain;

// Records the run outcome, action evidence and publication revision for later inspection.
public sealed record RunReport
{
    // Reports v7: adds additive performance summary metadata.
    public string SchemaVersion { get; init; } = "7";
    public required string RunId { get; init; }
    public required DateTimeOffset GeneratedAt { get; init; }
    public Guid? CompletionRevision { get; init; }
    public JobStatus? TerminalStatus { get; init; }
    public string? BaselineGeneration { get; init; }
    public string? BaselineFailure { get; init; }
    public string? UnverifiedReason { get; init; }
    public required SyncMode SyncMode { get; init; }
    public required CompareMode CompareMode { get; init; }
    public required string LeftRoot { get; init; }
    public required string RightRoot { get; init; }
    public RunReportTopology? Topology { get; init; }
    public required RunReportSummary Summary { get; init; }
    public RunReportPerformanceSummary? Performance { get; init; }
    public IReadOnlyList<ActionReportEntry> Actions { get; init; } = [];
}

// Names the endpoint roles represented in the run's evidence.
public sealed record RunReportTopology
{
    public required string CoordinatorRole { get; init; }
    public required string ExecutionModel { get; init; }
    public IReadOnlyList<string> SourceEndpointIds { get; init; } = [];
    public IReadOnlyList<string> DestinationEndpointIds { get; init; } = [];
}

// Collects run report totals for callers that need an overview.
public sealed record RunReportSummary
{
    public required int Planned { get; init; }
    public required int Finalized { get; init; }
    public required int Skipped { get; init; }
    public required int Failed { get; init; }
    public required int VerificationFailed { get; init; }
}

// Collects run report performance totals for callers that need an overview.
public sealed record RunReportPerformanceSummary
{
    public required double TotalElapsedSeconds { get; init; }
    public required long CopyBytes { get; init; }
    public required long VerifiedBytes { get; init; }
    public required int FilesCompleted { get; init; }
    public double? AverageCopyThroughputBytesPerSecond { get; init; }
    public double? AverageEndpointVerificationThroughputBytesPerSecond { get; init; }
    public double? AverageActionOverheadSeconds { get; init; }
    public double? AverageFinalizationOverheadSeconds { get; init; }
    public string? EtaConfidenceAtMidpoint { get; init; }
    public RunReportPerformanceHistoricalComparison? HistoricalComparison { get; init; }
    public bool IsAnomalous { get; init; }
}

// Compares observed execution with eligible history for the same workload.
public sealed record RunReportPerformanceHistoricalComparison
{
    public required int PriorSampleCount { get; init; }
    public double? CopyThroughputDeltaPercent { get; init; }
    public double? VerifyThroughputDeltaPercent { get; init; }
    public double? ActionOverheadDeltaPercent { get; init; }
    public double? FinalizationOverheadDeltaPercent { get; init; }
}

// The accepted source digest and receiver identity from the finalization event.
public sealed record TransferProof(string ReceiverOperation, string ActionId, long SizeBytes,
    string Algorithm, string SourceChecksum);

// Carries one action report record for comparison or reporting.
public sealed record ActionReportEntry
{
    public required string ActionId { get; init; }
    public DateTimeOffset? Timestamp { get; init; }
    public required string RelativePath { get; init; }
    public required SyncActionType Type { get; init; }
    public required ActionReason Reason { get; init; }
    public PlanActionApproval Approval { get; init; } = PlanActionApproval.Process;
    public required ActionState FinalState { get; init; }
    public EndpointSide? SourceSide { get; init; }
    public string? Message { get; init; }
    public string? ExpectedChecksum { get; init; }
    public string? ActualChecksum { get; init; }
    public VerifiedCopyRoots? VerifiedCopyRoots { get; init; }
    public TransferProof? TransferProof { get; init; }
    // Reports v2 (Phase 5): populated when the staged executor recorded a failed-payload
    // location in the action's event detail (typically when FinalState is
    // DestinationVerificationFailed).
    public string? FailedPayloadPath { get; init; }
    // Names the endpoint-local restore location when the shell recycled a verified held file.
    public string? MirrorHoldingPath { get; init; }
    public bool MirrorRetainedParent { get; init; }
}
