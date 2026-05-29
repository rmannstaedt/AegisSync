namespace AegisSync.Cli.Commands;

internal sealed class ReadyMarkerTrustCommandOptions
{
    public Option<string?> PairingKey { get; } = new("--pairing-key", [])
    {
        Description = "Shared trusted-pair key used to sign/verify ready markers. Prefix with 'base64:' for base64 input."
    };

    public Option<string> MasterId { get; } = new("--master-id", [])
    {
        Description = "Trusted master id for marker signatures.",
        DefaultValueFactory = _ => "master"
    };

    public Option<string> EndpointId { get; } = new("--endpoint-id", [])
    {
        Description = "Endpoint id for marker signatures.",
        DefaultValueFactory = _ => "endpoint"
    };

    public Option<string> KeyId { get; } = new("--key-id", [])
    {
        Description = "Pairing key id for marker signatures.",
        DefaultValueFactory = _ => "default"
    };

    public void AddTo(Command command)
    {
        command.Add(PairingKey);
        command.Add(MasterId);
        command.Add(EndpointId);
        command.Add(KeyId);
    }

    public IReadyMarkerTrustService CreateRequired(ParseResult parseResult)
    {
        var key = parseResult.GetValue(PairingKey);
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("--pairing-key is required for staged master/endpoint work.");

        try
        {
            return new HmacReadyMarkerTrustService(
                parseResult.GetRequiredValue(MasterId),
                parseResult.GetRequiredValue(EndpointId),
                parseResult.GetRequiredValue(KeyId),
                key);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            throw new InvalidOperationException($"Invalid pairing configuration: {ex.Message}", ex);
        }
    }
}
