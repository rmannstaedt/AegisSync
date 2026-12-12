namespace AegisSync.Domain;

// Collects pair-level verification evidence and totals for a completed diagnostic run.
public sealed record DeepVerificationReport
{
    public string SchemaVersion { get; init; } = "1";
    public required string RunId { get; init; }
    public required DateTimeOffset GeneratedAt { get; init; }
    public string? ProfileId { get; init; }
    public string? ProfileName { get; init; }
    public required DeepVerificationSummary Summary { get; init; }
    public IReadOnlyList<DeepVerificationPairReport> Pairs { get; init; } = [];
}

// Collects deep verification totals for callers that need an overview.
public sealed record DeepVerificationSummary
{
    public required int PairCount { get; init; }
    public required int Matched { get; init; }
    public required int Mismatched { get; init; }
    public required int OnlyInLeft { get; init; }
    public required int OnlyInRight { get; init; }
    public required int Unstable { get; init; }
    public required int Errors { get; init; }

    public int TotalEntries => Matched + Mismatched + OnlyInLeft + OnlyInRight + Unstable + Errors;
    public int Problems => Mismatched + OnlyInLeft + OnlyInRight + Unstable + Errors;
}

// Preserves observed differences and failures for one verified folder pair.
public sealed record DeepVerificationPairReport
{
    public required string PairId { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public required string LeftRoot { get; init; }
    public required string RightRoot { get; init; }
    public required DeepVerificationSummary Summary { get; init; }
    public IReadOnlyList<DeepVerificationEntry> Entries { get; init; } = [];
}

// Carries one deep verification record for comparison or reporting.
public sealed record DeepVerificationEntry
{
    public required string RelativePath { get; init; }
    public required DeepVerificationStatus Status { get; init; }
    public DeepVerificationSide? Side { get; init; }
    public long? LeftSizeBytes { get; init; }
    public long? RightSizeBytes { get; init; }
    public DateTimeOffset? LeftLastModifiedUtc { get; init; }
    public DateTimeOffset? RightLastModifiedUtc { get; init; }
    public string? LeftChecksum { get; init; }
    public string? RightChecksum { get; init; }
    public string? ChecksumAlgorithm { get; init; }
    public string? Message { get; init; }
}

// Defines the lifecycle states for deep verification.
public enum DeepVerificationStatus
{
    Matched,
    Mismatched,
    OnlyInLeft,
    OnlyInRight,
    Unstable,
    Error
}

// Defines the direction values for deep verification.
public enum DeepVerificationSide
{
    Left,
    Right,
    Both
}
