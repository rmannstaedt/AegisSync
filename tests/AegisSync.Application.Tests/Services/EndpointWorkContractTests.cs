namespace AegisSync.Application.Tests.Services;

// Verifies endpoint work contract behavior against its callers' expectations.
public sealed class EndpointWorkContractTests
{
    [Fact]
    public void RunPreparationRequest_ValidatesRequiredRootCollection()
    {
        var request = new EndpointRunPreparationRequest(
            EndpointOperationId.Parse("op-1"),
            EndpointIdentity.Parse("firebird"),
            EndpointSide.Left,
            Roots: [],
            Hash: true);

        var ex = Assert.Throws<ArgumentException>((Action)(() => request.Validate()));
        Assert.Contains("At least one root is required", ex.Message);
    }

    [Fact]
    public void RunPreparationRequest_RepresentsEndpointLocalEnumerateAndHashWork()
    {
        var request = new EndpointRunPreparationRequest(
            EndpointOperationId.Parse("op-1"),
            EndpointIdentity.Parse("aegis"),
            EndpointSide.Right,
            Roots:
            [
                new EndpointPreparationRoot(
                    "pair-1",
                    @"D:\Destination",
                    @"D:\EndpointJobs\completed\op-1\manifest.jsonl",
                    AllowMissingAsEmpty: true)
            ],
            Hash: true).Validate();

        Assert.Equal(EndpointOperationKind.EnumerateAndHash, request.OperationKind);
        Assert.Equal(EndpointSide.Right, request.Side);
        Assert.True(request.Hash);
        Assert.True(Assert.Single(request.Roots).AllowMissingAsEmpty);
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
