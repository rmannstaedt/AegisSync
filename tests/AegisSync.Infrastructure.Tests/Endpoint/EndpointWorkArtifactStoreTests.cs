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
        Assert.True(read.AllowMissingAsEmpty);
        Assert.True(trust.Validate(read).IsAuthorized);
    }

    [Fact]
    public async Task Request_RoundTripsHashIntentAndRejectsHashIntentTampering()
    {
        var trust = new HmacEndpointWorkTrustService("orchestrator", "firebird", "k1", "shared-test-secret");
        var request = trust.Sign(SampleRequest() with
        {
            ComputeHash = false,
            HashRelativePaths = ["folder/a.txt", "folder/b.txt"]
        });
        var path = Path.Combine(_dir.Root, EndpointJobLayout.EndpointWorkRequestFileName(request.OperationId.Value));

        await _store.WriteRequestAsync(request, path);
        var read = await _store.ReadRequestAsync(path);

        Assert.False(read.ComputeHash);
        Assert.Equal(["folder/a.txt", "folder/b.txt"], read.HashRelativePaths);
        Assert.True(trust.Validate(read).IsAuthorized);
        Assert.False(trust.Validate(read with { ComputeHash = true }).IsAuthorized);
        Assert.False(trust.Validate(read with { HashRelativePaths = ["folder/a.txt"] }).IsAuthorized);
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
            TotalBytesExpected = 8192,
            Items =
            [
                new EndpointWorkResultItem
                {
                    ActionId = "act-0001",
                    RelativePath = "a.bin",
                    Status = EndpointOperationStatus.Succeeded,
                    StagedPayloadPath = @"E:\.aegissync\incoming\a.bin",
                    DestinationPath = @"E:\Right\a.bin",
                    ExpectedChecksum = "expected-item-hash",
                    ActualChecksum = "actual-item-hash",
                    ChecksumAlgorithm = "SHA-256",
                    FinalSizeBytes = 4096
                }
            ],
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
            TotalBytes = 4096,
            ExpectedChecksum = "expected-hash",
            ActualChecksum = "actual-hash",
            ChecksumAlgorithm = "SHA-256"
        };

        var progressPath = Path.Combine(_dir.Root, EndpointJobLayout.EndpointWorkProgressFileName("op-1"));
        var resultPath = Path.Combine(_dir.Root, "result.json");
        await _store.WriteProgressAsync(progress, progressPath);
        await _store.WriteResultAsync(result, resultPath);

        var readProgress = await _store.ReadProgressAsync(progressPath);
        var readResult = await _store.ReadResultAsync(resultPath);

        Assert.Equal(3, readProgress.SequenceNumber);
        Assert.Equal(EndpointOperationStatus.Running, readProgress.Status);
        Assert.Equal(8192, readProgress.TotalBytesExpected);
        Assert.NotNull(readProgress.Items);
        var progressItem = Assert.Single(readProgress.Items);
        Assert.Equal("act-0001", progressItem.ActionId);
        Assert.Equal("actual-item-hash", progressItem.ActualChecksum);
        Assert.Equal(4096, progressItem.FinalSizeBytes);
        Assert.Equal(EndpointOperationStatus.Succeeded, readResult.Status);
        Assert.Equal(20, readResult.FileCount);
        Assert.Equal("expected-hash", readResult.ExpectedChecksum);
        Assert.Equal("actual-hash", readResult.ActualChecksum);
        Assert.Equal("SHA-256", readResult.ChecksumAlgorithm);
    }

    [Fact]
    public async Task ReadActivityAsync_AllowsConcurrentAppendHandle()
    {
        var path = Path.Combine(_dir.Root, "op-1.endpoint-activity.jsonl");
        var first = new EndpointWorkActivity
        {
            OperationId = EndpointOperationId.Parse("op-1"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            SequenceNumber = 1,
            RelativePath = "a.txt",
            State = "Hashing",
            Timestamp = Now
        };
        await _store.AppendActivityAsync(first, path);

        await using var appendHandle = new FileStream(
            path,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);

        var rows = await _store.ReadActivityAsync(path, afterSequenceNumber: 0);

        var row = Assert.Single(rows);
        Assert.Equal("a.txt", row.RelativePath);
        Assert.Equal("Hashing", row.State);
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
        var tamperedMissingPolicy = signed with { AllowMissingAsEmpty = false };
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
        var signedBatch = trust.Sign(SampleSourceTransferBatchRequest());
        var tamperedBatch = signedBatch with
        {
            Items =
            [
                signedBatch.Items![0] with
                {
                    StagedPayloadPath = @"D:\.aegissync-staging\tampered.bin"
                }
            ]
        };

        Assert.False(trust.Validate(request).IsAuthorized);
        Assert.False(wrongEndpoint.Validate(signed).IsAuthorized);
        Assert.False(trust.Validate(tampered).IsAuthorized);
        Assert.False(trust.Validate(tamperedMissingPolicy).IsAuthorized);
        Assert.False(trust.Validate(tamperedSourceTransfer).IsAuthorized);
        Assert.False(trust.Validate(tamperedDestinationFinalize).IsAuthorized);
        Assert.False(trust.Validate(tamperedBatch).IsAuthorized);
        Assert.True(trust.Validate(signed).IsAuthorized);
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
        AllowMissingAsEmpty = true,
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
        ExpectedLastModifiedUtc = Now,
        ExpectedChecksum = "abc",
        FinalizationMode = FinalizationMode.Overwrite,
        ExpectedDestinationSizeBytes = 11,
        ExpectedDestinationLastModifiedUtc = Now.AddMinutes(-1),
        RequestedAt = Now
    };

    private static EndpointWorkRequest SampleSourceTransferBatchRequest() => new()
    {
        OperationId = EndpointOperationId.Parse("op-source-batch-1"),
        OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
        EndpointId = EndpointIdentity.Parse("firebird"),
        OperationKind = EndpointOperationKind.SourceTransferBatch,
        RequestedAt = Now,
        Items =
        [
            new EndpointWorkItem
            {
                ActionId = "act-0001",
                RelativePath = "file.bin",
                SourcePath = @"C:\Source\file.bin",
                DestinationPath = @"D:\Target\file.bin",
                StagedPayloadPath = @"D:\.aegissync-staging\file.bin",
                ExpectedSizeBytes = 12,
                ExpectedLastModifiedUtc = Now,
                ExpectedChecksum = "abc",
                ExpectedChecksumAlgorithm = "SHA-256",
                FinalizationMode = FinalizationMode.CreateNew
            }
        ]
    };
}
