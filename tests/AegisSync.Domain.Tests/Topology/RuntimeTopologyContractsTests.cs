namespace AegisSync.Domain.Tests.Topology;

// Checks artifact identity validation and allowed runtime operations.
public sealed class RuntimeTopologyContractsTests
{
    [Theory]
    [InlineData("firebird-orchestrator")]
    [InlineData("aegis.endpoint")]
    [InlineData("endpoint_1")]
    public void Identities_ParseSafeArtifactIdentityValues(string value)
    {
        Assert.Equal(value, OrchestratorIdentity.Parse($" {value} ").Value);
        Assert.Equal(value, EndpointIdentity.Parse($" {value} ").Value);
        Assert.Equal(value, EndpointOperationId.Parse($" {value} ").Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("folder/name")]
    [InlineData(@"folder\name")]
    [InlineData("name:stream")]
    public void Identities_RejectUnsafeArtifactIdentityValues(string value)
    {
        Assert.ThrowsAny<ArgumentException>(() => OrchestratorIdentity.Parse(value));
        Assert.ThrowsAny<ArgumentException>(() => EndpointIdentity.Parse(value));
        Assert.ThrowsAny<ArgumentException>(() => EndpointOperationId.Parse(value));
    }

    [Fact]
    public void EndpointOperationKind_ContainsOnlyEnumeratedSafeOperations()
    {
        var names = Enum.GetNames<EndpointOperationKind>();

        Assert.Equal(
        [
            "FileStats",
            "EnumerateAndHash",
            "SourceTransfer",
            "SourceTransferBatch",
            "DestinationVerifyFinalize",
            "DestinationVerifyFinalizeBatch",
            "CancelOperation",
            "MirrorSourceCheck",
            "MirrorDestinationApply"
        ], names);
        Assert.DoesNotContain(names, name => name.Contains("Command", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(EndpointSide.Left)]
    [InlineData(EndpointSide.Right)]
    public void MirrorRequest_BindsRemovalToTheReceivingEndpointAndRequiresARelativePath(EndpointSide sourceSide)
    {
        var source = ManagedEndpointRoles.ForSide(sourceSide);
        var destination = ManagedEndpointRoles.ForSide(sourceSide.Opposite());
        var item = new EndpointWorkItem
        {
            ActionId = "act-1", RelativePath = "extra.txt", MirrorAction = SyncActionType.Delete,
            SourceSide = sourceSide, DestinationSide = sourceSide.Opposite(),
            ExpectedDestinationSizeBytes = 1, ExpectedDestinationLastModifiedUtc = DateTimeOffset.UtcNow,
            ExpectedChecksum = new string('a', 64)
        };
        var request = new EndpointWorkRequest
        {
            OperationId = EndpointOperationId.Parse("run-1-mirror-destination"), RunId = "run-1",
            OperationKind = EndpointOperationKind.MirrorDestinationApply,
            OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
            SourceEndpointId = source, DestinationEndpointId = destination,
            EndpointId = destination, RootPath = @"C:\Mirror", Items = [item],
            RequestedAt = DateTimeOffset.UtcNow
        };
        Assert.Same(request, request.Validate());
        Assert.Throws<ArgumentException>(() => (request with { EndpointId = source }).Validate());
        Assert.Throws<ArgumentException>(() => (request with
        {
            Items = [item with { SourceSide = item.DestinationSide, DestinationSide = item.SourceSide }]
        }).Validate());
        Assert.Throws<ArgumentException>(() => (request with { Items = [item with { RelativePath = "../unapproved.txt" }] }).Validate());
        Assert.Throws<ArgumentException>(() => (request with { Items = [item with { ExpectedChecksum = null }] }).Validate());
        var removal = item with { MetadataOnlyRemoval = true, ExpectedChecksum = null };
        (request with { Items = [removal] }).Validate();
        Assert.Throws<ArgumentException>(() => (request with { Items = [removal with { ExpectedDestinationSizeBytes = null }] }).Validate());
        Assert.Throws<ArgumentException>(() => (request with { Items = [removal with { ExpectedDestinationLastModifiedUtc = null }] }).Validate());
        Assert.Throws<ArgumentException>(() => (request with { Items = [item with { MetadataOnlyRemoval = true }] }).Validate());
        Assert.Throws<ArgumentException>(() => (request with { Items = [removal with { MirrorAction = SyncActionType.CreateDirectory }] }).Validate());
    }

    [Fact]
    public void EndpointOperationStatusRules_AllowForwardProgressAndBlockTerminalRestart()
    {
        Assert.True(EndpointOperationStatusRules.CanTransition(EndpointOperationStatus.Queued, EndpointOperationStatus.Running));
        Assert.True(EndpointOperationStatusRules.CanTransition(EndpointOperationStatus.Running, EndpointOperationStatus.Succeeded));
        Assert.True(EndpointOperationStatusRules.CanTransition(EndpointOperationStatus.Running, EndpointOperationStatus.Failed));
        Assert.True(EndpointOperationStatusRules.CanTransition(EndpointOperationStatus.Running, EndpointOperationStatus.Cancelled));
        Assert.True(EndpointOperationStatusRules.CanTransition(EndpointOperationStatus.Running, EndpointOperationStatus.Rejected));

        Assert.False(EndpointOperationStatusRules.CanTransition(EndpointOperationStatus.Succeeded, EndpointOperationStatus.Running));
        Assert.False(EndpointOperationStatusRules.CanTransition(EndpointOperationStatus.Failed, EndpointOperationStatus.Running));
        Assert.False(EndpointOperationStatusRules.CanTransition(EndpointOperationStatus.Cancelled, EndpointOperationStatus.Running));
        Assert.False(EndpointOperationStatusRules.CanTransition(EndpointOperationStatus.Rejected, EndpointOperationStatus.Running));
    }

    [Fact]
    public void EndpointAvailability_FailsClosedForUnavailableFailedOrUntrustedEndpoints()
    {
        var endpoint = EndpointIdentity.Parse("aegis");
        var available = EndpointAvailability.Available(endpoint);
        var unavailable = EndpointAvailability.Unavailable(endpoint, "Endpoint service did not respond.");
        var failed = EndpointAvailability.ExplicitFailure(endpoint, "Endpoint returned failure.json.");
        var untrusted = EndpointAvailability.InvalidOrUntrustedResponse(endpoint, "Endpoint result signature was invalid.");

        Assert.True(available.CanAcceptWork);
        Assert.False(unavailable.CanAcceptWork);
        Assert.False(failed.CanAcceptWork);
        Assert.False(untrusted.CanAcceptWork);
        Assert.Equal(EndpointFailureKind.EndpointUnavailable, unavailable.Failure?.Kind);
        Assert.Equal(EndpointFailureKind.EndpointReturnedError, failed.Failure?.Kind);
        Assert.Equal(EndpointFailureKind.InvalidOrUntrustedResponse, untrusted.Failure?.Kind);
    }
}
