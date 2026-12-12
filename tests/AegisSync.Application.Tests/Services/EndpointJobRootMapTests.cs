namespace AegisSync.Application.Tests;

// Verifies endpoint job root map behavior against its callers' expectations.
public sealed class EndpointJobRootMapTests
{
    [Fact]
    public void FromAssignments_ParsesEndpointRootsAndSupportsIdentityLookup()
    {
        var map = EndpointJobRootMap.FromAssignments(
        [
            @"firebird=C:\Tmp\AegisSync\FirebirdEndpointJobs",
            @"aegis=C:\Tmp\AegisSync\AegisEndpointJobs"
        ]);

        Assert.Equal(
            @"C:\Tmp\AegisSync\FirebirdEndpointJobs",
            map.GetRequired(EndpointIdentity.Parse("firebird")));
        Assert.Equal(
            @"C:\Tmp\AegisSync\AegisEndpointJobs",
            map.GetRequired(EndpointIdentity.Parse("aegis")));
        Assert.Equal(
            ["aegis", "firebird"],
            map.RootsByEndpointId.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    [Theory]
    [InlineData("firebird")]
    [InlineData("=C:\\Tmp\\AegisSync\\FirebirdEndpointJobs")]
    [InlineData("fire bird=C:\\Tmp\\AegisSync\\FirebirdEndpointJobs")]
    [InlineData("firebird=")]
    public void FromAssignments_InvalidAssignmentsFailClearly(string assignment)
    {
        var ex = Assert.ThrowsAny<ArgumentException>(() =>
            EndpointJobRootMap.FromAssignments([assignment]));

        Assert.Contains("endpoint-job-root", ex.Message);
    }
}
