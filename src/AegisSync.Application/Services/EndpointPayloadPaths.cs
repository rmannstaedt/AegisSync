namespace AegisSync.Application;

// Live transfers and interrupted preservation use the same local authorization and volume checks.
internal sealed class EndpointPayloadPaths(DestinationStagingRoots roots, IFileSystem files)
{
    public string? DestinationProblem(EndpointWorkRequest request, EndpointWorkItem item, IPathAllowlist policy) =>
        !policy.IsAllowed(item.DestinationPath!) ? "Destination path is outside endpoint path policy."
            : StagingProblem(request, item.DestinationPath!, item.StagedPayloadPath!, policy);

    public string? StagingProblem(EndpointWorkRequest request, string destination, string stage, IPathAllowlist policy)
    {
        if (policy.RestrictedModeEnabled && !policy.IsAllowed(stage))
            return "Staged payload is outside endpoint path policy.";
        var root = DestinationVolumeStagingPaths.ResolveStagingRoot(destination,
            roots.GetConfiguredRoot(request.DestinationEndpointId?.Value), files);
        return new PathAllowlist([root]).IsAllowed(stage) ? null
            : $"Staged payload is outside expected staging root '{root}'.";
    }
}
