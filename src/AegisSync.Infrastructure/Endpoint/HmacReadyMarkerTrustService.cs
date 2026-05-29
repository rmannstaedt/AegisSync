namespace AegisSync.Infrastructure;

public sealed class HmacReadyMarkerTrustService : IReadyMarkerTrustService
{
    public const string DefaultAlgorithm = "HMAC-SHA256";

    private readonly string _masterId;
    private readonly string _endpointId;
    private readonly string _keyId;
    private readonly byte[] _key;

    public HmacReadyMarkerTrustService(
        string masterId,
        string endpointId,
        string keyId,
        string sharedSecret)
    {
        if (string.IsNullOrWhiteSpace(masterId)) throw new ArgumentException("Master id is required.", nameof(masterId));
        if (string.IsNullOrWhiteSpace(endpointId)) throw new ArgumentException("Endpoint id is required.", nameof(endpointId));
        if (string.IsNullOrWhiteSpace(keyId)) throw new ArgumentException("Key id is required.", nameof(keyId));
        if (string.IsNullOrWhiteSpace(sharedSecret)) throw new ArgumentException("Pairing key is required.", nameof(sharedSecret));

        _masterId = masterId.Trim();
        _endpointId = endpointId.Trim();
        _keyId = keyId.Trim();
        _key = ParseSecret(sharedSecret);
    }

    public bool RequiresAuthorization => true;

    public ReadyMarker Sign(ReadyMarker marker)
    {
        var signature = ComputeSignature(marker, _masterId, _endpointId, _keyId);
        return marker with
        {
            Authorization = new ReadyMarkerAuthorization
            {
                MasterId = _masterId,
                EndpointId = _endpointId,
                KeyId = _keyId,
                Algorithm = DefaultAlgorithm,
                Signature = signature
            }
        };
    }

    public ReadyMarkerTrustValidation Validate(ReadyMarker marker)
    {
        var auth = marker.Authorization;
        if (auth is null)
            return ReadyMarkerTrustValidation.Rejected("Ready marker is not signed by a trusted master.");
        if (!string.Equals(auth.MasterId, _masterId, StringComparison.Ordinal))
            return ReadyMarkerTrustValidation.Rejected("Ready marker master id is not trusted.");
        if (!string.Equals(auth.EndpointId, _endpointId, StringComparison.Ordinal))
            return ReadyMarkerTrustValidation.Rejected("Ready marker endpoint id does not match this endpoint.");
        if (!string.Equals(auth.KeyId, _keyId, StringComparison.Ordinal))
            return ReadyMarkerTrustValidation.Rejected("Ready marker key id is not trusted.");
        if (!string.Equals(auth.Algorithm, DefaultAlgorithm, StringComparison.OrdinalIgnoreCase))
            return ReadyMarkerTrustValidation.Rejected("Ready marker signature algorithm is not supported.");

        var expected = ComputeSignature(marker, auth.MasterId, auth.EndpointId, auth.KeyId);
        if (!FixedTimeEquals(expected, auth.Signature))
            return ReadyMarkerTrustValidation.Rejected("Ready marker signature is invalid.");

        return ReadyMarkerTrustValidation.Authorized;
    }

    private string ComputeSignature(ReadyMarker marker, string masterId, string endpointId, string keyId)
    {
        var canonical = ReadyMarkerTrustCanonicalizer.CanonicalizeForSignature(
            marker, masterId, endpointId, keyId, DefaultAlgorithm);
        using var hmac = new System.Security.Cryptography.HMACSHA256(_key);
        var bytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToBase64String(bytes);
    }

    private static bool FixedTimeEquals(string expectedBase64, string actualBase64)
    {
        try
        {
            var expected = Convert.FromBase64String(expectedBase64);
            var actual = Convert.FromBase64String(actualBase64);
            return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static byte[] ParseSecret(string sharedSecret)
    {
        const string prefix = "base64:";
        if (sharedSecret.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return Convert.FromBase64String(sharedSecret[prefix.Length..]);

        return Encoding.UTF8.GetBytes(sharedSecret);
    }
}
