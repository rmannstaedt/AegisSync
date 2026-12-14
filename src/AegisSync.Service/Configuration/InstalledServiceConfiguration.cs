namespace AegisSync.Service.Configuration;

// Validates the role and paths before an installed host can touch its work directories.
internal static class InstalledServiceConfiguration
{
    public static void Validate(string serviceName, ServiceHostConfig? config)
    {
        if (config is null)
            throw new InstalledServiceConfigurationException("The selected role configuration is missing.");

        var (role, endpoint) = serviceName switch
        {
            "AegisSync.Orchestrator" => ("orchestrator", (string?)null),
            "AegisSync.Endpoint.Firebird" => ("endpoint", "firebird"),
            "AegisSync.Endpoint.Aegis" => ("endpoint", "aegis"),
            _ => throw new InstalledServiceConfigurationException("The registered service name is unrecognized.")
        };
        if (!string.Equals(config.Role, role, StringComparison.OrdinalIgnoreCase) ||
            (endpoint is not null && !string.Equals(config.EndpointId, endpoint, StringComparison.OrdinalIgnoreCase)))
            throw new InstalledServiceConfigurationException("The configuration role does not match the registered service.");

        if (string.IsNullOrWhiteSpace(config.PairingKey) || config.PairingKey.Length < 32 ||
            string.IsNullOrWhiteSpace(config.OrchestratorId) || string.IsNullOrWhiteSpace(config.KeyId))
            throw new InstalledServiceConfigurationException("Set OrchestratorId, KeyId and a pairing key of at least 32 characters.");

        RequireBothEndpointPaths(config.DestinationStagingRoots, "DestinationStagingRoots");
        if (endpoint is null)
        {
            RequirePath(config.SubmitFolder, "SubmitFolder");
            RequirePath(config.JobsRoot, "JobsRoot");
            RequirePath(config.ProfilesFolder, "ProfilesFolder");
            RequirePath(config.ScratchFolder, "ScratchFolder");
            RequireBothEndpointPaths(config.EndpointJobRoots, "EndpointJobRoots");
            if (config.HttpPort is not (> 0 and <= 65535) ||
                string.IsNullOrWhiteSpace(config.OperatorGroup) ||
                !HasPrincipal(config.EndpointWriterPrincipals, "firebird") ||
                !HasPrincipal(config.EndpointWriterPrincipals, "aegis"))
                throw new InstalledServiceConfigurationException("Set HttpPort, OperatorGroup and both EndpointWriterPrincipals.");
        }
        else
        {
            RequirePath(config.Jobs, "Jobs");
            if (config.EndpointJobRoots is { Count: > 0 })
                throw new InstalledServiceConfigurationException("An installed endpoint owns one Jobs path.");
            foreach (var root in config.Allowlist ?? [])
                RequirePath(root, "Allowlist");
        }
    }

    private static void RequireBothEndpointPaths(IReadOnlyDictionary<string, string>? paths, string field)
    {
        RequirePath(paths?.GetValueOrDefault("firebird"), $"{field}.firebird");
        RequirePath(paths?.GetValueOrDefault("aegis"), $"{field}.aegis");
    }

    private static void RequirePath(string? path, string field)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InstalledServiceConfigurationException($"Set {field} to a fully qualified drive or UNC path.");
    }

    private static bool HasPrincipal(IReadOnlyDictionary<string, string>? principals, string endpoint) =>
        !string.IsNullOrWhiteSpace(principals?.GetValueOrDefault(endpoint));
}

internal sealed class InstalledServiceConfigurationException(string message) : InvalidOperationException(message);
