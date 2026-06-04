namespace AegisSync.Infrastructure.Tests;

public sealed class EndpointWorkArtifactStoreTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly JsonEndpointWorkArtifactStore _store = new();
    private static readonly DateTimeOffset Now = new(2026, 6, 4, 13, 30, 0, TimeSpan.Zero);

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Request_RoundTripsWithOrchestratorAuthorization()
    {
        var trust = new HmacEndpointWorkTrustService("orchestrator", "firebird", "k1", "shared-test-secret");
        var request = trust.Sign(SampleRequest());
        var path = Path.Combine(_dir.Root, EndpointJobLayout.EndpointWorkRequestFileName(request.OperationId.Value));

        await _store.WriteRequestAsync(request, path);
        var read = await _store.ReadRequestAsync(path);

        Assert.Equal("1", read.SchemaVersion);
        Assert.Equal("orchestrator", read.Authorization?.OrchestratorId);
        Assert.Equal(EndpointOperationKind.EnumerateAndHash, read.OperationKind);
        Assert.True(trust.Validate(read).IsAuthorized);
    }

    [Fact]
    public async Task ProgressAndResult_RoundTrip()
    {
        var progress = new EndpointWorkProgress
        {
            OperationId = EndpointOperationId.Parse("op-1"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            Status = EndpointOperationStatus.Running,
            SequenceNumber = 3,
            FilesDiscovered = 20,
            FilesProcessed = 8,
            BytesProcessed = 4096,
            UpdatedAt = Now
        };
        var result = new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse("op-1"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            Status = EndpointOperationStatus.Succeeded,
            CompletedAt = Now,
            ManifestPath = @"C:\EndpointJobs\completed\op-1\manifest.jsonl",
            FileCount = 20,
            TotalBytes = 4096
        };

        var progressPath = Path.Combine(_dir.Root, EndpointJobLayout.EndpointWorkProgressFileName("op-1"));
        var resultPath = Path.Combine(_dir.Root, "result.json");
        await _store.WriteProgressAsync(progress, progressPath);
        await _store.WriteResultAsync(result, resultPath);

        var readProgress = await _store.ReadProgressAsync(progressPath);
        var readResult = await _store.ReadResultAsync(resultPath);

        Assert.Equal(3, readProgress.SequenceNumber);
        Assert.Equal(EndpointOperationStatus.Running, readProgress.Status);
        Assert.Equal(EndpointOperationStatus.Succeeded, readResult.Status);
        Assert.Equal(20, readResult.FileCount);
    }

    [Fact]
    public async Task OwnershipMarker_RoundTrips()
    {
        var marker = new EndpointWorkOwnershipMarker
        {
            Owner = EndpointWorkArtifactOwner.Endpoint,
            OwnerId = "aegis",
            Purpose = "Endpoint work exchange root",
            CreatedAt = Now
        };
        var path = Path.Combine(_dir.Root, "ownership.json");

        await _store.WriteOwnershipMarkerAsync(marker, path);
        var read = await _store.ReadOwnershipMarkerAsync(path);

        Assert.Equal(EndpointWorkArtifactOwner.Endpoint, read.Owner);
        Assert.Equal("aegis", read.OwnerId);
    }

    [Fact]
    public async Task ReadRequest_UnknownSchemaVersion_Throws()
    {
        var path = Path.Combine(_dir.Root, "bad.endpoint-work.json");
        await File.WriteAllTextAsync(path, """
            {
              "schemaVersion": "99",
              "operationId": "op-1",
              "orchestratorId": "orchestrator",
              "endpointId": "firebird",
              "operationKind": "EnumerateAndHash",
              "side": "Left",
              "folderPairId": "pair-1",
              "rootPath": "C:\\Source",
              "requestedAt": "2026-06-04T13:30:00+00:00"
            }
            """);

        await Assert.ThrowsAsync<NotSupportedException>(() => _store.ReadRequestAsync(path));
    }

    [Fact]
    public void HmacTrust_RejectsUnsignedWrongIdentityAndTamperedRequests()
    {
        var trust = new HmacEndpointWorkTrustService("orchestrator", "firebird", "k1", "shared-test-secret");
        var request = SampleRequest();
        var signed = trust.Sign(request);
        var wrongEndpoint = new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-test-secret");
        var tampered = signed with { RootPath = @"C:\OtherSource" };
        var signedSourceTransfer = trust.Sign(SampleSourceTransferRequest());
        var tamperedSourceTransfer = signedSourceTransfer with
        {
            ExpectedLastModifiedUtc = signedSourceTransfer.ExpectedLastModifiedUtc?.AddSeconds(1)
        };
        var signedDestinationFinalize = trust.Sign(SampleDestinationVerifyFinalizeRequest());
        var tamperedDestinationFinalize = signedDestinationFinalize with
        {
            ExpectedDestinationSizeBytes = 100
        };

        Assert.False(trust.Validate(request).IsAuthorized);
        Assert.False(wrongEndpoint.Validate(signed).IsAuthorized);
        Assert.False(trust.Validate(tampered).IsAuthorized);
        Assert.False(trust.Validate(tamperedSourceTransfer).IsAuthorized);
        Assert.False(trust.Validate(tamperedDestinationFinalize).IsAuthorized);
        Assert.True(trust.Validate(signed).IsAuthorized);
    }

    [Fact]
    public async Task ReadyMarkerCompatibility_CurrentProtocolStillRoundTrips()
    {
        var marker = new ReadyMarker
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Operation = ReadyMarkerOperation.CopyNew,
            RelativePath = RelativeFilePath.Parse("file.bin"),
            StagedPayloadPath = @"C:\Staging\file.aegissync-part",
            FinalDestinationPath = @"D:\Final\file.bin",
            ExpectedSizeBytes = 12,
            ExpectedChecksum = "abc",
            WrittenAt = Now
        };
        var path = await new JsonReadyMarkerWriter().WriteAsync(marker, _dir.Root);
        var read = await new JsonReadyMarkerReader().ReadAsync(path);

        Assert.Equal(marker.RunId, read.RunId);
        Assert.Equal(marker.ActionId, read.ActionId);
        Assert.Equal(marker.Operation, read.Operation);
    }

    private static EndpointWorkRequest SampleRequest() => new()
    {
        OperationId = EndpointOperationId.Parse("op-prep-1"),
        OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
        EndpointId = EndpointIdentity.Parse("firebird"),
        OperationKind = EndpointOperationKind.EnumerateAndHash,
        Side = EndpointSide.Left,
        FolderPairId = "pair-1",
        RootPath = @"C:\Source",
        RequestedAt = Now
    };

    private static EndpointWorkRequest SampleSourceTransferRequest() => new()
    {
        OperationId = EndpointOperationId.Parse("op-source-1"),
        OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
        EndpointId = EndpointIdentity.Parse("firebird"),
        OperationKind = EndpointOperationKind.SourceTransfer,
        SourcePath = @"C:\Source\file.bin",
        StagedPayloadPath = @"D:\.aegissync-staging\file.bin",
        ExpectedSizeBytes = 12,
        ExpectedLastModifiedUtc = Now,
        ExpectedChecksum = "abc",
        RequestedAt = Now
    };

    private static EndpointWorkRequest SampleDestinationVerifyFinalizeRequest() => new()
    {
        OperationId = EndpointOperationId.Parse("op-destination-1"),
        OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
        EndpointId = EndpointIdentity.Parse("firebird"),
        OperationKind = EndpointOperationKind.DestinationVerifyFinalize,
        DestinationPath = @"D:\Target\file.bin",
        StagedPayloadPath = @"D:\.aegissync-staging\file.bin",
        ExpectedSizeBytes = 12,
        ExpectedChecksum = "abc",
        FinalizationMode = FinalizationMode.Overwrite,
        ExpectedDestinationSizeBytes = 11,
        ExpectedDestinationLastModifiedUtc = Now.AddMinutes(-1),
        RequestedAt = Now
    };
}
