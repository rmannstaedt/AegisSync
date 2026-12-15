using AegisSync.Application.Tests;

namespace AegisSync.Application.Tests.Services;

// Verifies endpoint execution contract behavior against its callers' expectations.
public sealed class EndpointExecutionContractTests
{
    private static readonly DateTimeOffset PlannedAt =
        new(2026, 6, 4, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SourcePushRequest_RepresentsSourceEndpointStabilityProofAndDestinationStaging()
    {
        var request = SourcePushRequest().Validate();

        Assert.Equal(EndpointOperationKind.SourceTransfer, request.OperationKind);
        Assert.Equal("firebird", request.SourceEndpointId.Value);
        Assert.Equal("aegis", request.DestinationEndpointId.Value);
        Assert.Equal(RelativeFilePath.Parse("photos/a.jpg"), request.RelativePath);
        Assert.Equal(FinalizationMode.CreateNew, request.FinalizationMode);
        Assert.Equal("abc123", request.PlanProof.ExpectedChecksum);
        Assert.True(request.DispatchPreconditions.DestinationSpaceProofSatisfied);
    }

    [Fact]
    public void SourcePushRequest_RejectsDispatchWithoutDestinationSpaceProof()
    {
        var request = SourcePushRequest() with
        {
            DispatchPreconditions = new EndpointExecutionDispatchPreconditions(
                DestinationSpaceProofSatisfied: false,
                PlanSafetyProofSatisfied: true,
                ProofId: "safety-ok")
        };

        var ex = Assert.Throws<InvalidOperationException>((Action)(() => request.Validate()));
        Assert.Contains("Destination-space proof", ex.Message);
    }

    [Fact]
    public void SourcePushRequest_RejectsMissingSourceMetadataProof()
    {
        var request = SourcePushRequest() with
        {
            PlanProof = new EndpointSourcePlanProof(
                ExpectedSizeBytes: -1,
                ExpectedLastModifiedUtc: PlannedAt,
                ExpectedChecksum: "abc123",
                ExpectedChecksumAlgorithm: "SHA-256")
        };

        var ex = Assert.Throws<ArgumentOutOfRangeException>((Action)(() => request.Validate()));
        Assert.Equal("ExpectedSizeBytes", ex.ParamName);
    }

    [Fact]
    public void SourcePushRequest_AllowsRowLocalRightToLeftDirectionAndRejectsSameSide()
    {
        var rightToLeft = (SourcePushRequest() with
        {
            SourceSide = EndpointSide.Right,
            DestinationSide = EndpointSide.Left
        }).Validate();

        Assert.Equal(EndpointSide.Right, rightToLeft.SourceSide);
        Assert.Equal(EndpointSide.Left, rightToLeft.DestinationSide);

        Assert.Throws<ArgumentException>((Action)(() => (SourcePushRequest() with
        {
            SourceSide = EndpointSide.Left,
            DestinationSide = EndpointSide.Left
        }).Validate()));
    }

    [Fact]
    public void DestinationVerifyFinalizeRequest_RequiresChecksumAndFinalizationFields()
    {
        var request = DestinationRequest().Validate();

        Assert.Equal(EndpointOperationKind.DestinationVerifyFinalize, request.OperationKind);
        Assert.Equal("firebird", request.SourceEndpointId.Value);
        Assert.Equal("aegis", request.DestinationEndpointId.Value);
        Assert.Equal("abc123", request.ExpectedChecksum);
        Assert.Equal(FinalizationMode.CreateNew, request.FinalizationMode);

        var invalid = request with { ExpectedChecksum = "" };
        Assert.Throws<ArgumentException>((Action)(() => invalid.Validate()));
    }

    [Fact]
    public void DestinationVerifyFinalizeItem_CarriesSourceProofLocator()
    {
        var item = DestinationItem().Validate();

        Assert.Equal(@"H:\EndpointJobs\working\exec-1-source.act-0001.endpoint-source-proof.json", item.SourceProofPath);
        Assert.Null((item with { ExpectedChecksum = null }).Validate().ExpectedChecksum);

        Assert.Throws<ArgumentException>((Action)(() => (item with
        {
            SourceProofPath = ""
        }).Validate()));

        Assert.Throws<ArgumentException>((Action)(() => (item with
        {
            ExpectedChecksum = null,
            SourceProofPath = null
        }).Validate()));
    }

    [Fact]
    public void EndpointJobLayout_ComputesDurableItemStateAndSourceProofPaths()
    {
        Assert.Equal(
            @"H:\EndpointJobs\working\op-1.act-0001.endpoint-item-state.json",
            EndpointJobLayout.EndpointWorkItemStatePath(@"H:\EndpointJobs", "op-1", "act-0001"));
        Assert.Equal(
            @"H:\EndpointJobs\working\op-1.act-0001.endpoint-source-proof.json",
            EndpointJobLayout.EndpointSourceProofPath(@"H:\EndpointJobs", "op-1", "act-0001"));

        Assert.Throws<InvalidDataException>((Action)(() =>
            EndpointJobLayout.EndpointSourceProofPath(@"H:\EndpointJobs", "op-1", @"bad\segment")));
    }

    [Fact]
    public void ExecutionStatusSnapshot_EnforcesSourcePushStateSequence()
    {
        var queued = EndpointExecutionStatusSnapshot.Queued(
            EndpointOperationId.Parse("exec-1"),
            SourceEndpointId: EndpointIdentity.Parse("firebird"),
            DestinationEndpointId: EndpointIdentity.Parse("aegis"),
            RunId: "run-1",
            ActionId: "act-0001",
            CreatedAt: PlannedAt);

        var sourceProof = queued.TransitionTo(EndpointExecutionStatus.SourceProving, PlannedAt.AddSeconds(1));
        var staging = sourceProof.TransitionTo(EndpointExecutionStatus.StagingPayload, PlannedAt.AddSeconds(2));
        var staged = staging.TransitionTo(EndpointExecutionStatus.PayloadStaged, PlannedAt.AddSeconds(3));
        var verifying = staged.TransitionTo(EndpointExecutionStatus.DestinationVerifying, PlannedAt.AddSeconds(4));
        var finalizing = verifying.TransitionTo(EndpointExecutionStatus.DestinationFinalizing, PlannedAt.AddSeconds(5));
        var completed = finalizing.TransitionTo(EndpointExecutionStatus.Succeeded, PlannedAt.AddSeconds(6));

        Assert.Equal(EndpointExecutionStatus.Succeeded, completed.Status);
        Assert.Throws<InvalidOperationException>((Action)(() =>
            completed.TransitionTo(EndpointExecutionStatus.StagingPayload, PlannedAt.AddSeconds(7))));
    }

    [Fact]
    public void ExecutionStatus_ProjectToOrchestratorActionStateWithoutEndpointPolicyDecisions()
    {
        Assert.Equal(ActionState.CopyingToStaging, EndpointExecutionStatusRules.ToActionState(EndpointExecutionStatus.SourceProving));
        Assert.Equal(ActionState.CopyingToStaging, EndpointExecutionStatusRules.ToActionState(EndpointExecutionStatus.StagingPayload));
        Assert.Equal(ActionState.CopiedToStaging, EndpointExecutionStatusRules.ToActionState(EndpointExecutionStatus.PayloadStaged));
        Assert.Equal(ActionState.DestinationVerifying, EndpointExecutionStatusRules.ToActionState(EndpointExecutionStatus.DestinationVerifying));
        Assert.Equal(ActionState.Finalizing, EndpointExecutionStatusRules.ToActionState(EndpointExecutionStatus.DestinationFinalizing));
        Assert.Equal(ActionState.Finalized, EndpointExecutionStatusRules.ToActionState(EndpointExecutionStatus.Succeeded));
        Assert.Equal(ActionState.DestinationVerificationFailed, EndpointExecutionStatusRules.ToActionState(EndpointExecutionStatus.DestinationVerificationFailed));
        Assert.Equal(ActionState.Failed, EndpointExecutionStatusRules.ToActionState(EndpointExecutionStatus.Rejected));
    }

    [Fact]
    public void EndpointExecutionWorkClient_ExposesOnlySafeExecutionWorkMethods()
    {
        var methodNames = typeof(IEndpointExecutionWorkClient)
            .GetMethods()
            .Select(method => method.Name)
            .Order()
            .ToArray();

        Assert.Equal(
        [
            "CancelExecutionAsync",
            "DeliverCopyBatchAsync",
            "DeliverMirrorBatchAsync",
            "GetExecutionStatusAsync",
            "GetSourceProofPath",
            "NeedsCopyBatchDelivery",
            "SubmitDestinationVerifyFinalizeAsync",
            "SubmitDestinationVerifyFinalizeBatchAsync",
            "SubmitSourcePushAsync",
            "SubmitSourceTransferBatchAsync",
            "TryResumeMirrorObservationAsync"
        ], methodNames);
        Assert.DoesNotContain(methodNames, name => name.Contains("Command", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task LocalEndpointExecutionWorkClient_DestinationStagedPayloadOutsideRestrictedPolicyIsRejected()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"H:\.AegisSyncStaging\incoming\payload.aegissync-part", new byte[100], PlannedAt);
        var client = new LocalEndpointExecutionWorkClient(
            fs,
            new FakeHashCalculator("abc123"),
            new FakeClock(PlannedAt),
            new PathAllowlist([@"H:\Photos"]));

        var submission = await client.SubmitDestinationVerifyFinalizeAsync(DestinationRequest());
        var status = await client.GetExecutionStatusAsync(DestinationRequest().OperationId);

        Assert.Equal(EndpointOperationStatus.Failed, submission.Status);
        Assert.NotNull(status);
        Assert.Equal(EndpointExecutionStatus.Rejected, status.Status);
        Assert.Equal(EndpointFailureKind.PathPolicyRejected, status.Failure?.Kind);
        Assert.True(fs.HasFile(@"H:\.AegisSyncStaging\incoming\payload.aegissync-part"));
        Assert.False(fs.HasFile(@"H:\Photos\a.jpg"));
    }

    private static EndpointSourcePushRequest SourcePushRequest() => new(
        OperationId: EndpointOperationId.Parse("exec-1-source"),
        SourceEndpointId: EndpointIdentity.Parse("firebird"),
        DestinationEndpointId: EndpointIdentity.Parse("aegis"),
        RunId: "run-1",
        ActionId: "act-0001",
        RelativePath: RelativeFilePath.Parse("photos/a.jpg"),
        SourceSide: EndpointSide.Left,
        DestinationSide: EndpointSide.Right,
        SourcePath: @"D:\Photos\a.jpg",
        DestinationStagedPayloadPath: @"H:\.AegisSyncStaging\incoming\payload.aegissync-part",
        FinalDestinationPath: @"H:\Photos\a.jpg",
        FinalizationMode: FinalizationMode.CreateNew,
        PlanProof: new EndpointSourcePlanProof(
            ExpectedSizeBytes: 100,
            ExpectedLastModifiedUtc: PlannedAt,
            ExpectedChecksum: "abc123",
            ExpectedChecksumAlgorithm: "SHA-256"),
        DispatchPreconditions: new EndpointExecutionDispatchPreconditions(
            DestinationSpaceProofSatisfied: true,
            PlanSafetyProofSatisfied: true,
            ProofId: "space-ok"));

    private static EndpointDestinationVerifyFinalizeRequest DestinationRequest() => new(
        OperationId: EndpointOperationId.Parse("exec-1-destination"),
        SourceEndpointId: EndpointIdentity.Parse("firebird"),
        DestinationEndpointId: EndpointIdentity.Parse("aegis"),
        RunId: "run-1",
        ActionId: "act-0001",
        RelativePath: RelativeFilePath.Parse("photos/a.jpg"),
        SourceSide: EndpointSide.Left,
        DestinationSide: EndpointSide.Right,
        StagedPayloadPath: @"H:\.AegisSyncStaging\incoming\payload.aegissync-part",
        FinalDestinationPath: @"H:\Photos\a.jpg",
        ExpectedSizeBytes: 100,
        ExpectedChecksum: "abc123",
        ExpectedChecksumAlgorithm: "SHA-256",
        FinalizationMode: FinalizationMode.CreateNew,
        ExpectedLastModifiedUtc: PlannedAt);

    private static EndpointDestinationVerifyFinalizeItem DestinationItem() => new(
        ActionId: "act-0001",
        RelativePath: RelativeFilePath.Parse("photos/a.jpg"),
        SourceSide: EndpointSide.Left,
        DestinationSide: EndpointSide.Right,
        StagedPayloadPath: @"H:\.AegisSyncStaging\incoming\payload.aegissync-part",
        FinalDestinationPath: @"H:\Photos\a.jpg",
        ExpectedSizeBytes: 100,
        ExpectedChecksum: "abc123",
        ExpectedChecksumAlgorithm: "SHA-256",
        FinalizationMode: FinalizationMode.CreateNew,
        ExpectedLastModifiedUtc: PlannedAt,
        SourceProofPath: @"H:\EndpointJobs\working\exec-1-source.act-0001.endpoint-source-proof.json");

    // Provides a controllable clock so the test can exercise its caller in isolation.
    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}
