namespace AegisSync.Infrastructure;

// Authenticates endpoint requests with the configured orchestrator identity and pairing key.
public sealed class HmacEndpointWorkTrustService : IEndpointWorkTrustService
{
    public const string DefaultAlgorithm = "HMAC-SHA256";

    private readonly string _orchestratorId;
    private readonly string _endpointId;
    private readonly string _keyId;
    private readonly byte[] _key;

    public HmacEndpointWorkTrustService(
        string orchestratorId,
        string endpointId,
        string keyId,
        string sharedSecret)
    {
        if (string.IsNullOrWhiteSpace(orchestratorId)) throw new ArgumentException("Orchestrator id is required.", nameof(orchestratorId));
        if (string.IsNullOrWhiteSpace(endpointId)) throw new ArgumentException("Endpoint id is required.", nameof(endpointId));
        if (string.IsNullOrWhiteSpace(keyId)) throw new ArgumentException("Key id is required.", nameof(keyId));
        if (string.IsNullOrWhiteSpace(sharedSecret)) throw new ArgumentException("Pairing key is required.", nameof(sharedSecret));

        _orchestratorId = orchestratorId.Trim();
        _endpointId = endpointId.Trim();
        _keyId = keyId.Trim();
        _key = ParseSecret(sharedSecret);
    }

    public bool RequiresAuthorization => true;

    public EndpointWorkRequest Sign(EndpointWorkRequest request)
    {
        var endpointId = request.EndpointId.Value;
        var signature = ComputeSignature(request, _orchestratorId, endpointId, _keyId);
        return request with
        {
            Authorization = new EndpointWorkAuthorization
            {
                OrchestratorId = _orchestratorId,
                EndpointId = endpointId,
                KeyId = _keyId,
                Algorithm = DefaultAlgorithm,
                Signature = signature
            }
        };
    }

    public EndpointWorkTrustValidation Validate(EndpointWorkRequest request)
    {
        var auth = request.Authorization;
        if (auth is null)
            return EndpointWorkTrustValidation.Rejected("Endpoint work request is not signed by a trusted orchestrator.");
        if (!string.Equals(auth.OrchestratorId, _orchestratorId, StringComparison.Ordinal))
            return EndpointWorkTrustValidation.Rejected("Endpoint work orchestrator id is not trusted.");
        if (!string.Equals(auth.EndpointId, _endpointId, StringComparison.Ordinal))
            return EndpointWorkTrustValidation.Rejected("Endpoint work endpoint id does not match this endpoint.");
        if (!string.Equals(auth.KeyId, _keyId, StringComparison.Ordinal))
            return EndpointWorkTrustValidation.Rejected("Endpoint work key id is not trusted.");
        if (!string.Equals(auth.Algorithm, DefaultAlgorithm, StringComparison.OrdinalIgnoreCase))
            return EndpointWorkTrustValidation.Rejected("Endpoint work signature algorithm is not supported.");

        var expected = ComputeSignature(request, auth.OrchestratorId, auth.EndpointId, auth.KeyId);
        if (!FixedTimeEquals(expected, auth.Signature))
            return EndpointWorkTrustValidation.Rejected("Endpoint work signature is invalid.");

        return EndpointWorkTrustValidation.Authorized;
    }

    private string ComputeSignature(EndpointWorkRequest request, string orchestratorId, string endpointId, string keyId)
    {
        var canonical = EndpointWorkTrustCanonicalizer.CanonicalizeForSignature(
            request, orchestratorId, endpointId, keyId, DefaultAlgorithm);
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
