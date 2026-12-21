namespace AegisSync.Application;

// Live transfers and interrupted preservation use the same local authorization and volume checks.
internal sealed class EndpointPayloadPaths(DestinationStagingRoots roots, IFileSystem files)
{
    public string? DestinationProblem(EndpointWorkRequest request, EndpointWorkItem item, IPathAllowlist policy,
        EndpointPayloadAccess? attempt = null) =>
        !policy.IsAllowed(item.DestinationPath!) ? "Destination path is outside endpoint path policy."
            : StagingProblem(request, item.DestinationPath!, item.StagedPayloadPath!, policy, attempt);

    public string? StagingProblem(EndpointWorkRequest request, string destination, string stage, IPathAllowlist policy,
        EndpointPayloadAccess? attempt = null)
    {
        if (policy.RestrictedModeEnabled && !policy.IsAllowed(stage))
            return "Staged payload is outside endpoint path policy.";
        string ResolveRoot() => DestinationVolumeStagingPaths.ResolveStagingRoot(destination,
            roots.GetConfiguredRoot(request.DestinationEndpointId?.Value), files);
        var root = attempt is null ? ResolveRoot() : attempt.Inspect(destination, ResolveRoot);
        return new PathAllowlist([root]).IsAllowed(stage) ? null
            : $"Staged payload is outside expected staging root '{root}'.";
    }
}
