namespace AegisSync.Domain.Tests.Endpoint;

// Checks required endpoint fields and rejection of unsupported or inconsistent requests.
public sealed class EndpointWorkProtocolContractsTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 4, 13, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PreparationRequest_ValidatesRequiredFields()
    {
        var request = PreparationRequest().Validate();

        Assert.Equal(EndpointWorkRequest.CurrentSchemaVersion, request.SchemaVersion);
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
            RunId = "run-1",
            SourceEndpointId = EndpointIdentity.Parse("firebird"),
            DestinationEndpointId = EndpointIdentity.Parse("aegis"),
            SourceSide = EndpointSide.Left,
            DestinationSide = EndpointSide.Right,
            DestinationPath = @"D:\Final\file.bin",
            StagedPayloadPath = @"D:\.AegisSyncStaging\file.aegissync-part",
            RequestedAt = Now
        };

        var ex = Assert.ThrowsAny<ArgumentException>((Action)(() => request.Validate()));
        Assert.Contains("ExpectedChecksum", ex.Message);
    }

    [Fact]
    public void TransferRequest_RequiresRowLocalDirection()
    {
        var request = new EndpointWorkRequest
        {
            OperationId = EndpointOperationId.Parse("op-transfer-1"),
            OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            OperationKind = EndpointOperationKind.SourceTransfer,
            RunId = "run-1",
            SourceEndpointId = EndpointIdentity.Parse("firebird"),
            DestinationEndpointId = EndpointIdentity.Parse("aegis"),
            SourceSide = EndpointSide.Right,
            DestinationSide = EndpointSide.Left,
            SourcePath = @"D:\Right\file.bin",
            DestinationPath = @"C:\Left\file.bin",
            StagedPayloadPath = @"C:\.AegisSyncStaging\file.bin",
            ExpectedSizeBytes = 12,
            ExpectedLastModifiedUtc = Now,
            RequestedAt = Now
        }.Validate();

        Assert.Equal(EndpointSide.Right, request.SourceSide);
        Assert.Equal(EndpointSide.Left, request.DestinationSide);

        Assert.Throws<ArgumentException>((Action)(() => (request with
        {
            SourceSide = EndpointSide.Left,
            DestinationSide = EndpointSide.Left
        }).Validate()));
    }

    [Fact]
    public void DestinationBatchItem_AllowsChecksumToComeFromSourceProof()
    {
        var request = new EndpointWorkRequest
        {
            OperationId = EndpointOperationId.Parse("op-destination-batch"),
            OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
            EndpointId = EndpointIdentity.Parse("aegis"),
            OperationKind = EndpointOperationKind.DestinationVerifyFinalizeBatch,
            RunId = "run-1",
            SourceEndpointId = EndpointIdentity.Parse("firebird"),
            DestinationEndpointId = EndpointIdentity.Parse("aegis"),
            RequestedAt = Now,
            Items =
            [
                new EndpointWorkItem
                {
                    ActionId = "act-0001",
                    RelativePath = "photos/a.jpg",
                    SourceSide = EndpointSide.Left,
                    DestinationSide = EndpointSide.Right,
                    DestinationPath = @"D:\Final\a.jpg",
                    StagedPayloadPath = @"D:\.AegisSyncStaging\a.jpg",
                    SourceProofPath = @"D:\EndpointJobs\working\op-source.act-0001.endpoint-source-proof.json",
                    ExpectedSizeBytes = 100,
                    ExpectedLastModifiedUtc = Now,
                    ExpectedChecksum = null,
                    ExpectedChecksumAlgorithm = "SHA-256",
                    FinalizationMode = FinalizationMode.CreateNew
                }
            ]
        }.Validate();

        Assert.Null(Assert.Single(request.Items!).ExpectedChecksum);

        Assert.Throws<ArgumentException>((Action)(() => (request with
        {
            Items = request.Items!.Select(item => item with { SourceProofPath = null }).ToArray()
        }).Validate()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DestinationOverwriteItem_RequiresBothPreconditions(bool missingSize)
    {
        var item = new EndpointWorkItem
        {
            ActionId = "act-0001",
            RelativePath = "file.bin",
            SourceSide = EndpointSide.Left,
            DestinationSide = EndpointSide.Right,
            DestinationPath = @"D:\Final\file.bin",
            StagedPayloadPath = @"D:\.AegisSyncStaging\file.aegissync-part",
            ExpectedSizeBytes = 12,
            ExpectedLastModifiedUtc = Now,
            ExpectedChecksum = "abc",
            FinalizationMode = FinalizationMode.Overwrite,
            ExpectedDestinationSizeBytes = missingSize ? null : 11,
            ExpectedDestinationLastModifiedUtc = missingSize ? Now : null
        };

        var error = Assert.Throws<ArgumentException>(() => item.Validate(EndpointOperationKind.DestinationVerifyFinalizeBatch));
        Assert.Contains("Destination size and timestamp", error.Message);
    }

    [Fact]
    public void TwoWayOverwriteRequiresTransferProofAndExplicitOldTargetPrecondition()
    {
        var item = new EndpointWorkItem
        {
            ActionId = "act-1", RelativePath = "file.bin", SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right,
            DestinationPath = @"D:\Final\file.bin", StagedPayloadPath = @"D:\Stage\file.bin",
            SourceProofPath = @"D:\Proof\file.json", ExpectedSizeBytes = 12, ExpectedLastModifiedUtc = Now,
            FinalizationMode = FinalizationMode.Overwrite, ExpectedDestinationSizeBytes = 11, ExpectedDestinationLastModifiedUtc = Now
        };
        var request = new EndpointWorkRequest
        {
            SchemaVersion = EndpointWorkRequest.TwoWaySchemaVersion, OperationId = EndpointOperationId.Parse("dest-batch"),
            OrchestratorId = OrchestratorIdentity.Parse("orchestrator"), EndpointId = ManagedEndpointRoles.ForSide(EndpointSide.Right),
            OperationKind = EndpointOperationKind.DestinationVerifyFinalizeBatch, RunId = "run-1", RequestedAt = Now,
            SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right, RootPath = @"D:\Final",
            ExpectedSyncRoot = new(@"D:\Final", "volume", true, "folder"),
            SourceEndpointId = ManagedEndpointRoles.ForSide(EndpointSide.Left),
            DestinationEndpointId = ManagedEndpointRoles.ForSide(EndpointSide.Right), Items = [item]
        };
        request.Validate();
        Assert.Throws<ArgumentException>(() => (request with { Items = [item with { SourceProofPath = null }] }).Validate());
        Assert.Throws<ArgumentException>(() => (request with { Items = [item with { ExpectedDestinationChecksum = "broken" }] }).Validate());
        var sameSize = item with { ExpectedDestinationSizeBytes = 12 };
        Assert.Throws<ArgumentException>(() => (request with { Items = [sameSize] }).Validate());
        (request with { Items = [sameSize with { ExpectedDestinationChecksum = new string('a', 64) }] }).Validate();
        var fast = sameSize with { MatchDestinationByMetadata = true };
        (request with { Items = [fast] }).Validate();
        Assert.Throws<ArgumentException>(() => (request with { Items = [fast with { SourceProofPath = null }] }).Validate());
        Assert.Throws<ArgumentException>(() => (request with { Items = [fast with { ExpectedDestinationLastModifiedUtc = null }] }).Validate());
        Assert.Throws<ArgumentException>(() => (request with { Items = [fast with { ExpectedDestinationChecksum = new string('a', 64) }] }).Validate());
        Assert.Throws<ArgumentException>(() => (request with { Items = [fast with { FinalizationMode = FinalizationMode.CreateNew }] }).Validate());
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
    public void ItemState_ValidatesDurableRetryAndProofFields()
    {
        var state = new EndpointWorkItemState
        {
            OperationId = EndpointOperationId.Parse("op-transfer-1"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            RunId = "run-1",
            ActionId = "act-0001",
            RelativePath = "photos/a.jpg",
            SourceSide = EndpointSide.Left,
            DestinationSide = EndpointSide.Right,
            Status = EndpointWorkItemStatus.PayloadStaged,
            AttemptCount = 2,
            SourceProofPath = @"H:\EndpointJobs\working\op-transfer-1.act-0001.endpoint-source-proof.json",
            StagedPayloadPath = @"H:\.AegisSyncStaging\incoming\a.jpg",
            FinalDestinationPath = @"H:\Photos\a.jpg",
            ExpectedChecksum = "abc123",
            ChecksumAlgorithm = "SHA-256",
            FinalSizeBytes = 100,
            UpdatedAt = Now
        }.Validate();

        Assert.Equal(2, state.AttemptCount);
        Assert.Equal(EndpointWorkItemStatus.PayloadStaged, state.Status);
        Assert.False(EndpointWorkItemStatusRules.IsTerminal(state.Status));
    }

    [Fact]
    public void ItemState_RejectsNegativeAttemptCountAndIncompleteChecksumPair()
    {
        var state = ItemState();

        Assert.Throws<ArgumentOutOfRangeException>((Action)(() => (state with
        {
            AttemptCount = -1
        }).Validate()));

        Assert.Throws<ArgumentException>((Action)(() => (state with
        {
            ExpectedChecksum = "abc123",
            ChecksumAlgorithm = null
        }).Validate()));
    }

    [Fact]
    public void ItemState_AllowsRowLocalRightToLeftDirectionAndRejectsSameSide()
    {
        var rightToLeft = (ItemState() with
        {
            SourceSide = EndpointSide.Right,
            DestinationSide = EndpointSide.Left
        }).Validate();

        Assert.Equal(EndpointSide.Right, rightToLeft.SourceSide);
        Assert.Equal(EndpointSide.Left, rightToLeft.DestinationSide);

        Assert.Throws<ArgumentException>((Action)(() => (ItemState() with
        {
            SourceSide = EndpointSide.Left,
            DestinationSide = EndpointSide.Left
        }).Validate()));
    }

    [Fact]
    public void SourceProof_RequiresVerifiedPayloadAndDestinationProofFields()
    {
        var proof = SourceProof().Validate();

        Assert.Equal("act-0001", proof.ActionId);
        Assert.Equal("firebird", proof.SourceEndpointId.Value);
        Assert.Equal("aegis", proof.DestinationEndpointId.Value);

        Assert.Throws<ArgumentOutOfRangeException>((Action)(() => (proof with
        {
            FinalSizeBytes = -1
        }).Validate()));

        Assert.Throws<ArgumentException>((Action)(() => (proof with
        {
            Checksum = ""
        }).Validate()));
    }

    [Fact]
    public void SourceProof_AllowsRowLocalRightToLeftDirectionAndRejectsSameSide()
    {
        var rightToLeft = (SourceProof() with
        {
            SourceSide = EndpointSide.Right,
            DestinationSide = EndpointSide.Left
        }).Validate();

        Assert.Equal(EndpointSide.Right, rightToLeft.SourceSide);
        Assert.Equal(EndpointSide.Left, rightToLeft.DestinationSide);

        Assert.Throws<ArgumentException>((Action)(() => (SourceProof() with
        {
            SourceSide = EndpointSide.Right,
            DestinationSide = EndpointSide.Right
        }).Validate()));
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

        Assert.Equal(EndpointWorkRequest.CurrentSchemaVersion, marker.SchemaVersion);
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

    private static EndpointWorkItemState ItemState() => new()
    {
        OperationId = EndpointOperationId.Parse("op-transfer-1"),
        EndpointId = EndpointIdentity.Parse("firebird"),
        RunId = "run-1",
        ActionId = "act-0001",
        RelativePath = "photos/a.jpg",
        SourceSide = EndpointSide.Left,
        DestinationSide = EndpointSide.Right,
        Status = EndpointWorkItemStatus.Queued,
        AttemptCount = 0,
        UpdatedAt = Now
    };

    private static EndpointSourceProof SourceProof() => new()
    {
        OperationId = EndpointOperationId.Parse("op-transfer-1"),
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
}
