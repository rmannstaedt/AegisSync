namespace AegisSync.Application;

// Signs orchestrator requests and validates trust before an endpoint opens payload paths.
public interface IEndpointWorkTrustService
{
    bool RequiresAuthorization { get; }
    EndpointWorkRequest Sign(EndpointWorkRequest request);
    EndpointWorkTrustValidation Validate(EndpointWorkRequest request);
}

// Records whether a request passed pairing validation and provides the failure reason.
public sealed record EndpointWorkTrustValidation(bool IsAuthorized, string? Message)
{
    public static EndpointWorkTrustValidation Authorized { get; } = new(true, null);
    public static EndpointWorkTrustValidation Rejected(string message) => new(false, message);
}

// Represents an unpaired worker that cannot authorize endpoint requests.
public sealed class UnpairedEndpointWorkTrustService : IEndpointWorkTrustService
{
    public static UnpairedEndpointWorkTrustService Instance { get; } = new();

    private UnpairedEndpointWorkTrustService() { }

    public bool RequiresAuthorization => false;
    public EndpointWorkRequest Sign(EndpointWorkRequest request) => request;
    public EndpointWorkTrustValidation Validate(EndpointWorkRequest request) => EndpointWorkTrustValidation.Authorized;
}

// Maps request fields to the stable representation authenticated by the pairing signature.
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
        static string Frame(IEnumerable<string> values) => string.Concat(values.Select(value =>
            value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + value));
        static string StringList(IReadOnlyList<string>? values) => values is null ? "" : Frame(values);
        static string Item(EndpointWorkItem item) => Frame([
            Text(item.ActionId),
            Text(item.RelativePath),
            item.SourceSide?.ToString() ?? "",
            item.DestinationSide?.ToString() ?? "",
            Text(item.SourcePath),
            Text(item.DestinationPath),
            Text(item.StagedPayloadPath),
            Text(item.SourceProofPath),
            Text(item.SourcePathView?.StagedPayloadPath),
            Text(item.SourcePathView?.DestinationPath),
            Number(item.ExpectedSizeBytes),
            Instant(item.ExpectedLastModifiedUtc),
            Text(item.ExpectedChecksum),
            Text(item.ExpectedChecksumAlgorithm),
            item.FinalizationMode?.ToString() ?? "",
            Number(item.ExpectedDestinationSizeBytes),
            Instant(item.ExpectedDestinationLastModifiedUtc)]) +
            (item.MirrorAction is { } mirrorAction ? Frame([mirrorAction.ToString()]) : "") +
            (item.MetadataOnlyRemoval ? Frame(["metadata-only-removal"]) : "") +
            (item.MatchDestinationByMetadata ? Frame(["match-destination-by-metadata"]) : "") +
            (item.ExpectedDestinationChecksum is { } digest ? Frame(["destination-sha256", digest]) : "");
        static string Items(IReadOnlyList<EndpointWorkItem>? values) =>
            values is null ? "" : Frame(values.Select(Item));

        return Frame([
            request.SchemaVersion,
            request.OperationId.Value,
            request.OrchestratorId.Value,
            request.EndpointId.Value,
            request.OperationKind.ToString(),
            Text(request.RunId),
            request.Side?.ToString() ?? "",
            Text(request.SourceEndpointId?.Value),
            Text(request.DestinationEndpointId?.Value),
            request.SourceSide?.ToString() ?? "",
            request.DestinationSide?.ToString() ?? "",
            Text(request.FolderPairId),
            Text(request.RootPath),
            request.ControlMode?.ToString() ?? "",
            Number(request.ControlRevision),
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
            Text(algorithm)]) + (request.IncludeDirectories ? Frame(["include-directories"]) : "") +
            // Preserve old signatures only for the historical 24-hour default.
            (request.RecoveryHours != AutomaticRecovery.DefaultHours ? Frame(["recovery-hours", Number(request.RecoveryHours)]) : "") +
            (request.Waits != WaitLimits.Defaults ? Frame(["wait-minutes",
                Number(request.Waits.FileLockMinutes), Number(request.Waits.TransferRecordMinutes),
                Number(request.Waits.JobRecordMinutes), Number(request.Waits.PreparationPickupMinutes),
                Number(request.Waits.StalledEndpointMinutes)]) : "") +
            (request.Pauses is { Count: > 0 } pauses
                ? Frame(["pauses", Frame(pauses.Select(p => Frame([Instant(p.Start), Instant(p.End)])))]) : "") +
            (request.TrackSyncRoot ? Frame(["track-sync-root"]) : "") +
            (request.ObserveRootOnly ? Frame(["observe-root-only"]) : "") +
            (request.HashSelectedPathsOnly ? Frame(["hash-selected-paths-only"]) : "") +
            (request.ExpectedSyncRoot is { } root
                ? Frame(["sync-root", root.PhysicalPath, root.VolumeIdentity, root.Present.ToString(), Text(root.DirectoryIdentity)]) : "");
    }
}
