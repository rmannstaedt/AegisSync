using AegisSync.Service.Configuration;

namespace AegisSync.Service.Tests;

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
