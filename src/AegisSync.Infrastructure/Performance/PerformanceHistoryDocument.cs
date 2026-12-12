namespace AegisSync.Infrastructure;

// Serializes historical observations for one workload key.
internal sealed record PerformanceHistoryDocument(
    int SchemaVersion,
    string JobDefinitionName,
    string ProfileId,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<PerformanceHistoryRecord> Records);
