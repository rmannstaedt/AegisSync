namespace AegisSync.Application.Tests.Services;

// Verifies endpoint coordinated staged executor behavior against its callers' expectations.
public sealed class EndpointCoordinatedStagedExecutorTests
{
    private const string LeftRoot = @"C:\Left";
    private const string RightRoot = @"H:\Right";
    private const string EndpointJobs = @"H:\AegisSyncJobs";
    private static readonly DateTimeOffset Now = new(2026, 6, 4, 20, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PlannedAt = new(2026, 6, 4, 19, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ExecuteAsync_MismatchedEndpointBinding_StopsBeforeEndpointWork()
    {
        var bytes = "endpoint-bound"u8.ToArray();
        var fs = BuildFileSystem("file.bin", bytes);
        var client = new LocalEndpointExecutionWorkClient(
            fs,
            new FakeHashCalculator(path => HashFromContent(fs, path)),
            new FakeClock(Now),
            UnrestrictedEndpointPathPolicy.Instance);
        var executor = BuildExecutor(client);
        var original = JobWith(CopyAction("act-0001", "file.bin", bytes));
        var job = new JobHandle
        {
            RunId = original.RunId,
            JobFolder = original.JobFolder,
            Metadata = original.Metadata,
            Plan = original.Plan with { LeftEndpointId = ManagedEndpointRoles.RightId },
            EventLog = original.EventLog
        };

        Assert.NotEqual(PlanRevision.Compute(original.Plan), PlanRevision.Compute(job.Plan));
        Assert.NotNull(PlanExecutionAdmission.CheckShape(job.Plan, endpointExecution: true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(job, EndpointJobs, DispatchProof()));
        Assert.False(fs.HasFile(Path.Combine(RightRoot, "file.bin")));
        Assert.Empty(Events(job));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_ChangedReservedRoots_BlockPendingCopiesOnly(bool copyPending)
    {
        var bytes = "payload"u8.ToArray();
        var fileSystem = BuildFileSystem("file.bin", bytes);
        var client = new RecordingEndpointExecutionWorkClient();
        var executor = new EndpointCoordinatedStagedExecutor(client, new FakeClock(Now), fileSystem: fileSystem);
        var action = copyPending ? CopyAction("act-0001", "file.bin", bytes) : new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("file.bin"),
            Type = SyncActionType.Skip,
            Reason = ActionReason.MissingLeft,
            Approval = PlanActionApproval.Ignore
        };
        var original = JobWith(action);
        var job = new JobHandle
        {
            RunId = original.RunId,
            JobFolder = original.JobFolder,
            Metadata = original.Metadata with
            {
                ExecutionDispatchProof = new JobExecutionDispatchProof
                {
                    ProofId = "physical-reservation",
                    CreatedAt = Now,
                    DestinationSpaceProofSatisfied = true,
                    PlanSafetyProofSatisfied = true,
                    PathReservation = new JobPathReservation(@"C:\PreviousLeft", RightRoot)
                }
            },
            Plan = original.Plan,
            EventLog = original.EventLog
        };

        if (copyPending)
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(
                () => executor.ExecuteAsync(job, EndpointJobs, DispatchProof()));
            Assert.Contains("reserved root changed", failure.Message);
            Assert.Empty(Events(job));
        }
        else
        {
            await executor.ExecuteAsync(job, EndpointJobs, DispatchProof());
            Assert.Equal(ActionState.Skipped, Assert.Single(Events(job)).ToState);
        }

        Assert.Empty(client.SourceBatchRequests);
        Assert.Empty(client.DestinationBatchRequests);
    }

    [Fact]
    public async Task ExecuteAsync_UsesEachEndpointsPathsAndBindsTheMappingToApproval()
    {
        var client = new RecordingEndpointExecutionWorkClient();
        var paths = new EndpointPathNamespaces(
        [
            new("firebird", LeftRoot, @"D:\Authoritative"),
            new("firebird", @"H:\", @"\\aegis\mirror"),
            new("aegis", @"H:\", @"E:\"),
            new("aegis", @"H:\EndpointJobs", @"\\firebird\exchange")
        ]);
        var executor = BuildExecutor(client, new FakeClock(Now), paths);
        var action = CopyAction("act-0001", "file.bin", "payload"u8.ToArray());
        var staleJob = JobWith(action);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => executor.ExecuteAsync(staleJob, EndpointJobs, DispatchProof()));
        Assert.Empty(client.SourceBatchRequests);

        var job = JobWithNamespaces(paths.Revision, action);
        await executor.ExecuteAsync(job, EndpointJobs, DispatchProof());

        var source = Assert.Single(Assert.Single(client.SourceBatchRequests).Items);
        var destination = Assert.Single(Assert.Single(client.DestinationBatchRequests).Items);
        Assert.Equal(@"D:\Authoritative\file.bin", source.SourcePath);
        Assert.Equal(@"\\aegis\mirror\Right\file.bin", source.FinalDestinationPath);
        Assert.Equal(@"E:\Right\file.bin", destination.FinalDestinationPath);
        Assert.StartsWith(@"\\firebird\exchange\", destination.SourceProofPath);
        Assert.Equal(source.DestinationStagedPayloadPath, destination.SourcePathView?.StagedPayloadPath);
        Assert.Equal(source.FinalDestinationPath, destination.SourcePathView?.DestinationPath);
    }

    [Fact]
    public async Task ExecuteAsync_WithDispatchPreconditions_RunsCopyThroughEndpointWorkAndFinalizes()
    {
        var bytes = "endpoint-coordinated"u8.ToArray();
        var fs = BuildFileSystem("file.bin", bytes);
        var client = new LocalEndpointExecutionWorkClient(
            fs,
            new FakeHashCalculator(path => HashFromContent(fs, path)),
            new FakeClock(Now),
            UnrestrictedEndpointPathPolicy.Instance);
        var executor = BuildExecutor(client);
        var job = JobWith(CopyAction("act-0001", "file.bin", bytes));

        await ((IEndpointPreconditionedStagedPlanExecutor)executor).ExecuteAsync(
            job,
            EndpointJobs,
            DispatchProof());

        var destinationPath = Path.Combine(RightRoot, "file.bin");
        Assert.True(fs.HasFile(destinationPath));
        Assert.Equal(bytes, fs.GetContent(destinationPath));
        Assert.Equal(PlannedAt, fs.TryGetMetadata(destinationPath)?.LastModifiedUtc);

        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog);
        Assert.Equal(ActionState.Finalized, Assert.Single(states).State);
        var events = Events(job);
        Assert.Contains(events, e => e.ToState == ActionState.Finalizing);
        Assert.Contains(events, e =>
            e.ToState == ActionState.CopiedToStaging &&
            e.Details?["sourceEndpointId"] == "firebird" &&
            e.Details?["destinationEndpointId"] == "aegis");
    }

    [Fact]
    public async Task ExecuteAsync_MultipleCopyActions_SubmitsEndpointWorkInBuckets()
    {
        var first = "first-file"u8.ToArray();
        var second = "second-file"u8.ToArray();
        var client = new RecordingEndpointExecutionWorkClient();
        var executor = BuildExecutor(client);
        var job = JobWith(
            CopyAction("act-0001", "a.bin", first),
            CopyAction("act-0002", "b.bin", second));

        await ((IEndpointPreconditionedStagedPlanExecutor)executor).ExecuteAsync(
            job,
            EndpointJobs,
            DispatchProof());

        Assert.Empty(client.SourceRequests);
        Assert.Empty(client.DestinationRequests);
        var sourceBatch = Assert.Single(client.SourceBatchRequests);
        Assert.Equal(["act-0001", "act-0002"], sourceBatch.Items.Select(item => item.ActionId).ToArray());
        var destinationBatch = Assert.Single(client.DestinationBatchRequests);
        Assert.Equal(["act-0001", "act-0002"], destinationBatch.Items.Select(item => item.ActionId).ToArray());
        Assert.All(destinationBatch.Items, item => Assert.False(string.IsNullOrWhiteSpace(item.SourceProofPath)));
        var destinationSubmit = client.CallLog.IndexOf("submit-destination-batch");
        var firstStatusPoll = client.CallLog.FindIndex(entry => entry.StartsWith("status:", StringComparison.Ordinal));
        Assert.True(destinationSubmit >= 0);
        Assert.True(firstStatusPoll >= 0);
        Assert.True(destinationSubmit < firstStatusPoll);
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog);
        Assert.All(states, state => Assert.Equal(ActionState.Finalized, state.State));
    }

    [Theory]
    [InlineData("source published")]
    [InlineData("destination published")]
    [InlineData("observation")]
    public async Task UncertainDispatchOrObservationKeepsApprovedRowsRecoverable(string fault)
    {
        var client = new RecordingEndpointExecutionWorkClient { Fault = fault };
        var job = JobWith(CopyAction("act-0001", "file.bin", "payload"u8.ToArray()));
        var pending = await Assert.ThrowsAsync<EndpointWorkStillRunningException>(() =>
            BuildExecutor(client).ExecuteAsync(job, EndpointJobs, DispatchProof()));
        Assert.Contains(fault, pending.Message);
        Assert.Single(client.SourceBatchRequests);
        Assert.Equal(fault == "source published" ? 0 : 1, client.DestinationBatchRequests.Count);
        Assert.DoesNotContain(Events(job), e => ActionStates.IsTerminal(e.ToState));
    }

    [Fact]
    public async Task ExecuteAsync_BatchDestinationStillRunning_DoesNotMarkRowsFailed()
    {
        var bytes = "payload"u8.ToArray();
        var client = new RecordingEndpointExecutionWorkClient
        {
            DestinationBatchStatusFactory = request => new EndpointExecutionStatusSnapshot(
                request.OperationId,
                EndpointIdentity.Parse("firebird"),
                request.DestinationEndpointId,
                request.RunId,
                request.OperationId.Value,
                EndpointExecutionStatus.DestinationVerifying,
                Now,
                Now)
        };
        var executor = BuildExecutor(client, new AdvancingClock(Now));
        var job = JobWith(CopyAction("act-0001", "file.bin", bytes));

        await Assert.ThrowsAsync<EndpointWorkStillRunningException>(() =>
            ((IEndpointPreconditionedStagedPlanExecutor)executor).ExecuteAsync(
                job,
                EndpointJobs,
                DispatchProof()));

        Assert.DoesNotContain(Events(job), e => e.ToState == ActionState.Failed);
    }

    [Fact]
    public async Task ExecuteAsync_FailedBatchPreservesOnlyConfirmedItemResults()
    {
        var bytes = "payload"u8.ToArray();
        var client = new RecordingEndpointExecutionWorkClient
        {
            DestinationBatchStatusSequenceFactory = request =>
            {
                var completed = request.Items[0];
                var progress = new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    request.SourceEndpointId,
                    request.DestinationEndpointId,
                    request.RunId,
                    request.OperationId.Value,
                    EndpointExecutionStatus.DestinationVerifying,
                    Now,
                    Now,
                    Items:
                    [
                        new EndpointExecutionItemStatus(
                            completed.ActionId,
                            completed.RelativePath,
                            EndpointExecutionStatus.Succeeded,
                            Now,
                            StagedPayloadPath: completed.StagedPayloadPath,
                            FinalDestinationPath: completed.FinalDestinationPath,
                            ChecksumAlgorithm: completed.ExpectedChecksumAlgorithm,
                            ExpectedChecksum: completed.ExpectedChecksum,
                            ActualChecksum: completed.ExpectedChecksum,
                            FinalSizeBytes: completed.ExpectedSizeBytes)
                    ]);
                return
                [
                    progress,
                    progress with
                    {
                        Status = EndpointExecutionStatus.Failed,
                        UpdatedAt = Now.AddSeconds(1),
                        Failure = new EndpointFailureClassification(
                            EndpointFailureKind.EndpointReturnedError,
                            "Access to the path is denied.")
                    }
                ];
            }
        };
        var executor = BuildExecutor(client);
        var job = JobWith(CopyAction("act-0001", "a.bin", bytes), CopyAction("act-0002", "b.bin", bytes));

        await executor.ExecuteAsync(job, EndpointJobs, DispatchProof());

        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog);
        Assert.Equal(ActionState.Finalized, Assert.Single(states, state => state.ActionId == "act-0001").State);
        var failed = Assert.Single(states, state => state.ActionId == "act-0002");
        Assert.Equal(ActionState.Failed, failed.State);
        Assert.Contains("Access to the path is denied.", failed.LastMessage);
    }

