namespace AegisSync.Application;

public interface IEndpointWorkTrustService
{
    bool RequiresAuthorization { get; }
    EndpointWorkRequest Sign(EndpointWorkRequest request);
    EndpointWorkTrustValidation Validate(EndpointWorkRequest request);
}

public sealed record EndpointWorkTrustValidation(bool IsAuthorized, string? Message)
{
    public static EndpointWorkTrustValidation Authorized { get; } = new(true, null);
    public static EndpointWorkTrustValidation Rejected(string message) => new(false, message);
}

public sealed class UnpairedEndpointWorkTrustService : IEndpointWorkTrustService
{
    public static UnpairedEndpointWorkTrustService Instance { get; } = new();

    private UnpairedEndpointWorkTrustService() { }

    public bool RequiresAuthorization => false;
    public EndpointWorkRequest Sign(EndpointWorkRequest request) => request;
    public EndpointWorkTrustValidation Validate(EndpointWorkRequest request) => EndpointWorkTrustValidation.Authorized;
}

public static class EndpointWorkTrustCanonicalizer
{
    public static string CanonicalizeForSignature(
        EndpointWorkRequest request,
        string orchestratorId,
        string endpointId,
        string keyId,
        string algorithm)
    {
        static string Text(string? value) => value ?? "";
        static string Number(long? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        static string Instant(DateTimeOffset? value) => value?.ToUniversalTime().ToString("O") ?? "";
        static string StringList(IReadOnlyList<string>? values) =>
            values is null ? "" : string.Join("\u001F", values);
        static string Item(EndpointWorkItem item) => string.Join("\u001E",
            Text(item.ActionId),
            Text(item.RelativePath),
            Text(item.SourcePath),
            Text(item.DestinationPath),
            Text(item.StagedPayloadPath),
            Number(item.ExpectedSizeBytes),
            Instant(item.ExpectedLastModifiedUtc),
            Text(item.ExpectedChecksum),
            Text(item.ExpectedChecksumAlgorithm),
            item.FinalizationMode?.ToString() ?? "",
            Number(item.ExpectedDestinationSizeBytes),
            Instant(item.ExpectedDestinationLastModifiedUtc));
        static string Items(IReadOnlyList<EndpointWorkItem>? values) =>
            values is null ? "" : string.Join("\u001F", values.Select(Item));

        return string.Join("\n",
            request.SchemaVersion,
            request.OperationId.Value,
            request.OrchestratorId.Value,
            request.EndpointId.Value,
            request.OperationKind.ToString(),
            request.Side?.ToString() ?? "",
            Text(request.FolderPairId),
            Text(request.RootPath),
            request.AllowMissingAsEmpty ? "true" : "false",
            request.ComputeHash ? "true" : "false",
            StringList(request.HashRelativePaths),
            Text(request.SourcePath),
            Text(request.DestinationPath),
            Text(request.StagedPayloadPath),
            Number(request.ExpectedSizeBytes),
            Instant(request.ExpectedLastModifiedUtc),
            Text(request.ExpectedChecksum),
            Text(request.ExpectedChecksumAlgorithm),
            request.FinalizationMode?.ToString() ?? "",
            Number(request.ExpectedDestinationSizeBytes),
            Instant(request.ExpectedDestinationLastModifiedUtc),
            Items(request.Items),
            request.RequestedAt.ToUniversalTime().ToString("O"),
            Text(orchestratorId),
            Text(endpointId),
            Text(keyId),
            Text(algorithm));
    }
}
