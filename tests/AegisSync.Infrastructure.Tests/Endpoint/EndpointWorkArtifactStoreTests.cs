namespace AegisSync.Infrastructure.Tests;

// Verifies endpoint work artifact store behavior against its callers' expectations.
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

        Assert.Equal(EndpointWorkRequest.CurrentSchemaVersion, read.SchemaVersion);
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
    public async Task SourceTransferBatch_RoundTripsRowLocalDirection()
    {
        var trust = new HmacEndpointWorkTrustService("orchestrator", "firebird", "k1", "shared-test-secret");
        var request = trust.Sign(SampleSourceTransferBatchRequest() with
        {
            Items =
            [
                SampleSourceTransferBatchRequest().Items![0] with
                {
                    SourceSide = EndpointSide.Right,
                    DestinationSide = EndpointSide.Left
                }
            ]
        });
        var path = Path.Combine(_dir.Root, EndpointJobLayout.EndpointWorkRequestFileName(request.OperationId.Value));

        await _store.WriteRequestAsync(request, path);
        var read = await _store.ReadRequestAsync(path);

        var item = Assert.Single(read.Items!);
        Assert.Equal(EndpointSide.Right, item.SourceSide);
        Assert.Equal(EndpointSide.Left, item.DestinationSide);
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
    public async Task ItemState_RoundTripsAndEnumeratesFromWorkingDirectory()
    {
        var working = EndpointJobLayout.Working(_dir.Root);
        var firstPath = EndpointJobLayout.EndpointWorkItemStatePath(_dir.Root, "op-source", "act-0001");
        var secondPath = EndpointJobLayout.EndpointWorkItemStatePath(_dir.Root, "op-source", "act-0002");
        var first = ItemState("act-0001") with
        {
            Status = EndpointWorkItemStatus.PayloadStaged,
            SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(_dir.Root, "op-source", "act-0001"),
            StagedPayloadPath = @"H:\.AegisSyncStaging\a.bin",
            FinalDestinationPath = @"H:\Right\a.bin",
            ExpectedChecksum = "abc",
            ActualChecksum = "abc",
            ChecksumAlgorithm = "SHA-256",
            FinalSizeBytes = 12
        };
        var second = ItemState("act-0002") with
        {
            Status = EndpointWorkItemStatus.Failed,
            AttemptCount = 3,
            LastFailureKind = EndpointFailureKind.EndpointReturnedError,
            LastFailureMessage = "Copy failed."
        };

        Assert.Null(await _store.TryReadItemStateAsync(firstPath));
        Assert.Empty(await _store.ReadItemStatesAsync(working));

        await _store.WriteItemStateAsync(first, firstPath);
        await _store.WriteItemStateAsync(second, secondPath);
        await _store.WriteItemStateAsync(first with
        {
            Status = EndpointWorkItemStatus.StagingPayload,
            AttemptCount = 1,
            UpdatedAt = Now.AddSeconds(1)
        }, firstPath);

        var read = await _store.TryReadItemStateAsync(firstPath);
        var all = await _store.ReadItemStatesAsync(working);

        Assert.NotNull(read);
        Assert.Equal(EndpointWorkItemStatus.StagingPayload, read.Status);
        Assert.Equal(1, read.AttemptCount);
        Assert.Equal(EndpointSide.Left, read.SourceSide);
        Assert.Equal(EndpointSide.Right, read.DestinationSide);
        Assert.Equal("abc", read.ActualChecksum);
        Assert.False(File.Exists(firstPath + ".tmp"));
        Assert.Equal(["act-0001", "act-0002"], all.Select(state => state.ActionId).ToArray());
        Assert.Equal(3, all.Single(state => state.ActionId == "act-0002").AttemptCount);
    }

    [Fact]
    public async Task ItemState_RoundTripsDurableStorageRetry()
    {
        var path = EndpointJobLayout.EndpointWorkItemStatePath(_dir.Root, "op-source", "act-0001");
        var waiting = ItemState("act-0001") with
        {
            Status = EndpointWorkItemStatus.WaitingForStorage,
            StorageRetryCount = 2,
            RetryAfterUtc = Now.AddSeconds(2),
            LastFailureKind = EndpointFailureKind.EndpointUnavailable
        };
        await _store.WriteItemStateAsync(waiting, path);

        Assert.Equal(waiting, await new JsonEndpointWorkArtifactStore().TryReadItemStateAsync(path));
    }

    [Fact]
    public async Task ItemState_CanReplaceJsonWhileReaderHasPreviousStateOpen()
    {
        var path = EndpointJobLayout.EndpointWorkItemStatePath(_dir.Root, "op-source", "act-0001");
        var initial = ItemState("act-0001");
        await _store.WriteItemStateAsync(initial, path);
        await using var oldReader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        await _store.WriteItemStateAsync(initial with
        {
            Status = EndpointWorkItemStatus.StagingPayload,
            UpdatedAt = Now.AddSeconds(1)
        }, path);

        using var oldDocument = await System.Text.Json.JsonDocument.ParseAsync(oldReader);
        Assert.Equal("Queued", oldDocument.RootElement.GetProperty("status").GetString());
        var updated = await _store.TryReadItemStateAsync(path);
        Assert.NotNull(updated);
        Assert.Equal(EndpointWorkItemStatus.StagingPayload, updated.Status);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task SourceProof_RoundTripsWithRowLocalDirection()
    {
        var path = EndpointJobLayout.EndpointSourceProofPath(_dir.Root, "op-source", "act-0001");
        var proof = SourceProof() with
        {
            SourceSide = EndpointSide.Right,
            DestinationSide = EndpointSide.Left
        };

        Assert.Null(await _store.TryReadSourceProofAsync(path));

        await _store.WriteSourceProofAsync(proof, path);
        var read = await _store.TryReadSourceProofAsync(path);

        Assert.NotNull(read);
        Assert.Equal(EndpointSide.Right, read.SourceSide);
        Assert.Equal(EndpointSide.Left, read.DestinationSide);
        Assert.Equal("firebird", read.SourceEndpointId.Value);
        Assert.Equal("aegis", read.DestinationEndpointId.Value);
        Assert.Equal("abc123", read.Checksum);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task SourceProof_InvalidArtifact_ThrowsInsteadOfReturningNull()
    {
        var path = EndpointJobLayout.EndpointSourceProofPath(_dir.Root, "op-source", "act-0001");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, """
            {
              "schemaVersion": "2",
              "operationId": "op-source",
              "runId": "run-1",
              "actionId": "act-0001",
              "relativePath": "photos/a.jpg",
              "sourceSide": "Left",
              "destinationSide": "Left",
              "sourceEndpointId": "firebird",
              "destinationEndpointId": "aegis",
              "stagedPayloadPath": "H:\\.AegisSyncStaging\\incoming\\a.jpg",
              "finalDestinationPath": "H:\\Photos\\a.jpg",
              "finalSizeBytes": 100,
              "checksum": "abc123",
              "checksumAlgorithm": "SHA-256",
              "expectedSourceSizeBytes": 100,
              "expectedSourceLastModifiedUtc": "2026-06-04T13:29:00+00:00",
              "finalizationMode": "CreateNew",
              "createdAt": "2026-06-04T13:30:00+00:00"
            }
            """);

        var invalid = await Assert.ThrowsAsync<InvalidDataException>(() => _store.TryReadSourceProofAsync(path));
        Assert.IsAssignableFrom<ArgumentException>(invalid.InnerException);
    }

    [Fact]
    public async Task ReadActivityPageAsync_AllowsConcurrentAppendHandle()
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
        await _store.AppendActivityAsync([first], path);

        await using var appendHandle = new FileStream(
            path,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);

        var page = await _store.ReadActivityPageAsync(path, 0, 128);

        var row = Assert.Single(page.Rows);
        Assert.Equal("a.txt", row.RelativePath);
        Assert.Equal("Hashing", row.State);
    }

    [Fact]
    public async Task ReadActivityPageAsync_SeeksAndWaitsForIncompleteAppend()
    {
        var path = Path.Combine(_dir.Root, "large.endpoint-activity.jsonl");
        const long prefixBytes = 128L * 1024 * 1024;
        using (var prefix = File.Create(path))
        {
            prefix.Position = prefixBytes - 1;
            prefix.WriteByte((byte)'\n');
        }

        var activity = new EndpointWorkActivity
        {
            OperationId = EndpointOperationId.Parse("op-1"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            SequenceNumber = 1,
            RelativePath = "a.txt",
            State = "Hashing",
            Timestamp = Now
        };
        await _store.AppendActivityAsync([activity, activity with { SequenceNumber = 2, State = "Checked" }], path);
        var first = await _store.ReadActivityPageAsync(path, prefixBytes, 1);
        Assert.Equal(1, Assert.Single(first.Rows).SequenceNumber);
        Assert.True(first.HasMore);
        var second = await _store.ReadActivityPageAsync(path, first.NextPosition, 1);
        Assert.Equal(2, Assert.Single(second.Rows).SequenceNumber);
        Assert.False(second.HasMore);

        var tail = """{"schemaVersion":"2","operationId":"op-1","endpointId":"firebird","sequenceNumber":3,"relativePath":"b.txt","state":"Checked","timestamp":"2026-06-01T00:00:00Z"}""";
        await File.AppendAllTextAsync(path, tail[..40]);
        var partial = await _store.ReadActivityPageAsync(path, second.NextPosition, 1);
        Assert.Empty(partial.Rows);
        Assert.Equal(second.NextPosition, partial.NextPosition);

        await File.AppendAllTextAsync(path, tail[40..] + "\n");
        var finished = await _store.ReadActivityPageAsync(path, partial.NextPosition, 1);
        Assert.Equal(3, Assert.Single(finished.Rows).SequenceNumber);
        Assert.False(finished.HasMore);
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
        RunId = "run-1",
        SourceEndpointId = EndpointIdentity.Parse("firebird"),
        DestinationEndpointId = EndpointIdentity.Parse("aegis"),
        SourceSide = EndpointSide.Left,
        DestinationSide = EndpointSide.Right,
        SourcePath = @"C:\Source\file.bin",
        DestinationPath = @"D:\Target\file.bin",
        StagedPayloadPath = @"D:\.aegissync-staging\file.bin",
        ExpectedSizeBytes = 12,
        ExpectedLastModifiedUtc = Now,
        ExpectedChecksum = "abc",
        RequestedAt = Now
    };

    private static EndpointWorkItemState ItemState(string actionId) => new()
    {
        OperationId = EndpointOperationId.Parse("op-source"),
        EndpointId = EndpointIdentity.Parse("firebird"),
        RunId = "run-1",
        ActionId = actionId,
        RelativePath = $"{actionId}.bin",
        SourceSide = EndpointSide.Left,
        DestinationSide = EndpointSide.Right,
        Status = EndpointWorkItemStatus.Queued,
        AttemptCount = 0,
        UpdatedAt = Now
    };

    private static EndpointSourceProof SourceProof() => new()
    {
        OperationId = EndpointOperationId.Parse("op-source"),
        RunId = "run-1",
        ActionId = "act-0001",
        RelativePath = "photos/a.jpg",
        SourceSide = EndpointSide.Left,
        DestinationSide = EndpointSide.Right,
        SourceEndpointId = EndpointIdentity.Parse("firebird"),
        DestinationEndpointId = EndpointIdentity.Parse("aegis"),
        StagedPayloadPath = @"H:\.AegisSyncStaging\incoming\a.jpg",
        FinalDestinationPath = @"H:\Photos\a.jpg",
        FinalSizeBytes = 100,
        Checksum = "abc123",
        ChecksumAlgorithm = "SHA-256",
        ExpectedSourceSizeBytes = 100,
        ExpectedSourceLastModifiedUtc = Now.AddMinutes(-1),
        FinalizationMode = FinalizationMode.CreateNew,
        CreatedAt = Now
    };

    private static EndpointWorkRequest SampleDestinationVerifyFinalizeRequest() => new()
    {
        OperationId = EndpointOperationId.Parse("op-destination-1"),
        OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
        EndpointId = EndpointIdentity.Parse("firebird"),
        OperationKind = EndpointOperationKind.DestinationVerifyFinalize,
        RunId = "run-1",
        SourceEndpointId = EndpointIdentity.Parse("aegis"),
        DestinationEndpointId = EndpointIdentity.Parse("firebird"),
        SourceSide = EndpointSide.Left,
        DestinationSide = EndpointSide.Right,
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
        RunId = "run-1",
        SourceEndpointId = EndpointIdentity.Parse("firebird"),
        DestinationEndpointId = EndpointIdentity.Parse("aegis"),
        RequestedAt = Now,
        Items =
        [
            new EndpointWorkItem
            {
                ActionId = "act-0001",
                RelativePath = "file.bin",
                SourceSide = EndpointSide.Left,
                DestinationSide = EndpointSide.Right,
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
