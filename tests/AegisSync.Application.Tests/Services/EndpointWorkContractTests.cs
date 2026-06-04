namespace AegisSync.Application.Tests.Services;

public sealed class EndpointWorkContractTests
{
    [Fact]
    public void PreparationRequest_ValidatesRequiredIdentityRootAndFolderPair()
    {
        var request = new EndpointPreparationRequest(
            EndpointOperationId.Parse("op-1"),
            EndpointIdentity.Parse("firebird"),
            EndpointSide.Left,
            FolderPairId: "",
            RootPath: @"C:\Source",
            Hash: true,
            AllowMissingAsEmpty: false);

        var ex = Assert.Throws<ArgumentException>((Action)(() => request.Validate()));
        Assert.Contains("FolderPairId", ex.Message);
    }

    [Fact]
    public void PreparationRequest_RepresentsEndpointLocalEnumerateAndHashWork()
    {
        var request = new EndpointPreparationRequest(
            EndpointOperationId.Parse("op-1"),
            EndpointIdentity.Parse("aegis"),
            EndpointSide.Right,
            FolderPairId: "pair-1",
            RootPath: @"D:\Destination",
            Hash: true,
            AllowMissingAsEmpty: true).Validate();

        Assert.Equal(EndpointOperationKind.EnumerateAndHash, request.OperationKind);
        Assert.Equal(EndpointSide.Right, request.Side);
        Assert.True(request.Hash);
        Assert.True(request.AllowMissingAsEmpty);
    }

    [Fact]
    public void OperationStatusSnapshot_UsesDomainTransitionRules()
    {
        var operationId = EndpointOperationId.Parse("op-1");
        var endpoint = EndpointIdentity.Parse("aegis");
        var queued = EndpointOperationStatusSnapshot.Queued(
            operationId,
            endpoint,
            EndpointOperationKind.EnumerateAndHash,
            new DateTimeOffset(2026, 6, 4, 12, 0, 0, TimeSpan.Zero));

        var running = queued.TransitionTo(
            EndpointOperationStatus.Running,
            new DateTimeOffset(2026, 6, 4, 12, 1, 0, TimeSpan.Zero));
        var completed = running.TransitionTo(
            EndpointOperationStatus.Succeeded,
            new DateTimeOffset(2026, 6, 4, 12, 2, 0, TimeSpan.Zero));

        Assert.Throws<InvalidOperationException>((Action)(() => completed.TransitionTo(
            EndpointOperationStatus.Running,
            new DateTimeOffset(2026, 6, 4, 12, 3, 0, TimeSpan.Zero))));
    }

    [Fact]
    public void EndpointWorkClient_ExposesOnlySafeOperationSubmissionStatusAndCancellation()
    {
        var methodNames = typeof(IEndpointWorkClient)
            .GetMethods()
            .Select(method => method.Name)
            .Order()
            .ToArray();

        Assert.Equal(
        [
            "CancelOperationAsync",
            "GetOperationStatusAsync",
            "SubmitPreparationAsync"
        ], methodNames);
        Assert.DoesNotContain(methodNames, name => name.Contains("Command", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ManifestImportResult_LinksEndpointArtifactToImportedOrchestratorArtifact()
    {
        var result = new EndpointManifestImportResult(
            EndpointOperationId.Parse("op-1"),
            EndpointIdentity.Parse("aegis"),
            EndpointSide.Right,
            FolderPairId: "pair-1",
            EndpointManifestPath: @"D:\EndpointJobs\completed\manifest.jsonl",
            ImportedManifestPath: @"C:\AegisSync\Scratch\pair-1.right.manifest.jsonl",
            FileCount: 10,
            ErrorCount: 1,
            TotalBytes: 1024);

        Assert.Equal("aegis", result.EndpointId.Value);
        Assert.Equal(EndpointSide.Right, result.Side);
        Assert.Equal(@"D:\EndpointJobs\completed\manifest.jsonl", result.EndpointManifestPath);
        Assert.Equal(@"C:\AegisSync\Scratch\pair-1.right.manifest.jsonl", result.ImportedManifestPath);
    }
}
