namespace AegisSync.Infrastructure;

internal sealed record PerformanceHistoryDocument(
    int SchemaVersion,
    string JobDefinitionName,
    string ProfileId,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<PerformanceHistoryRecord> Records);
