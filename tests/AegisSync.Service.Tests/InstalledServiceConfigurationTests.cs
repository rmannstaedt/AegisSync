using AegisSync.Service.Configuration;

namespace AegisSync.Service.Tests;

// Validates service identity and mandatory pairing before a role opens its directories.
public sealed class InstalledServiceConfigurationTests
{
    [Theory]
    [InlineData("AegisSync.Endpoint.Firebird", "firebird")]
    [InlineData("AegisSync.Endpoint.Aegis", "aegis")]
    public void AcceptsOnlyTheEndpointBoundToTheService(string serviceName, string endpoint)
    {
        InstalledServiceConfiguration.Validate(serviceName, EndpointConfiguration(endpoint));
        var other = endpoint == "firebird" ? "aegis" : "firebird";
        Assert.Throws<InstalledServiceConfigurationException>(() =>
            InstalledServiceConfiguration.Validate(serviceName, EndpointConfiguration(other)));
    }

    [Theory]
    [InlineData("relative", "valid acceptance key for testing purposes")]
    [InlineData(@"C:\Test\Spool", "")]
    public void RejectsRelativeSpoolsAndUnfilledPairingSettings(string jobs, string key)
    {
        Assert.Throws<InstalledServiceConfigurationException>(() =>
            InstalledServiceConfiguration.Validate("AegisSync.Endpoint.Firebird", EndpointConfiguration("firebird", jobs, key)));
    }

    [Theory]
    [InlineData("AegisSync.Orchestrator", null)]
    [InlineData("AegisSync.Endpoint.Firebird", "firebird")]
    [InlineData("AegisSync.Endpoint.Aegis", "aegis")]
    public void EveryInstalledRoleRequiresPairing(string service, string? endpoint)
    {
        ServiceHostConfig Role(string key) => endpoint is not null ? EndpointConfiguration(endpoint, key: key) : new()
        {
            Role = "orchestrator", OrchestratorId = "acceptance", KeyId = "acceptance", PairingKey = key,
            SubmitFolder = @"C:\Test\submit", JobsRoot = @"C:\Test\jobs", ProfilesFolder = @"C:\Test\profiles",
            ScratchFolder = @"C:\Test\scratch", HttpPort = 12345, OperatorGroup = "Operators",
            EndpointWriterPrincipals = new() { ["firebird"] = "Left", ["aegis"] = "Right" },
            EndpointJobRoots = new() { ["firebird"] = @"C:\Test\left", ["aegis"] = @"C:\Test\right" },
            DestinationStagingRoots = EndpointConfiguration("firebird").DestinationStagingRoots
        };

        Assert.Throws<InstalledServiceConfigurationException>(() => InstalledServiceConfiguration.Validate(service, null));
        Assert.Throws<InstalledServiceConfigurationException>(() => InstalledServiceConfiguration.Validate(service, Role("")));
        InstalledServiceConfiguration.Validate(service, Role("valid acceptance key for testing purposes"));
    }

    private static ServiceHostConfig EndpointConfiguration(
        string endpoint, string jobs = @"C:\Test\Spool", string key = "valid acceptance key for testing purposes") => new()
    {
        Role = "endpoint",
        EndpointId = endpoint,
        Jobs = jobs,
        PairingKey = key,
        OrchestratorId = "acceptance",
        KeyId = "acceptance",
        DestinationStagingRoots = new()
        {
            ["firebird"] = @"\\FIREBIRD\SyncData\.staging",
            ["aegis"] = @"\\AEGIS\SyncData\.staging"
        }
    };
}
