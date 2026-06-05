namespace AegisSync.Domain.Tests.Endpoint;

public sealed class EndpointWorkProtocolContractsTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 4, 13, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PreparationRequest_ValidatesRequiredFields()
    {
        var request = PreparationRequest().Validate();

        Assert.Equal("1", request.SchemaVersion);
        Assert.Equal(EndpointOperationKind.EnumerateAndHash, request.OperationKind);
        Assert.Equal("orchestrator", request.OrchestratorId.Value);
        Assert.Equal("firebird", request.EndpointId.Value);
        Assert.True(request.AllowMissingAsEmpty);
        Assert.Null(request.SourcePath);
    }

    [Fact]
    public void Request_RejectsUndefinedOperationKind()
    {
        var request = PreparationRequest() with
        {
            OperationKind = (EndpointOperationKind)999
        };

        Assert.Throws<ArgumentOutOfRangeException>((Action)(() => request.Validate()));
    }

    [Fact]
    public void DestinationVerifyFinalizeRequest_RequiresProofFields()
    {
        var request = new EndpointWorkRequest
        {
            OperationId = EndpointOperationId.Parse("op-verify-1"),
            OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
            EndpointId = EndpointIdentity.Parse("aegis"),
            OperationKind = EndpointOperationKind.DestinationVerifyFinalize,
            DestinationPath = @"D:\Final\file.bin",
            StagedPayloadPath = @"D:\.AegisSyncStaging\file.aegissync-part",
            RequestedAt = Now
        };

        var ex = Assert.ThrowsAny<ArgumentException>((Action)(() => request.Validate()));
        Assert.Contains("ExpectedChecksum", ex.Message);
    }

    [Fact]
    public void Progress_UsesMonotonicSequenceAndStatusWithoutStaleTimeout()
    {
        var progress = new EndpointWorkProgress
        {
            OperationId = EndpointOperationId.Parse("op-1"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            Status = EndpointOperationStatus.Running,
            SequenceNumber = 7,
            FilesDiscovered = 10,
            FilesProcessed = 4,
            BytesProcessed = 1024,
            TotalBytesExpected = 2048,
            UpdatedAt = Now
        }.Validate();

        Assert.Equal(7, progress.SequenceNumber);
        Assert.Equal(EndpointOperationStatus.Running, progress.Status);
        Assert.Equal(2048, progress.TotalBytesExpected);
    }

    [Fact]
    public void Result_RequiresTerminalStatus()
    {
        var result = new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse("op-1"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            Status = EndpointOperationStatus.Running,
            CompletedAt = Now
        };

        Assert.Throws<InvalidOperationException>((Action)(() => result.Validate()));
        Assert.Equal(EndpointOperationStatus.Succeeded, (result with
        {
            Status = EndpointOperationStatus.Succeeded
        }).Validate().Status);
    }

    [Fact]
    public void OwnershipMarker_IdentifiesCleanupOwner()
    {
        var marker = new EndpointWorkOwnershipMarker
        {
            Owner = EndpointWorkArtifactOwner.Orchestrator,
            OwnerId = "orchestrator",
            Purpose = "Endpoint work exchange root",
            CreatedAt = Now
        }.Validate();

        Assert.Equal("1", marker.SchemaVersion);
        Assert.Equal(EndpointWorkArtifactOwner.Orchestrator, marker.Owner);
    }

    private static EndpointWorkRequest PreparationRequest() => new()
    {
        OperationId = EndpointOperationId.Parse("op-prep-1"),
        OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
        EndpointId = EndpointIdentity.Parse("firebird"),
        OperationKind = EndpointOperationKind.EnumerateAndHash,
        Side = EndpointSide.Left,
        FolderPairId = "pair-1",
        RootPath = @"C:\Source",
        AllowMissingAsEmpty = true,
        RequestedAt = Now
    };
}