    [Fact]
    public async Task ExecuteAsync_BatchProgressMarksOnlyCurrentEndpointItemActive()
    {
        var first = "first-file"u8.ToArray();
        var second = "second-file"u8.ToArray();
        var client = new RecordingEndpointExecutionWorkClient
        {
            SourceBatchStatusSequenceFactory = request =>
            [
                new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    request.SourceEndpointId,
                    request.DestinationEndpointId,
                    request.RunId,
                    request.OperationId.Value,
                    EndpointExecutionStatus.SourceProving,
                    Now,
                    Now.AddSeconds(1),
                    BytesProcessed: 4,
                    TotalBytesExpected: second.LongLength,
                    CurrentActionId: "act-0002",
                    CurrentRelativePath: RelativeFilePath.Parse("b.bin")),
                new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    request.SourceEndpointId,
                    request.DestinationEndpointId,
                    request.RunId,
                    request.OperationId.Value,
                    EndpointExecutionStatus.Succeeded,
                    Now,
                    Now.AddSeconds(2),
                    Items: request.Items.Select(item => new EndpointExecutionItemStatus(
                        item.ActionId,
                        item.RelativePath,
                        EndpointExecutionStatus.Succeeded,
                        Now.AddSeconds(2),
                        StagedPayloadPath: item.DestinationStagedPayloadPath,
                        FinalDestinationPath: item.FinalDestinationPath,
                        ExpectedChecksum: item.PlanProof.ExpectedChecksum,
                        ActualChecksum: item.PlanProof.ExpectedChecksum ?? new string('a', 64),
                        ChecksumAlgorithm: item.PlanProof.ExpectedChecksumAlgorithm,
                        FinalSizeBytes: item.PlanProof.ExpectedSizeBytes)).ToArray())
            ]
        };
        var executor = BuildExecutor(client);
        var job = JobWith(
            CopyAction("act-0001", "a.bin", first),
            CopyAction("act-0002", "b.bin", second));

        await ((IEndpointPreconditionedStagedPlanExecutor)executor).ExecuteAsync(
            job,
            EndpointJobs,
            DispatchProof());

        var events = Events(job);
        Assert.DoesNotContain(events, e =>
            e.ActionId == "act-0001" &&
            e.ToState == ActionState.CopyingToStaging);
        Assert.Contains(events, e =>
            e.ActionId == "act-0002" &&
            e.FromState == ActionState.Approved &&
            e.ToState == ActionState.CopyingToStaging);
    }

    [Fact]
    public async Task ExecuteAsync_SourceBatchProgressPublishesCompletedItemsBeforeTerminalBatch()
    {
        var first = "first-file"u8.ToArray();
        var second = "second-file"u8.ToArray();
        var client = new RecordingEndpointExecutionWorkClient
        {
            SourceBatchStatusSequenceFactory = request =>
            [
                new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    request.SourceEndpointId,
                    request.DestinationEndpointId,
                    request.RunId,
                    request.OperationId.Value,
                    EndpointExecutionStatus.SourceProving,
                    Now,
                    Now.AddSeconds(1),
                    BytesProcessed: 4,
                    TotalBytesExpected: second.LongLength,
                    CurrentActionId: "act-0002",
                    CurrentRelativePath: RelativeFilePath.Parse("b.bin"),
                    Items:
                    [
                        new EndpointExecutionItemStatus(
                            "act-0001",
                            RelativeFilePath.Parse("a.bin"),
                            EndpointExecutionStatus.Succeeded,
                            Now.AddSeconds(1),
                            StagedPayloadPath: request.Items[0].DestinationStagedPayloadPath,
                            FinalDestinationPath: request.Items[0].FinalDestinationPath,
                            ExpectedChecksum: request.Items[0].PlanProof.ExpectedChecksum,
                            ActualChecksum: request.Items[0].PlanProof.ExpectedChecksum ?? new string('a', 64),
                            ChecksumAlgorithm: request.Items[0].PlanProof.ExpectedChecksumAlgorithm,
                            FinalSizeBytes: request.Items[0].PlanProof.ExpectedSizeBytes)
                    ]),
                new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    request.SourceEndpointId,
                    request.DestinationEndpointId,
                    request.RunId,
                    request.OperationId.Value,
                    EndpointExecutionStatus.Succeeded,
                    Now,
                    Now.AddSeconds(2),
                    Items: request.Items.Select(item => new EndpointExecutionItemStatus(
                        item.ActionId,
                        item.RelativePath,
                        EndpointExecutionStatus.Succeeded,
                        Now.AddSeconds(2),
                        StagedPayloadPath: item.DestinationStagedPayloadPath,
                        FinalDestinationPath: item.FinalDestinationPath,
                        ExpectedChecksum: item.PlanProof.ExpectedChecksum,
                        ActualChecksum: item.PlanProof.ExpectedChecksum ?? new string('a', 64),
                        ChecksumAlgorithm: item.PlanProof.ExpectedChecksumAlgorithm,
                        FinalSizeBytes: item.PlanProof.ExpectedSizeBytes)).ToArray())
            ]
        };
        var executor = BuildExecutor(client);
        var job = JobWith(
            CopyAction("act-0001", "a.bin", first),
            CopyAction("act-0002", "b.bin", second));

        await ((IEndpointPreconditionedStagedPlanExecutor)executor).ExecuteAsync(
            job,
            EndpointJobs,
            DispatchProof());

        var transitions = Events(job)
            .Select((ev, index) => new { ev.ActionId, ev.ToState, Index = index })
            .ToArray();
        var firstCopied = Assert.Single(transitions, ev =>
            ev.ActionId == "act-0001" &&
            ev.ToState == ActionState.CopiedToStaging);
        var secondCopying = Assert.Single(transitions, ev =>
            ev.ActionId == "act-0002" &&
            ev.ToState == ActionState.CopyingToStaging);
        Assert.True(firstCopied.Index < secondCopying.Index);
    }

    [Fact]
    public async Task ExecuteAsync_SourceBatchProgressDoesNotReopenCompletedCurrentItem()
    {
        var first = "first-file"u8.ToArray();
        var second = "second-file"u8.ToArray();
        var client = new RecordingEndpointExecutionWorkClient
        {
            SourceBatchStatusSequenceFactory = request =>
            [
                new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    request.SourceEndpointId,
                    request.DestinationEndpointId,
                    request.RunId,
                    request.OperationId.Value,
                    EndpointExecutionStatus.SourceProving,
                    Now,
                    Now.AddSeconds(1),
                    BytesProcessed: first.LongLength,
                    TotalBytesExpected: first.LongLength + second.LongLength,
                    CurrentActionId: "act-0001",
                    CurrentRelativePath: RelativeFilePath.Parse("a.bin"),
                    Items:
                    [
                        new EndpointExecutionItemStatus(
                            "act-0001",
                            RelativeFilePath.Parse("a.bin"),
                            EndpointExecutionStatus.Succeeded,
                            Now.AddSeconds(1),
                            StagedPayloadPath: request.Items[0].DestinationStagedPayloadPath,
                            FinalDestinationPath: request.Items[0].FinalDestinationPath,
                            ExpectedChecksum: request.Items[0].PlanProof.ExpectedChecksum,
                            ActualChecksum: request.Items[0].PlanProof.ExpectedChecksum ?? new string('a', 64),
                            ChecksumAlgorithm: request.Items[0].PlanProof.ExpectedChecksumAlgorithm,
                            FinalSizeBytes: request.Items[0].PlanProof.ExpectedSizeBytes)
                    ]),
                new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    request.SourceEndpointId,
                    request.DestinationEndpointId,
                    request.RunId,
                    request.OperationId.Value,
                    EndpointExecutionStatus.Succeeded,
                    Now,
                    Now.AddSeconds(2),
                    Items: request.Items.Select(item => new EndpointExecutionItemStatus(
                        item.ActionId,
                        item.RelativePath,
                        EndpointExecutionStatus.Succeeded,
                        Now.AddSeconds(2),
                        StagedPayloadPath: item.DestinationStagedPayloadPath,
                        FinalDestinationPath: item.FinalDestinationPath,
                        ExpectedChecksum: item.PlanProof.ExpectedChecksum,
                        ActualChecksum: item.PlanProof.ExpectedChecksum ?? new string('a', 64),
                        ChecksumAlgorithm: item.PlanProof.ExpectedChecksumAlgorithm,
                        FinalSizeBytes: item.PlanProof.ExpectedSizeBytes)).ToArray())
            ]
        };
        var executor = BuildExecutor(client);
        var job = JobWith(
            CopyAction("act-0001", "a.bin", first),
            CopyAction("act-0002", "b.bin", second));

        await ((IEndpointPreconditionedStagedPlanExecutor)executor).ExecuteAsync(
            job,
            EndpointJobs,
            DispatchProof());

        var transitions = Events(job)
            .Select((ev, index) => new { ev.ActionId, ev.ToState, Index = index })
            .ToArray();
        var copied = Assert.Single(transitions, ev =>
            ev.ActionId == "act-0001" &&
            ev.ToState == ActionState.CopiedToStaging);
        Assert.DoesNotContain(transitions, ev =>
            ev.ActionId == "act-0001" &&
            ev.ToState == ActionState.CopyingToStaging &&
            ev.Index > copied.Index);
    }

    [Fact]
    public async Task ExecuteAsync_SourceBatchCanReusePreflightChecksumForDestinationProof()
    {
        var bytes = "prehashed"u8.ToArray();
        var expectedHash = Sha256Hex(bytes);
        var client = new RecordingEndpointExecutionWorkClient
        {
            SourceBatchStatusFactory = request => new EndpointExecutionStatusSnapshot(
                request.OperationId,
                request.SourceEndpointId,
                request.DestinationEndpointId,
                request.RunId,
                request.OperationId.Value,
                EndpointExecutionStatus.Succeeded,
                Now,
                Now,
                Items: request.Items.Select(item => new EndpointExecutionItemStatus(
                    item.ActionId,
                    item.RelativePath,
                    EndpointExecutionStatus.Succeeded,
                    Now,
                    StagedPayloadPath: item.DestinationStagedPayloadPath,
                    FinalDestinationPath: item.FinalDestinationPath,
                    ExpectedChecksum: item.PlanProof.ExpectedChecksum,
                    ActualChecksum: null,
                    ChecksumAlgorithm: item.PlanProof.ExpectedChecksumAlgorithm,
                    FinalSizeBytes: item.PlanProof.ExpectedSizeBytes)).ToArray())
        };
        var executor = BuildExecutor(client);
        var job = JobWith(CopyAction("act-0001", "a.bin", bytes));

        await ((IEndpointPreconditionedStagedPlanExecutor)executor).ExecuteAsync(
            job,
            EndpointJobs,
            DispatchProof());

        var destinationItem = Assert.Single(Assert.Single(client.DestinationBatchRequests).Items);
        Assert.Equal(expectedHash, destinationItem.ExpectedChecksum);
        Assert.Equal("SHA-256", destinationItem.ExpectedChecksumAlgorithm);
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog);
        Assert.Equal(ActionState.Finalized, Assert.Single(states).State);
    }

    [Fact]
    public async Task ExecuteAsync_WithoutDispatchPreconditions_FailsClosedBeforeEndpointDispatch()
    {
        var bytes = "blocked"u8.ToArray();
        var client = new RecordingEndpointExecutionWorkClient();
        var executor = BuildExecutor(client);
        var job = JobWith(CopyAction("act-0001", "file.bin", bytes));

        await executor.ExecuteAsync(job, EndpointJobs);

        Assert.Empty(client.SourceRequests);
        Assert.Empty(client.DestinationRequests);
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog);
        Assert.Equal(ActionState.Failed, Assert.Single(states).State);
        Assert.Contains(Events(job), e =>
            e.ToState == ActionState.Failed &&
            (e.Message ?? "").Contains("Destination-space proof", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ExecuteAsync_PreflightChecksumMismatchFailsDuringDestinationVerification()
    {
        var approvedBytes = "approved"u8.ToArray();
        var actualBytes = "changed!"u8.ToArray();
        var fs = BuildFileSystem("file.bin", actualBytes);
        var client = new LocalEndpointExecutionWorkClient(
            fs,
            new FakeHashCalculator(path => HashFromContent(fs, path)),
            new FakeClock(Now),
            UnrestrictedEndpointPathPolicy.Instance);
        var executor = BuildExecutor(client);
        var job = JobWith(CopyAction("act-0001", "file.bin", approvedBytes));

        await ((IEndpointPreconditionedStagedPlanExecutor)executor).ExecuteAsync(
            job,
            EndpointJobs,
            DispatchProof());

        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog);
        Assert.Equal(ActionState.DestinationVerificationFailed, Assert.Single(states).State);
        Assert.False(fs.HasFile(Path.Combine(RightRoot, "file.bin")));
        Assert.Contains(Events(job), e =>
            e.ToState == ActionState.DestinationVerificationFailed &&
            (e.Message ?? "").Contains("hash", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ExecuteAsync_DestinationVerificationMismatch_RecordsVerificationFailure()
    {
        var bytes = "payload"u8.ToArray();
        var checksum = Sha256Hex(bytes);
        var client = new RecordingEndpointExecutionWorkClient
        {
            SourceStatusFactory = request => SuccessfulSourceStatus(request, checksum),
            DestinationBatchStatusFactory = request => new EndpointExecutionStatusSnapshot(
                request.OperationId,
                EndpointIdentity.Parse("firebird"),
                request.DestinationEndpointId,
                request.RunId,
                request.OperationId.Value,
                EndpointExecutionStatus.Failed,
                Now,
                Now,
                Items: request.Items.Select(item => new EndpointExecutionItemStatus(
                    item.ActionId,
                    item.RelativePath,
                    EndpointExecutionStatus.DestinationVerificationFailed,
                    Now,
                    new EndpointFailureClassification(
                        EndpointFailureKind.EndpointReturnedError,
                        "Endpoint-local hash did not match expected."),
                    StagedPayloadPath: item.StagedPayloadPath,
                    FinalDestinationPath: item.FinalDestinationPath,
                    ExpectedChecksum: item.ExpectedChecksum,
                    ActualChecksum: "different",
                    ChecksumAlgorithm: item.ExpectedChecksumAlgorithm)).ToArray())
        };
        var executor = BuildExecutor(client);
        var job = JobWith(CopyAction("act-0001", "file.bin", bytes));

        await ((IEndpointPreconditionedStagedPlanExecutor)executor).ExecuteAsync(
            job,
            EndpointJobs,
            DispatchProof());

        Assert.Single(client.SourceBatchRequests);
        Assert.Single(client.DestinationBatchRequests);
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog);
        Assert.Equal(ActionState.DestinationVerificationFailed, Assert.Single(states).State);
    }

    [Fact]
    public async Task ExecuteAsync_DestinationBatchProgressDoesNotReopenFinalizedCurrentItem()
    {
        var first = "first-file"u8.ToArray();
        var second = "second-file"u8.ToArray();
        var client = new RecordingEndpointExecutionWorkClient
        {
            DestinationBatchStatusSequenceFactory = request =>
            [
                new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    EndpointIdentity.Parse("firebird"),
                    request.DestinationEndpointId,
                    request.RunId,
                    request.OperationId.Value,
                    EndpointExecutionStatus.DestinationVerifying,
                    Now,
                    Now.AddSeconds(1),
                    BytesProcessed: first.LongLength,
                    TotalBytesExpected: first.LongLength + second.LongLength,
                    CurrentActionId: "act-0001",
                    CurrentRelativePath: RelativeFilePath.Parse("a.bin"),
                    Items:
                    [
                        new EndpointExecutionItemStatus(
                            "act-0001",
                            RelativeFilePath.Parse("a.bin"),
                            EndpointExecutionStatus.Succeeded,
                            Now.AddSeconds(1),
                            StagedPayloadPath: request.Items[0].StagedPayloadPath,
                            FinalDestinationPath: request.Items[0].FinalDestinationPath,
                            ExpectedChecksum: request.Items[0].ExpectedChecksum,
                            ActualChecksum: request.Items[0].ExpectedChecksum ?? new string('a', 64),
                            ChecksumAlgorithm: request.Items[0].ExpectedChecksumAlgorithm,
                            FinalSizeBytes: request.Items[0].ExpectedSizeBytes)
                    ]),
                new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    EndpointIdentity.Parse("firebird"),
                    request.DestinationEndpointId,
                    request.RunId,
                    request.OperationId.Value,
                    EndpointExecutionStatus.Succeeded,
                    Now,
                    Now.AddSeconds(2),
                    Items: request.Items.Select(item => new EndpointExecutionItemStatus(
                        item.ActionId,
                        item.RelativePath,
                        EndpointExecutionStatus.Succeeded,
                        Now.AddSeconds(2),
                        StagedPayloadPath: item.StagedPayloadPath,
                        FinalDestinationPath: item.FinalDestinationPath,
                        ExpectedChecksum: item.ExpectedChecksum,
                        ActualChecksum: item.ExpectedChecksum ?? new string('a', 64),
                        ChecksumAlgorithm: item.ExpectedChecksumAlgorithm,
                        FinalSizeBytes: item.ExpectedSizeBytes)).ToArray())
            ]
        };
        var executor = BuildExecutor(client);
        var job = JobWith(
            CopyAction("act-0001", "a.bin", first),
            CopyAction("act-0002", "b.bin", second));

        await ((IEndpointPreconditionedStagedPlanExecutor)executor).ExecuteAsync(
            job,
            EndpointJobs,
            DispatchProof());

        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog);
        Assert.All(states, state => Assert.Equal(ActionState.Finalized, state.State));
        var transitions = Events(job)
            .Select((ev, index) => new { ev.ActionId, ev.ToState, Index = index })
            .ToArray();
        var finalized = Assert.Single(transitions, ev =>
            ev.ActionId == "act-0001" &&
            ev.ToState == ActionState.Finalized);
        Assert.DoesNotContain(transitions, ev =>
            ev.ActionId == "act-0001" &&
            ev.ToState == ActionState.DestinationVerifying &&
            ev.Index > finalized.Index);
    }

    [Fact]
    public async Task ExecuteAsync_RecordsEndpointHashProgressAsJobProgressEvents()
    {
        var bytes = "payload"u8.ToArray();
        var checksum = Sha256Hex(bytes);
        var client = new RecordingEndpointExecutionWorkClient
        {
            SourceStatusSequenceFactory = request =>
            [
                new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    request.SourceEndpointId,
                    request.DestinationEndpointId,
                    request.RunId,
                    request.ActionId,
                    EndpointExecutionStatus.SourceProving,
                    Now,
                    Now.AddSeconds(1),
                    StagedPayloadPath: request.DestinationStagedPayloadPath,
                    FinalDestinationPath: request.FinalDestinationPath,
                    ExpectedChecksum: request.PlanProof.ExpectedChecksum,
                    ChecksumAlgorithm: request.PlanProof.ExpectedChecksumAlgorithm,
                    BytesProcessed: 3,
                    TotalBytesExpected: bytes.LongLength),
                SuccessfulSourceStatus(request, checksum)
            ],
            DestinationStatusSequenceFactory = request =>
            [
                new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    EndpointIdentity.Parse("firebird"),
                    request.DestinationEndpointId,
                    request.RunId,
                    request.ActionId,
                    EndpointExecutionStatus.DestinationVerifying,
                    Now,
                    Now.AddSeconds(2),
                    StagedPayloadPath: request.StagedPayloadPath,
                    FinalDestinationPath: request.FinalDestinationPath,
                    ExpectedChecksum: request.ExpectedChecksum,
                    ChecksumAlgorithm: request.ExpectedChecksumAlgorithm,
                    BytesProcessed: 4,
                    TotalBytesExpected: bytes.LongLength),
                new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    EndpointIdentity.Parse("firebird"),
                    request.DestinationEndpointId,
                    request.RunId,
                    request.ActionId,
                    EndpointExecutionStatus.Succeeded,
                    Now,
                    Now.AddSeconds(3),
                    StagedPayloadPath: request.StagedPayloadPath,
                    FinalDestinationPath: request.FinalDestinationPath,
                    ExpectedChecksum: request.ExpectedChecksum,
                    ActualChecksum: request.ExpectedChecksum,
                    ChecksumAlgorithm: request.ExpectedChecksumAlgorithm,
                    FinalSizeBytes: request.ExpectedSizeBytes)
            ]
        };
        var executor = BuildExecutor(client);
        var job = JobWith(CopyAction("act-0001", "file.bin", bytes));

        await ((IEndpointPreconditionedStagedPlanExecutor)executor).ExecuteAsync(
            job,
            EndpointJobs,
            DispatchProof());

        var events = Events(job);
        Assert.Contains(events, e =>
            e.ToState == ActionState.CopiedToStaging &&
            e.Details?.TryGetValue("bytes", out var copied) == true &&
            copied == bytes.LongLength.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains(events, e => e.ToState == ActionState.Finalized);
    }

    [Fact]
    public async Task ExecuteAsync_WhenCancelledDuringEndpointWait_DoesNotCancelEndpointOperationImplicitly()
    {
        var bytes = "cancel-me"u8.ToArray();
        var client = new BlockingEndpointExecutionWorkClient();
        var executor = BuildExecutor(client);
        var job = JobWith(CopyAction("act-0001", "file.bin", bytes));
        using var cts = new CancellationTokenSource();

        var execute = ((IEndpointPreconditionedStagedPlanExecutor)executor).ExecuteAsync(
            job,
            EndpointJobs,
            DispatchProof(),
            cts.Token);

        await client.FirstStatusPoll.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execute);

        Assert.Empty(client.CancelledOperations);
        Assert.DoesNotContain(Events(job), e =>
            (e.Message ?? "").Contains("Cancellation requested", StringComparison.OrdinalIgnoreCase));
    }

    private static EndpointCoordinatedStagedExecutor BuildExecutor(IEndpointExecutionWorkClient client) =>
        BuildExecutor(client, new FakeClock(Now));

    private static EndpointCoordinatedStagedExecutor BuildExecutor(
        IEndpointExecutionWorkClient client,
        IClock clock,
        EndpointPathNamespaces? paths = null) =>
        new(
            client,
            clock,
            new EndpointCoordinatedStagedExecutorOptions
            {
                PollInterval = TimeSpan.FromMilliseconds(1),
                PathNamespaces = paths ?? EndpointPathNamespaces.Shared,
                PerActionTimeout = TimeSpan.FromSeconds(5)
            });

    private static FakeFileSystem BuildFileSystem(string relativePath, byte[] sourceBytes)
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(LeftRoot);
        fs.AddDirectory(RightRoot);
        fs.AddDirectory(EndpointJobs);
        fs.AddFile(Path.Combine(LeftRoot, relativePath), sourceBytes, PlannedAt);
        return fs;
    }

    private static JobHandle JobWith(params SyncAction[] actions) => JobWithNamespaces(null, actions);

    private static JobHandle JobWithNamespaces(string? pathRevision, params SyncAction[] actions)
    {
        var plan = new SyncPlan
        {
            RunIdCandidate = "run-endpoint-exec",
            LeftRoot = LeftRoot,
            RightRoot = RightRoot,
            EndpointPathRevision = pathRevision,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = Now,
            Actions = actions
        };

        return new JobHandle
        {
            RunId = plan.RunIdCandidate,
            JobFolder = @"C:\Jobs\run-endpoint-exec",
            Metadata = new JobMetadata { RunId = plan.RunIdCandidate, CreatedAt = Now },
            Plan = plan,
            EventLog = new FakeActionEventLog()
        };
    }

    private static IReadOnlyList<ActionEvent> Events(JobHandle job) =>
        ((FakeActionEventLog)job.EventLog).Events;

    private static SyncAction CopyAction(string actionId, string relativePath, byte[] bytes) => new()
    {
        ActionId = actionId,
        RelativePath = RelativeFilePath.Parse(relativePath),
        Type = SyncActionType.CopyNew,
        Reason = ActionReason.MissingRight,
        ExpectedSizeBytes = bytes.LongLength,
        ExpectedLastModifiedUtc = PlannedAt,
        ExpectedChecksum = Sha256Hex(bytes),
        ExpectedChecksumAlgorithm = "SHA-256"
    };

    private static EndpointExecutionDispatchPreconditions DispatchProof() =>
        new(
            DestinationSpaceProofSatisfied: true,
            PlanSafetyProofSatisfied: true,
            ProofId: "submission-run-endpoint-exec");

    private static HashOutcome HashFromContent(FakeFileSystem fs, string path)
    {
        if (!fs.HasFile(path))
            return new HashOutcome("SHA-256", null, FileStatus.Error);

        return new HashOutcome("SHA-256", Sha256Hex(fs.GetContent(path)), FileStatus.Ok);
    }

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    private static EndpointExecutionStatusSnapshot SuccessfulSourceStatus(
        EndpointSourcePushRequest request,
        string checksum) =>
        new(
            request.OperationId,
            request.SourceEndpointId,
            request.DestinationEndpointId,
            request.RunId,
            request.ActionId,
            EndpointExecutionStatus.Succeeded,
            Now,
            Now,
            StagedPayloadPath: request.DestinationStagedPayloadPath,
            FinalDestinationPath: request.FinalDestinationPath,
            ExpectedChecksum: request.PlanProof.ExpectedChecksum,
            ActualChecksum: checksum,
            ChecksumAlgorithm: request.PlanProof.ExpectedChecksumAlgorithm,
            FinalSizeBytes: request.PlanProof.ExpectedSizeBytes);

    // Records endpoint execution work client interactions so the test can assert what was sent.
    private sealed class RecordingEndpointExecutionWorkClient : IEndpointExecutionWorkClient
    {
        private readonly Dictionary<EndpointOperationId, EndpointExecutionStatusSnapshot> _statuses = [];
        private readonly Dictionary<EndpointOperationId, Queue<EndpointExecutionStatusSnapshot>> _statusSequences = [];

        public List<EndpointSourcePushRequest> SourceRequests { get; } = [];
        public List<EndpointDestinationVerifyFinalizeRequest> DestinationRequests { get; } = [];
        public List<EndpointSourceTransferBatchRequest> SourceBatchRequests { get; } = [];
        public string? Fault { get; init; }
        public List<EndpointDestinationVerifyFinalizeBatchRequest> DestinationBatchRequests { get; } = [];
        public List<string> CallLog { get; } = [];

        public Func<EndpointSourcePushRequest, EndpointExecutionStatusSnapshot>? SourceStatusFactory { get; init; }
        public Func<EndpointDestinationVerifyFinalizeRequest, EndpointExecutionStatusSnapshot>? DestinationStatusFactory { get; init; }
        public Func<EndpointSourcePushRequest, IReadOnlyList<EndpointExecutionStatusSnapshot>>? SourceStatusSequenceFactory { get; init; }
        public Func<EndpointDestinationVerifyFinalizeRequest, IReadOnlyList<EndpointExecutionStatusSnapshot>>? DestinationStatusSequenceFactory { get; init; }
        public Func<EndpointSourceTransferBatchRequest, EndpointExecutionStatusSnapshot>? SourceBatchStatusFactory { get; init; }
        public Func<EndpointDestinationVerifyFinalizeBatchRequest, EndpointExecutionStatusSnapshot>? DestinationBatchStatusFactory { get; init; }
        public Func<EndpointSourceTransferBatchRequest, IReadOnlyList<EndpointExecutionStatusSnapshot>>? SourceBatchStatusSequenceFactory { get; init; }
        public Func<EndpointDestinationVerifyFinalizeBatchRequest, IReadOnlyList<EndpointExecutionStatusSnapshot>>? DestinationBatchStatusSequenceFactory { get; init; }

        public Task<EndpointOperationSubmission> SubmitSourcePushAsync(
            EndpointSourcePushRequest request,
            CancellationToken cancellationToken = default)
        {
            CallLog.Add("submit-source");
            SourceRequests.Add(request);
            if (SourceStatusSequenceFactory?.Invoke(request) is { } sourceSequence)
                _statusSequences[request.OperationId] = new Queue<EndpointExecutionStatusSnapshot>(sourceSequence);
            else
                _statuses[request.OperationId] = SourceStatusFactory?.Invoke(request) ??
                    SuccessfulSourceStatus(request, request.PlanProof.ExpectedChecksum ?? new string('a', 64));
            return Task.FromResult(new EndpointOperationSubmission(
                request.OperationId,
                request.SourceEndpointId,
                request.OperationKind,
                EndpointOperationStatus.Running,
                Now));
        }

        public Task<EndpointOperationSubmission> SubmitSourceTransferBatchAsync(
            EndpointSourceTransferBatchRequest request,
            CancellationToken cancellationToken = default)
        {
            CallLog.Add("submit-source-batch");
            SourceBatchRequests.Add(request);
            if (Fault == "source published")
                throw new InvalidDataException(Fault);
            if (SourceBatchStatusSequenceFactory?.Invoke(request) is { } sourceSequence)
            {
                _statusSequences[request.OperationId] = new Queue<EndpointExecutionStatusSnapshot>(sourceSequence);
            }
            else
            {
                _statuses[request.OperationId] = SourceBatchStatusFactory?.Invoke(request) ?? new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    request.SourceEndpointId,
                    request.DestinationEndpointId,
                    request.RunId,
                    ActionId: request.OperationId.Value,
                    EndpointExecutionStatus.Succeeded,
                    Now,
                    Now,
                    Items: request.Items.Select(item => new EndpointExecutionItemStatus(
                        item.ActionId,
                        item.RelativePath,
                        EndpointExecutionStatus.Succeeded,
                        Now,
                        StagedPayloadPath: item.DestinationStagedPayloadPath,
                        FinalDestinationPath: item.FinalDestinationPath,
                        ExpectedChecksum: item.PlanProof.ExpectedChecksum,
                        ActualChecksum: item.PlanProof.ExpectedChecksum ?? new string('a', 64),
                        ChecksumAlgorithm: item.PlanProof.ExpectedChecksumAlgorithm,
                        FinalSizeBytes: item.PlanProof.ExpectedSizeBytes)).ToArray());
            }
            return Task.FromResult(new EndpointOperationSubmission(
                request.OperationId,
                request.SourceEndpointId,
                request.OperationKind,
                EndpointOperationStatus.Running,
                Now));
        }

        public Task<EndpointOperationSubmission> SubmitDestinationVerifyFinalizeAsync(
            EndpointDestinationVerifyFinalizeRequest request,
            CancellationToken cancellationToken = default)
        {
            CallLog.Add("submit-destination");
            DestinationRequests.Add(request);
            if (DestinationStatusSequenceFactory?.Invoke(request) is { } destinationSequence)
                _statusSequences[request.OperationId] = new Queue<EndpointExecutionStatusSnapshot>(destinationSequence);
            else
                _statuses[request.OperationId] = DestinationStatusFactory?.Invoke(request) ??
                    new EndpointExecutionStatusSnapshot(
                        request.OperationId,
                        EndpointIdentity.Parse("firebird"),
                        request.DestinationEndpointId,
                        request.RunId,
                        request.ActionId,
                        EndpointExecutionStatus.Succeeded,
                        Now,
                        Now,
                        StagedPayloadPath: request.StagedPayloadPath,
                        FinalDestinationPath: request.FinalDestinationPath,
                        ExpectedChecksum: request.ExpectedChecksum,
                        ActualChecksum: request.ExpectedChecksum,
                        ChecksumAlgorithm: request.ExpectedChecksumAlgorithm,
                        FinalSizeBytes: request.ExpectedSizeBytes);
            return Task.FromResult(new EndpointOperationSubmission(
                request.OperationId,
                request.DestinationEndpointId,
                request.OperationKind,
                EndpointOperationStatus.Running,
                Now));
        }

        public Task<EndpointOperationSubmission> SubmitDestinationVerifyFinalizeBatchAsync(
            EndpointDestinationVerifyFinalizeBatchRequest request,
            CancellationToken cancellationToken = default)
        {
            CallLog.Add("submit-destination-batch");
            DestinationBatchRequests.Add(request);
            if (Fault == "destination published")
                throw new InvalidDataException(Fault);
            if (DestinationBatchStatusSequenceFactory?.Invoke(request) is { } destinationSequence)
            {
                _statusSequences[request.OperationId] = new Queue<EndpointExecutionStatusSnapshot>(destinationSequence);
            }
            else
            {
                _statuses[request.OperationId] = DestinationBatchStatusFactory?.Invoke(request) ?? new EndpointExecutionStatusSnapshot(
                    request.OperationId,
                    request.SourceEndpointId,
                    request.DestinationEndpointId,
                    request.RunId,
                    ActionId: request.OperationId.Value,
                    EndpointExecutionStatus.Succeeded,
                    Now,
                    Now,
                    Items: request.Items.Select(item => new EndpointExecutionItemStatus(
                        item.ActionId,
                        item.RelativePath,
                        EndpointExecutionStatus.Succeeded,
                        Now,
                        StagedPayloadPath: item.StagedPayloadPath,
                        FinalDestinationPath: item.FinalDestinationPath,
                        ExpectedChecksum: item.ExpectedChecksum,
                        ActualChecksum: item.ExpectedChecksum,
                        ChecksumAlgorithm: item.ExpectedChecksumAlgorithm,
                        FinalSizeBytes: item.ExpectedSizeBytes)).ToArray());
            }
            return Task.FromResult(new EndpointOperationSubmission(
                request.OperationId,
                request.DestinationEndpointId,
                request.OperationKind,
                EndpointOperationStatus.Running,
                Now));
        }

        public string GetSourceProofPath(
            EndpointIdentity sourceEndpointId,
            EndpointOperationId sourceOperationId,
            string actionId) =>
            EndpointJobLayout.EndpointSourceProofPath(
                @"H:\EndpointJobs",
                sourceOperationId.Value,
                actionId);

        public Task<EndpointExecutionStatusSnapshot?> GetExecutionStatusAsync(
            EndpointOperationId operationId,
            CancellationToken cancellationToken = default)
        {
            CallLog.Add($"status:{operationId.Value}");
            if (Fault == "observation")
                throw new KeyNotFoundException(Fault);
            if (_statusSequences.TryGetValue(operationId, out var sequence) && sequence.Count > 0)
            {
                var next = sequence.Dequeue();
                _statuses[operationId] = next;
                return Task.FromResult<EndpointExecutionStatusSnapshot?>(next);
            }

            _statuses.TryGetValue(operationId, out var status);
            return Task.FromResult<EndpointExecutionStatusSnapshot?>(status);
        }

        public Task<EndpointExecutionStatusSnapshot> CancelExecutionAsync(
            EndpointOperationId operationId,
            CancellationToken cancellationToken = default)
        {
            var status = _statuses[operationId].TransitionTo(EndpointExecutionStatus.Cancelled, Now);
            _statuses[operationId] = status;
            return Task.FromResult(status);
        }
    }

    // Controls timestamps in endpoint coordinated staged executor so the test can check time-dependent behavior.
    private sealed class AdvancingClock(DateTimeOffset initial) : IClock
    {
        private DateTimeOffset _now = initial;

        public DateTimeOffset UtcNow
        {
            get
            {
                _now = _now.AddSeconds(1);
                return _now;
            }
        }
    }

    // Holds endpoint execution work client work at a controlled boundary so the test can observe the in-flight state.
    private sealed class BlockingEndpointExecutionWorkClient : IEndpointExecutionWorkClient
    {
        private EndpointExecutionStatusSnapshot? _status;

        public TaskCompletionSource FirstStatusPoll { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<EndpointOperationId> CancelledOperations { get; } = [];

        public Task<EndpointOperationSubmission> SubmitSourcePushAsync(
            EndpointSourcePushRequest request,
            CancellationToken cancellationToken = default)
        {
            _status = EndpointExecutionStatusSnapshot.Queued(
                    request.OperationId,
                    request.SourceEndpointId,
                    request.DestinationEndpointId,
                    request.RunId,
                    request.ActionId,
                    Now)
                .TransitionTo(EndpointExecutionStatus.SourceProving, Now);
            return Task.FromResult(new EndpointOperationSubmission(
                request.OperationId,
                request.SourceEndpointId,
                request.OperationKind,
                EndpointOperationStatus.Running,
                Now));
        }

        public Task<EndpointOperationSubmission> SubmitSourceTransferBatchAsync(
            EndpointSourceTransferBatchRequest request,
            CancellationToken cancellationToken = default)
        {
            _status = new EndpointExecutionStatusSnapshot(
                request.OperationId,
                request.SourceEndpointId,
                request.DestinationEndpointId,
                request.RunId,
                request.OperationId.Value,
                EndpointExecutionStatus.SourceProving,
                Now,
                Now);
            return Task.FromResult(new EndpointOperationSubmission(
                request.OperationId,
                request.SourceEndpointId,
                request.OperationKind,
                EndpointOperationStatus.Running,
                Now));
        }

        public Task<EndpointOperationSubmission> SubmitDestinationVerifyFinalizeAsync(
            EndpointDestinationVerifyFinalizeRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<EndpointOperationSubmission> SubmitDestinationVerifyFinalizeBatchAsync(
            EndpointDestinationVerifyFinalizeBatchRequest request,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new EndpointOperationSubmission(
                request.OperationId,
                request.DestinationEndpointId,
                request.OperationKind,
                EndpointOperationStatus.Running,
                Now));
        }

        public string GetSourceProofPath(
            EndpointIdentity sourceEndpointId,
            EndpointOperationId sourceOperationId,
            string actionId) =>
            EndpointJobLayout.EndpointSourceProofPath(
                @"H:\EndpointJobs",
                sourceOperationId.Value,
                actionId);

        public async Task<EndpointExecutionStatusSnapshot?> GetExecutionStatusAsync(
            EndpointOperationId operationId,
            CancellationToken cancellationToken = default)
        {
            FirstStatusPoll.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return _status;
        }

        public Task<EndpointExecutionStatusSnapshot> CancelExecutionAsync(
            EndpointOperationId operationId,
            CancellationToken cancellationToken = default)
        {
            CancelledOperations.Add(operationId);
            _status = (_status ?? new EndpointExecutionStatusSnapshot(
                    operationId,
                    EndpointIdentity.Parse("firebird"),
                    EndpointIdentity.Parse("aegis"),
                    "run-endpoint-exec",
                    "act-0001",
                    EndpointExecutionStatus.Queued,
                    Now,
                    Now))
                .TransitionTo(
                    EndpointExecutionStatus.Cancelled,
                    Now,
                    new EndpointFailureClassification(EndpointFailureKind.Cancelled, "Cancelled by orchestrator."));
            return Task.FromResult(_status);
        }
    }
}
