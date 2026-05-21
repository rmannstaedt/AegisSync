namespace AegisSync.Domain;

// SR-STAGE-005/006: written via temp file + atomic rename. Endpoints only process *.ready.json
// markers; never raw *.aegissync-part payloads.
//
// The operation set is intentionally closed (CopyNew, CopyOverwrite) — no arbitrary command surface
// (SR-ENDPOINT-001).
public sealed record ReadyMarker
{
    public string SchemaVersion { get; init; } = "1";
    public required string RunId { get; init; }
    public required string ActionId { get; init; }
    public required ReadyMarkerOperation Operation { get; init; }
    public required RelativeFilePath RelativePath { get; init; }
    public required string StagedPayloadPath { get; init; }
    public required string FinalDestinationPath { get; init; }
    public required long ExpectedSizeBytes { get; init; }
    public required string ExpectedChecksum { get; init; }
    public string ExpectedChecksumAlgorithm { get; init; } = "SHA-256";
    public long? ExpectedDestinationSizeBytes { get; init; }
    public DateTimeOffset? ExpectedDestinationLastModifiedUtc { get; init; }
    public FinalizationMode FinalizationMode { get; init; } = FinalizationMode.CreateNew;
    public DateTimeOffset WrittenAt { get; init; }
    public ReadyMarkerAuthorization? Authorization { get; init; }
}

public sealed record ReadyMarkerAuthorization
{
    public required string MasterId { get; init; }
    public required string EndpointId { get; init; }
    public required string KeyId { get; init; }
    public string Algorithm { get; init; } = "HMAC-SHA256";
    public required string Signature { get; init; }
}

public enum ReadyMarkerOperation
{
    CopyNew,
    CopyOverwrite
}
