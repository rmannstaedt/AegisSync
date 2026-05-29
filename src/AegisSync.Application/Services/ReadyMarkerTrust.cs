namespace AegisSync.Application;

public interface IReadyMarkerTrustService
{
    bool RequiresAuthorization { get; }
    ReadyMarker Sign(ReadyMarker marker);
    ReadyMarkerTrustValidation Validate(ReadyMarker marker);
}

public sealed record ReadyMarkerTrustValidation(bool IsAuthorized, string? Message)
{
    public static ReadyMarkerTrustValidation Authorized { get; } = new(true, null);
    public static ReadyMarkerTrustValidation Rejected(string message) => new(false, message);
}

public sealed class UnpairedReadyMarkerTrustService : IReadyMarkerTrustService
{
    public static UnpairedReadyMarkerTrustService Instance { get; } = new();

    private UnpairedReadyMarkerTrustService() { }

    public bool RequiresAuthorization => false;
    public ReadyMarker Sign(ReadyMarker marker) => marker;
    public ReadyMarkerTrustValidation Validate(ReadyMarker marker) => ReadyMarkerTrustValidation.Authorized;
}

public static class ReadyMarkerTrustCanonicalizer
{
    public static string CanonicalizeForSignature(
        ReadyMarker marker,
        string masterId,
        string endpointId,
        string keyId,
        string algorithm)
    {
        static string Text(string? value) => value ?? "";
        static string Time(DateTimeOffset? value) => value?.ToUniversalTime().ToString("O") ?? "";

        return string.Join("\n",
            marker.SchemaVersion,
            marker.RunId,
            marker.ActionId,
            marker.Operation.ToString(),
            marker.RelativePath.Value,
            marker.StagedPayloadPath,
            marker.FinalDestinationPath,
            marker.ExpectedSizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            marker.ExpectedChecksum,
            marker.ExpectedChecksumAlgorithm,
            marker.ExpectedDestinationSizeBytes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            Time(marker.ExpectedDestinationLastModifiedUtc),
            marker.FinalizationMode.ToString(),
            marker.WrittenAt.ToUniversalTime().ToString("O"),
            Text(masterId),
            Text(endpointId),
            Text(keyId),
            Text(algorithm));
    }
}
