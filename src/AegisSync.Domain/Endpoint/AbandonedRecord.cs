namespace AegisSync.Domain;

// `abandoned.json` payload. Identity (RunId, ActionId, RelativePath) is duplicated here so a
// reader can understand the record without parsing the moved-with-it marker. See
// docs/AegisSync-ResumeRecoveryDesign.md §4.
public sealed record AbandonedRecord
{
    public string SchemaVersion { get; init; } = "1";
    public required string RunId { get; init; }
    public required string ActionId { get; init; }
    public string? RelativePath { get; init; }
    public required AbandonReason Reason { get; init; }
    public required DateTimeOffset ObservedAt { get; init; }
    public string? OriginalMarkerPath { get; init; }
    public string? OriginalPayloadPath { get; init; }
    public long? ObservedPayloadSizeBytes { get; init; }
    public string? Message { get; init; }
}
