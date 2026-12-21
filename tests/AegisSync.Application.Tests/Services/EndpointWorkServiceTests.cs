namespace AegisSync.Application.Tests;

// Verifies endpoint work service behavior against its callers' expectations.
public sealed class EndpointWorkServiceTests
{
    private const string DigestA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string DigestB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string JobsRoot = @"H:\EndpointJobs";
    private static readonly DateTimeOffset Now = new(2026, 6, 4, 22, 0, 0, TimeSpan.Zero);
    private readonly EndpointIdentity _endpointId = EndpointIdentity.Parse("aegis");

    [Fact]
    public async Task ProcessOneAsync_UnsignedRequestIsRejectedBeforeLocalIo()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        Queue(artifacts, fs, DestinationRequest("op-unsigned"));
        var hash = new FakeHashCalculator(DigestB);
        var service = BuildService(fs, artifacts, hash);

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        Assert.Empty(hash.RequestedPaths);
        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-unsigned"));
        Assert.Equal(EndpointOperationStatus.Rejected, result.Status);
        Assert.Contains("not signed", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProcessOneAsync_WrongEndpointIdIsRejectedBeforeLocalIo()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        Queue(artifacts, fs, Sign(DestinationRequest("op-wrong-endpoint") with
        {
            EndpointId = EndpointIdentity.Parse("firebird")
        }));
        var hash = new FakeHashCalculator(DigestB);
        var service = BuildService(fs, artifacts, hash);

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        Assert.Empty(hash.RequestedPaths);
        Assert.Equal(
            EndpointOperationStatus.Rejected,
            artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-wrong-endpoint")).Status);
    }

    [Fact]
    public async Task ProcessOneAsync_SourceMetadataDriftFailsBeforeCopy()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        fs.AddFile(@"C:\Left\file.bin", "changed"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(SourceRequest("op-source-drift") with
        {
            ExpectedSizeBytes = 100,
            ExpectedLastModifiedUtc = Now.AddMinutes(-5)
        }));
        var service = BuildService(fs, artifacts);

        await service.ProcessOneAsync(JobsRoot, EndpointIdentity.Parse("firebird"), UnrestrictedEndpointPathPolicy.Instance);

        Assert.False(fs.HasFile(ExpectedSourceStagedPath()));
        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-source-drift"));
        Assert.Equal(EndpointOperationStatus.Failed, result.Status);
        Assert.Contains("metadata", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProcessOneAsync_SourceTransferWithExpectedChecksumLeavesChecksumValidationToDestination()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        fs.AddFile(@"C:\Left\file.bin", "actual"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(SourceRequest("op-source-hash") with
        {
            ExpectedSizeBytes = 6,
            ExpectedLastModifiedUtc = Now,
            ExpectedChecksum = "not-the-actual-hash"
        }));
        var service = BuildService(fs, artifacts);

        await service.ProcessOneAsync(JobsRoot, EndpointIdentity.Parse("firebird"), UnrestrictedEndpointPathPolicy.Instance);

        Assert.True(fs.HasFile(ExpectedSourceStagedPath()));
        var result = artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-source-hash"));
        Assert.Equal(EndpointOperationStatus.Succeeded, result.Status);
        Assert.Equal("not-the-actual-hash", result.ExpectedChecksum);
        Assert.Null(result.ActualChecksum);
    }

    [Fact]
    public async Task ProcessOneAsync_SourceTransferReportsHashedStagingProgress()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        fs.AddFile(@"C:\Left\file.bin", "payload"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(SourceRequest("op-source-progress")));
        var service = BuildService(fs, artifacts);

        await service.ProcessOneAsync(JobsRoot, EndpointIdentity.Parse("firebird"), UnrestrictedEndpointPathPolicy.Instance);

        var progress = artifacts.ProgressAt(EndpointWorkProgressPath("op-source-progress"));
        Assert.Equal(EndpointOperationStatus.Running, progress.Status);
        Assert.Equal(7, progress.BytesProcessed);
        Assert.Equal(7, progress.TotalBytesExpected);
        Assert.Contains("hashed", progress.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProcessOneAsync_SourceTransferWithExpectedChecksumStagesWithoutHashingAgain()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var payload = "payload"u8.ToArray();
        var expectedHash = Sha256Hex(payload);
        fs.AddFile(@"C:\Left\file.bin", payload, Now);
        Queue(artifacts, fs, Sign(SourceRequest("op-source-prehashed") with
        {
            ExpectedChecksum = expectedHash,
            ExpectedChecksumAlgorithm = "SHA-256"
        }));
        var service = BuildService(fs, artifacts);

        await service.ProcessOneAsync(JobsRoot, EndpointIdentity.Parse("firebird"), UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(0, fs.CopyWithHashCallCount);
        Assert.Equal(1, fs.CopyWithoutHashCallCount);
        Assert.True(fs.HasFile(ExpectedSourceStagedPath()));
        var result = artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-source-prehashed"));
        Assert.Equal(expectedHash, result.ExpectedChecksum);
        Assert.Null(result.ActualChecksum);
    }

    [Fact]
    public async Task ProcessOneAsync_SourceTransferBatchStagesAllItemsAndWritesOneResult()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        fs.AddFile(@"C:\Left\a.bin", "alpha"u8.ToArray(), Now);
        fs.AddFile(@"C:\Left\b.bin", "beta"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(SourceBatchRequest("op-source-batch")));
        var service = BuildService(fs, artifacts);

        var outcome = await service.ProcessOneAsync(
            JobsRoot,
            EndpointIdentity.Parse("firebird"),
            UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Succeeded, outcome?.Status);
        Assert.True(fs.HasFile(@"H:\.AegisSyncStaging\a.bin"));
        Assert.True(fs.HasFile(@"H:\.AegisSyncStaging\b.bin"));
        var result = artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-source-batch"));
        Assert.Equal(EndpointOperationStatus.Succeeded, result.Status);
        Assert.NotNull(result.Items);
        Assert.Equal(["act-0001", "act-0002"], result.Items.Select(item => item.ActionId).ToArray());
        Assert.Equal(2, result.FileCount);
        var progress = artifacts.ProgressAt(EndpointWorkProgressPath("op-source-batch"));
        Assert.Equal("act-0002", progress.CurrentActionId);
        Assert.Equal("b.bin", progress.CurrentPath);
    }

    [Fact]
    public async Task ProcessOneAsync_CoalescesTimingAcrossTinyFilesAndKeepsEveryDurableSourceProof()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = SourceBatchRequest("op-coalesced");
        var template = request.Items![0];
        var items = Enumerable.Range(1, 64).Select(index =>
        {
            var name = $"item-{index:D3}.bin";
            var source = Path.Combine(@"C:\Left", name);
            fs.AddFile(source, "alpha"u8.ToArray(), Now);
            return template with
            {
                ActionId = $"act-{index:D4}",
                RelativePath = name,
                SourcePath = source,
                DestinationPath = Path.Combine(@"H:\Right", name),
                StagedPayloadPath = Path.Combine(@"H:\.AegisSyncStaging", name)
            };
        }).ToArray();
        Queue(artifacts, fs, Sign(request with { Items = items }));
        var service = BuildService(fs, artifacts, timeProvider: new FixedProgressTime());

        var result = await service.ProcessOneAsync(JobsRoot, EndpointIdentity.Parse("firebird"),
            UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Succeeded, result?.Status);
        Assert.Equal(items.Length, artifacts.SourceProofs.Count);
        Assert.Equal(2, artifacts.ProgressWriteCount);
        var timing = Assert.IsType<EndpointWorkerTiming>(artifacts.ProgressAt(EndpointWorkProgressPath("op-coalesced")).WorkerTiming);
        Assert.Equal(items.Length, timing.Completed.Tiny.Files);
        Assert.Equal(items.Length, timing.Work?.Settled.Tiny.Files);
    }

    [Theory]
    [InlineData("operation")]
    [InlineData("run")]
    [InlineData("action")]
    [InlineData("direction")]
    [InlineData("path")]
    [InlineData("digest")]
    [InlineData("size")]
    [InlineData("endpoint")]
    [InlineData("algorithm")]
    [InlineData("destination")]
    [InlineData("stage")]
    [InlineData("proof")]
    [InlineData("valid")]
    public async Task DestinationRestartRequiresMatchingSavedEvidence(string difference)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = DestinationBatchRequest("op-destination-restart");
        var item = draft.Items![0];
        var request = Sign(draft with { Items = [item] });
        var saved = ItemStateFor(request, item, EndpointWorkItemStatus.Succeeded) with { ActualChecksum = DigestA };
        var path = EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, request.OperationId.Value, item.ActionId);
        artifacts.ItemStates[path] = difference switch
        {
            "operation" => saved with { OperationId = EndpointOperationId.Parse("other") },
            "run" => saved with { RunId = "other" },
            "action" => saved with { ActionId = "other" },
            "direction" => saved with { SourceSide = EndpointSide.Right, DestinationSide = EndpointSide.Left },
            "path" => saved with { RelativePath = "other" },
            "digest" => saved with { ActualChecksum = "other" },
            "size" => saved with { FinalSizeBytes = 321 },
            "endpoint" => saved with { EndpointId = EndpointIdentity.Parse("firebird") },
            "algorithm" => saved with { ChecksumAlgorithm = "different" },
            "destination" => saved with { FinalDestinationPath = "different" },
            "stage" => saved with { StagedPayloadPath = "different" },
            "proof" => saved with { SourceProofPath = "different" },
            _ => saved
        };
        Queue(artifacts, fs, request);
        var outcome = await BuildService(fs, artifacts).ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance);
        Assert.Equal(difference == "valid" ? EndpointOperationStatus.Succeeded : EndpointOperationStatus.Failed, outcome?.Status);
        Assert.False(fs.HasFile(item.DestinationPath!));
    }

    [Theory]
    [InlineData(EndpointWorkItemStatus.Succeeded)]
    [InlineData(EndpointWorkItemStatus.StagingPayload)]
    public async Task ProcessOneAsync_SourceTransferBatchSkipsSucceededItemWithValidProof(EndpointWorkItemStatus status)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(SourceBatchRequest("op-source-skip"));
        var first = request.Items![0];
        var firstProofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-source-skip", first.ActionId);
        await artifacts.WriteSourceProofAsync(SourceProofFor(request, first, DigestA), firstProofPath);
        await artifacts.WriteItemStateAsync(
            ItemStateFor(request, first, status, sourceProofPath: firstProofPath) with
            {
                ActualChecksum = DigestA, ChecksumAlgorithm = "SHA-256"
            },
            EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, "op-source-skip", first.ActionId));
        fs.AddFile(@"C:\Left\b.bin", "beta"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts);

        var outcome = await service.ProcessOneAsync(
            JobsRoot,
            EndpointIdentity.Parse("firebird"),
            UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Succeeded, outcome?.Status);
        Assert.Equal(1, fs.CopyWithHashCallCount);
        Assert.False(fs.HasFile(@"H:\.AegisSyncStaging\a.bin"));
        Assert.True(fs.HasFile(@"H:\.AegisSyncStaging\b.bin"));
    }

    [Fact]
    public async Task PublishedProofSurvivesFailedSourceStateWriteAndReceiverConsumption()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore { FailNextSuccessWrite = true };
        var request = Sign(SourceBatchRequest("op-source-state-write"));
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        fs.AddFile(@"C:\Left\a.bin", "alpha"u8.ToArray(), Now);
        fs.AddFile(@"C:\Left\b.bin", "beta"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts);

        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        var proof = Assert.Single(artifacts.SourceProofs);
        var staged = request.Items![0].StagedPayloadPath!;
        fs.Move(staged, @"H:\Right\a.bin", overwrite: false);
        fs.AddFile(@"C:\Left\a.bin", "changed"u8.ToArray(), Now.AddSeconds(1));

        var restarted = BuildService(fs, artifacts, clock: new FakeClock(Now.AddSeconds(1)));
        Assert.Equal(EndpointOperationStatus.Succeeded, (await restarted.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.Same(proof.Value, artifacts.SourceProofs[proof.Key]);
        Assert.False(fs.HasFile(staged));
        Assert.Equal(2, fs.CopyWithHashCallCount);
    }

    [Fact]
    public async Task ProcessOneAsync_SourceTransferBatchRetriesInterruptedItemWithoutIncrementingAttempt()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(SourceBatchRequest("op-source-interrupted"));
        var first = request.Items![0];
        await artifacts.WriteItemStateAsync(
            ItemStateFor(request, first, EndpointWorkItemStatus.StagingPayload),
            EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, "op-source-interrupted", first.ActionId));
        fs.AddFile(@"C:\Left\a.bin", "alpha"u8.ToArray(), Now);
        fs.AddFile(@"C:\Left\b.bin", "beta"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts);

        await service.ProcessOneAsync(
            JobsRoot,
            EndpointIdentity.Parse("firebird"),
            UnrestrictedEndpointPathPolicy.Instance);

        var state = await artifacts.TryReadItemStateAsync(
            EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, "op-source-interrupted", first.ActionId));
        Assert.NotNull(state);
        Assert.Equal(EndpointWorkItemStatus.Succeeded, state.Status);
        Assert.Equal(0, state.AttemptCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LockedFirstFileDoesNotPreventIndependentTransferAndResumesAfterRestart(bool source)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = source ? SourceBatchRequest("op-lock-source") : DestinationBatchRequest("op-lock-dest");
        if (!source)
            draft = draft with
            {
                Items = draft.Items!.Select(item => item with
                {
                    ExpectedChecksum = null,
                    SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-proof", item.ActionId)
                }).ToArray()
            };
        var request = Sign(draft);
        if (!source)
            foreach (var item in request.Items!)
                await artifacts.WriteSourceProofAsync(SourceProofFor(request, item, DigestA), item.SourceProofPath!);
        var first = request.Items![0];
        var second = request.Items[1];
        var hash = new FakeHashCalculator(DigestA);
        var locked = true;
        var error = new FileBusyException("a.bin", new IOException("Sharing violation"));
        if (source)
        {
            fs.AddFile(first.SourcePath!, "alpha"u8.ToArray(), Now);
            fs.AddFile(second.SourcePath!, "beta"u8.ToArray(), Now);
            fs.BeforeCopyAsync = _ => locked && fs.CopyWithHashCallCount == 1
                ? Task.FromException(error) : Task.CompletedTask;
        }
        else
        {
            fs.AddFile(first.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
            fs.AddFile(second.StagedPayloadPath!, "beta"u8.ToArray(), Now);
            hash.OnCompute = (path, _) =>
            {
                if (locked && path == first.StagedPayloadPath) throw error;
            };
        }
        Queue(artifacts, fs, request);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        var pending = await BuildService(fs, artifacts, hash).ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Running, pending?.Status);
        Assert.Contains("lock", pending!.Message, StringComparison.OrdinalIgnoreCase);
        var state = await artifacts.TryReadItemStateAsync(
            EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, request.OperationId.Value, first.ActionId));
        Assert.NotNull(state);
        Assert.Equal(0, state.AttemptCount);
        Assert.True(fs.HasFile(source ? second.StagedPayloadPath! : second.DestinationPath!));
        Assert.False(fs.HasFile(source ? first.StagedPayloadPath! : first.DestinationPath!));
        locked = false;
        var restarted = BuildService(fs, artifacts, hash, clock: new FakeClock(Now.AddSeconds(35)));
        var done = await restarted.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Succeeded, done?.Status);
        Assert.Equal(3, source ? fs.CopyWithHashCallCount : hash.RequestedPaths.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SingleFileRequestCannotTouchExpiredFileOnRestart(bool source)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(source ? SourceRequest("op-held-source") : DestinationRequest("op-held-target"));
        var hash = new FakeHashCalculator(DigestA);
        var error = new FileBusyException("file.bin", new IOException("Sharing violation"));
        fs.AddFile(source ? request.SourcePath! : request.StagedPayloadPath!, "payload"u8.ToArray(), Now);
        fs.BeforeCopyAsync = _ => Task.FromException(error);
        hash.OnCompute = (_, _) => throw error;
        Queue(artifacts, fs, request);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        var waiting = await BuildService(fs, artifacts, hash).ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Running, waiting?.Status);
        fs.BeforeCopyAsync = null;
        hash.OnCompute = null;
        var scheduler = new RecordingEndpointVolumeWorkScheduler();
        var restarted = BuildService(fs, artifacts, hash, volumeScheduler: scheduler, clock: new FakeClock(Now.AddMonths(6)));
        var result = await restarted.ProcessOneAsync(JobsRoot, request.EndpointId, new PathAllowlist([@"C:\unrelated"]));
        Assert.Empty(scheduler.Items);
        Assert.Equal(EndpointOperationStatus.Failed, result?.Status);
        Assert.Equal(EndpointFailureKind.FileLocked, Assert.Single(artifacts.Results.Values).FailureKind);
        Assert.Equal(1, source ? fs.CopyWithHashCallCount : hash.RequestedPaths.Count);
        Assert.False(fs.HasFile(request.DestinationPath!));
    }

    private sealed class TestVolumes : IEndpointVolumeIdentityResolver
    {
        public string ResolveLaneKey(string localPath) => Path.GetPathRoot(localPath)!;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FourParkedScansAllowFifthInSameLaunchButNoOtherLaunch(bool release)
    {
        var clock = new BatchClock();
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"H:\Right");
        var artifacts = new FakeEndpointWorkArtifactStore();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fifth = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var otherReturning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fs.BeforeMove = (from, to) =>
        {
            if (from == WorkingPath("op-other") && to == IncomingPath("op-other"))
                otherReturning.TrySetResult();
        };
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var successes = 0;
        var unlocked = false;
        var hash = new FakeHashCalculator(_ =>
        {
            if (Volatile.Read(ref unlocked))
                return new HashOutcome("SHA-256", DigestA, FileStatus.Ok);
            if (++calls == 4)
                held.TrySetResult();
            throw new FileBusyException(@"H:\Right\a.bin", new IOException("Sharing violation"));
        });
        var scan = new ScanService(new FakeFileSystemReader([
            new FileSystemEntry(RelativeFilePath.Parse("a.bin"), @"H:\Right\a.bin", 5, Now)
        ]), hash, new FakeManifestWriter(), clock);
        var scheduler = new EndpointVolumeWorkScheduler(new TestVolumes());
        var service = BuildService(fs, artifacts, hash, scan, scheduler, clock: clock);
        var runner = new EndpointWorkRunner(service, TimeSpan.FromMilliseconds(10));
        for (var i = 1; i <= 4; i++)
            Queue(artifacts, fs, Sign(PreparationRequest($"op-held-{i}") with { RunId = "prep-1", ComputeHash = true }));
        runner.OnProcessed += result =>
        {
            if (result.Status != EndpointOperationStatus.Succeeded)
                return;
            successes++;
            if (result.ActionId == "op-fifth")
                fifth.TrySetResult();
            if (successes == 5)
                finished.TrySetResult();
        };
        var running = runner.RunAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance, limit.Token);
        try
        {
            await held.Task.WaitAsync(limit.Token);
            var idle = PreparationRequest("op-fifth") with
            {
                RunId = "prep-1", RootPath = @"I:\Idle", AllowMissingAsEmpty = true
            };
            foreach (var scanRequest in new[] { idle, idle with
                { RunId = "prep-2", OperationId = EndpointOperationId.Parse("op-other") } })
            {
                var path = IncomingPath(scanRequest.OperationId.Value);
                await artifacts.WriteRequestAsync(Sign(scanRequest), path, limit.Token);
                fs.AddFile(path, "{}"u8.ToArray(), Now);
            }
            await fifth.Task.WaitAsync(TimeSpan.FromSeconds(3), limit.Token);
            // Shutdown can interrupt a claim while it is still in Working. Require the admission
            // decision before cancellation so the test observes the busy launch being returned.
            await otherReturning.Task.WaitAsync(limit.Token);
            Assert.Equal(1, successes);
            Assert.True(fs.HasFile(WorkingPath("op-other")) || fs.HasFile(IncomingPath("op-other")));
            if (release)
            {
                Volatile.Write(ref unlocked, true);
                await finished.Task.WaitAsync(limit.Token);
            }
        }
        finally
        {
            await limit.CancelAsync();
            await running;
        }
        Assert.Equal(release ? 5 : 1, successes);
        Assert.True(fs.HasFile(IncomingPath("op-other")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestartDiscardsCursorBeyondAnExpiredRowAndNeverTouchesItsPayload(bool corrupt)
    {
        var clock = new BatchClock();
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(ThreeTransfers(false));
        var hash = new FakeHashCalculator(DigestA);
        var ct = TestContext.Current.CancellationToken;
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        foreach (var item in request.Items!)
        {
            fs.AddFile(item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
            await artifacts.WriteSourceProofAsync(SourceProofFor(request, item, DigestA), item.SourceProofPath!);
        }
        var held = request.Items[1];
        hash.OnCompute = (path, _) =>
        {
            if (path == held.StagedPayloadPath)
                throw new FileBusyException(path, new IOException("Sharing violation"));
        };
        Queue(artifacts, fs, request);
        var waiting = await BuildService(fs, artifacts, hash, clock: clock)
            .ProcessOneAsync(JobsRoot, request.EndpointId, policy, ct);
        Assert.Equal(EndpointOperationStatus.Running, waiting?.Status);
        artifacts.LoseCursor(corrupt);
        clock.UtcNow = Now.AddMinutes(11);
        hash.OnCompute = null;
        hash.RequestedPaths.Clear();
        var restarted = BuildService(fs, artifacts, hash, clock: clock);
        async Task<ProcessOutcome?> Poll() => await restarted.ProcessOneAsync(JobsRoot, request.EndpointId, policy, ct);
        if (corrupt)
            Assert.Contains("rebuild its cursor", (await Poll())?.Message);
        Assert.Contains("Settling expired", (await Poll())?.Message);
        Assert.Equal(EndpointOperationStatus.Failed, (await Poll())?.Status);
        var rows = Assert.Single(artifacts.Results.Values).Items!;
        Assert.Equal(3, rows.Count);
        Assert.Equal(2, rows.Count(r => r.Status == EndpointOperationStatus.Succeeded));
        Assert.Equal(EndpointFailureKind.FileLocked, Assert.Single(rows, r => r.ActionId == held.ActionId).FailureKind);
        Assert.Empty(hash.RequestedPaths);
        Assert.False(fs.HasFile(held.DestinationPath!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetryHintCannotPublishFromMissingOrChangedSiblingProof(bool remove)
    {
        var clock = new BatchClock();
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(ThreeTransfers(true));
        var ct = TestContext.Current.CancellationToken;
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        foreach (var item in request.Items!)
            fs.AddFile(item.SourcePath!, "alpha"u8.ToArray(), Now);
        fs.ContentMutatorBeforeCopy = (path, _) => path == request.Items[0].SourcePath
            ? throw new FileBusyException(path, new IOException("Sharing violation")) : "alpha"u8.ToArray();
        Queue(artifacts, fs, request);
        var worker = BuildService(fs, artifacts, clock: clock);
        var held = await worker.ProcessOneAsync(JobsRoot, request.EndpointId, policy, ct);
        Assert.Equal(EndpointOperationStatus.Running, held?.Status);
        var (key, saved) = artifacts.SourceProofs.First();
        if (remove)
            artifacts.SourceProofs.Remove(key);
        else
            artifacts.SourceProofs[key] = saved with { RunId = "foreign" };
        fs.ContentMutatorBeforeCopy = null;
        clock.UtcNow = Now.AddSeconds(35);
        var outcome = await worker.ProcessOneAsync(JobsRoot, request.EndpointId, policy, ct);
        Assert.Equal(EndpointOperationStatus.Failed, outcome?.Status);
        Assert.Equal(EndpointOperationStatus.Failed, Assert.Single(artifacts.Results.Values).Status);
        Assert.Equal(4, fs.CopyWithHashCallCount);
    }

    [Fact]
    public async Task RepeatedLockWorkPreservesEveryRow()
    {
        bool large = Environment.GetEnvironmentVariable("AEGISSYNC_WAIT_STRESS") == "1";
        int rows = large ? 2_000 : 32;
        foreach (var count in large ? new[] { 1, 100, 1_000 } : [1])
        {
            foreach (var start in new[] { 0, rows - count })
            {
                foreach (var source in new[] { true, false })
                    await MeasureRetryAsync(rows, count, start, source);
                if (large)
                    await MeasureScanAsync(rows, count, start);
            }
        }
    }

    private static async Task MeasureRetryAsync(int rows, int count, int start, bool source)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var clock = new BatchClock();
        var draft = source ? SourceBatchRequest("op-cost-source") : DestinationBatchRequest("op-cost-destination");
        var template = draft.Items![0];
        var items = Enumerable.Range(0, rows).Select(index =>
        {
            var id = $"act-{index:D5}";
            var name = id + ".bin";
            return template with
            {
                ActionId = id, RelativePath = name, SourcePath = source ? Path.Combine(@"C:\Left", name) : null,
                StagedPayloadPath = Path.Combine(@"H:\.AegisSyncStaging", name),
                DestinationPath = Path.Combine(@"H:\Right", name), ExpectedChecksum = null,
                SourceProofPath = source ? null : EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-proof", id)
            };
        }).ToArray();
        var request = Sign(draft with { Items = items });
        var hash = new FakeHashCalculator(DigestA);
        string Payload(EndpointWorkItem item) => source ? item.SourcePath! : item.StagedPayloadPath!;
        var held = items.Skip(start).Take(count).Select(Payload).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bytes = "alpha"u8.ToArray();
        foreach (var item in items)
        {
            fs.AddFile(Payload(item), bytes, Now);
            if (!source)
                await artifacts.WriteSourceProofAsync(SourceProofFor(request, item, DigestA), item.SourceProofPath!);
        }
        void Check(string path)
        {
            if (held.Contains(path))
                throw new FileBusyException(path, new IOException("Sharing violation"));
        }
        fs.ContentMutatorBeforeCopy = (path, _) => { Check(path); return bytes; };
        hash.OnCompute = (path, _) => Check(path);
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts, hash, clock: clock);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        var ct = TestContext.Current.CancellationToken;
        var first = await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy, ct);
        Assert.Equal(EndpointOperationStatus.Running, first?.Status);
        Assert.Equal(rows - count, artifacts.ItemStates.Values.Count(s => s.Status == EndpointWorkItemStatus.Succeeded));
        var reads = artifacts.RowReads;
        var proofs = artifacts.ProofReads.Values.Sum();
        var allocated = GC.GetTotalAllocatedBytes(true);
        clock.UtcNow = Now.AddSeconds(35);
        var retry = await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy, ct);
        Assert.Equal(EndpointOperationStatus.Running, retry?.Status);
        var rowReads = artifacts.RowReads - reads;
        var proofReads = artifacts.ProofReads.Values.Sum() - proofs;
        var allocation = GC.GetTotalAllocatedBytes(true) - allocated;
        Assert.InRange(rowReads, 1, count);
        Assert.InRange(proofReads, 0, count);
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"COST {(source ? "send" : "receive")} rows={rows} locks={count} start={start} state={rowReads} proof={proofReads} alloc={allocation} peak={process.PeakWorkingSet64}");
        held.Clear();
        clock.UtcNow = Now.AddSeconds(70);
        var done = await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy, ct);
        Assert.Equal(EndpointOperationStatus.Succeeded, done?.Status);
        Assert.Equal(rows, artifacts.ItemStates.Values.Count(s => s.Status == EndpointWorkItemStatus.Succeeded));
        Assert.Equal(rows + 2 * count, source ? fs.CopyWithHashCallCount : hash.RequestedPaths.Count);
    }

    private static async Task MeasureScanAsync(int rows, int count, int start)
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"H:\Right");
        var artifacts = new FakeEndpointWorkArtifactStore();
        var entries = Enumerable.Range(0, rows).Select(index =>
        {
            var file = $"entry-{index:D5}.bin";
            return new FileSystemEntry(RelativeFilePath.Parse(file), Path.Combine(@"H:\Right", file), 5, Now);
        }).ToArray();
        var held = entries.Skip(start).Take(count).Select(e => e.AbsolutePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hash = new FakeHashCalculator(DigestA);
        hash.OnCompute = (path, _) =>
        {
            if (held.Remove(path))
                throw new FileBusyException(path, new IOException("Sharing violation"));
        };
        var writer = new FakeManifestWriter();
        var scan = new ScanService(new FakeFileSystemReader(entries), hash, writer, new FakeClock(Now));
        var request = Sign(PreparationRequest("op-cost-scan") with { ComputeHash = true });
        Queue(artifacts, fs, request);
        var result = await BuildService(fs, artifacts, scanService: scan)
            .ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance, TestContext.Current.CancellationToken);
        Assert.Equal(EndpointOperationStatus.Succeeded, result?.Status);
        Assert.Equal(rows, writer.WrittenEntries.Count);
        Assert.Equal(rows + count, hash.RequestedPaths.Count);
        Assert.InRange(artifacts.LockBytes, 1, count * 500L);
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"COST scan rows={rows} locks={count} start={start} journalBytes={artifacts.LockBytes} peak={process.PeakWorkingSet64}");
    }

    [Theory]
    [InlineData(true, "transient")]
    [InlineData(false, "transient")]
    [InlineData(true, "persistent")]
    [InlineData(false, "persistent")]
    [InlineData(true, "denied")]
    [InlineData(false, "denied")]
    public async Task OnlyPayloadFaultsConsumeTheFailingRowsAttempts(bool source, string fault)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(ThreeTransfers(source));
        var hash = new FakeHashCalculator(DigestA);
        foreach (var item in request.Items!)
        {
            fs.AddFile(source ? item.SourcePath! : item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
            if (!source)
                await artifacts.WriteSourceProofAsync(SourceProofFor(request, item, DigestA), item.SourceProofPath!);
        }
        var calls = 0;
        var first = request.Items[0];
        void Check(string path)
        {
            if (path != (source ? first.SourcePath : first.StagedPayloadPath))
                return;
            calls++;
            if (fault == "denied")
                throw new UnauthorizedAccessException("Access refused to first payload.");
            if (fault == "persistent" || calls == 1)
                throw new IOException("Payload stream failure.");
        }
        fs.ContentMutatorBeforeCopy = (path, _) => { Check(path); return "alpha"u8.ToArray(); };
        hash.OnCompute = (path, _) => Check(path);
        Queue(artifacts, fs, request);
        var outcome = await BuildService(fs, artifacts, hash).ProcessOneAsync(JobsRoot, request.EndpointId,
            UnrestrictedEndpointPathPolicy.Instance, TestContext.Current.CancellationToken);
        var recovered = fault == "transient";
        Assert.Equal(recovered ? EndpointOperationStatus.Succeeded : EndpointOperationStatus.Failed, outcome?.Status);
        Assert.Equal(recovered ? 2 : 3, calls);
        var results = Assert.Single(artifacts.Results.Values).Items!;
        Assert.Equal(3, results.Count);
        Assert.Equal(recovered ? 1 : 3, results[0].AttemptCount);
        Assert.Equal(recovered, fs.HasFile(source ? first.StagedPayloadPath! : first.DestinationPath!));
        Assert.All(results.Skip(1), row =>
        {
            Assert.Equal(EndpointOperationStatus.Succeeded, row.Status);
            Assert.Equal(0, row.AttemptCount);
        });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, true, true)]
    public async Task SingleTransferRetriesOnlyPrecommitPayloadAccess(bool source, bool persistent, bool returned = false)
    {
        var request = Sign(source ? SourceRequest("op-one-send") : DestinationRequest("op-one-receive"));
        var fs = new FakeFileSystem();
        fs.AddFile(source ? request.SourcePath! : request.StagedPayloadPath!, "payload"u8.ToArray(), Now);
        var artifacts = new FakeEndpointWorkArtifactStore();
        var hash = new FakeHashCalculator(DigestA);
        var calls = 0;
        void Fault()
        {
            if (++calls == 1 || persistent)
                throw new IOException("Payload stream failure.");
        }
        if (returned)
        {
            hash.FixedOutcome = new HashOutcome("SHA-256", null, FileStatus.Error);
            hash.OnCompute = (_, _) => { calls++; };
        }
        else
            hash.OnCompute = (_, _) => Fault();
        fs.BeforeCopyAsync = _ => { Fault(); return Task.CompletedTask; };
        Queue(artifacts, fs, request);
        var done = await BuildService(fs, artifacts, hash).ProcessOneAsync(JobsRoot, request.EndpointId,
            UnrestrictedEndpointPathPolicy.Instance);
        Assert.Equal(persistent ? EndpointOperationStatus.Failed : EndpointOperationStatus.Succeeded, done?.Status);
        Assert.Equal(persistent ? 3 : 2, calls);
        Assert.Equal(!persistent, fs.HasFile(source ? request.StagedPayloadPath! : request.DestinationPath!));
    }

    private sealed class ContendedPolicy(string path) : IPathAllowlist
    {
        public IReadOnlyList<string> AllowedRoots => [];
        public bool RestrictedModeEnabled => true;
        public int Checks { get; private set; }

        public bool IsAllowed(string absolutePath)
        {
            if (path != absolutePath)
                return true;
            if (++Checks == 1)
                throw new FileBusyException(path, new IOException("Identity held."));
            return false;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task HeldIdentityIsRecheckedBeforeAnyRetryAndNeverAfterExpiry(bool stage, bool zero)
    {
        var request = Sign(DestinationRequest("op-held-policy") with { Waits = new(FileLockMinutes: zero ? 0 : 1) });
        var fs = new FakeFileSystem();
        fs.AddFile(request.StagedPayloadPath!, "payload"u8.ToArray(), Now);
        var artifacts = new FakeEndpointWorkArtifactStore();
        var hash = new FakeHashCalculator(DigestA);
        var path = stage ? request.StagedPayloadPath! : request.DestinationPath!;
        var policy = new ContendedPolicy(path);
        Queue(artifacts, fs, request);
        var held = await BuildService(fs, artifacts, hash).ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Contains(path, held!.Message);
        if (!zero)
        {
            Assert.Equal(EndpointOperationStatus.Running, held.Status);
            var retry = BuildService(fs, artifacts, hash, clock: new FakeClock(Now.AddSeconds(6)));
            Assert.Equal(EndpointOperationStatus.Rejected, (await retry.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        }
        Assert.Equal(zero ? 1 : 2, policy.Checks);
        Assert.Equal(zero ? EndpointFailureKind.FileLocked : EndpointFailureKind.PathPolicyRejected,
            Assert.Single(artifacts.Results.Values).FailureKind);
        Assert.Empty(hash.RequestedPaths);
        Assert.True(fs.HasFile(request.StagedPayloadPath!));
    }

    [Theory]
    [InlineData("intent", false, 1)]
    [InlineData("intent", true, 3)]
    [InlineData("proof", false, 0)]
    [InlineData("send", false, 1)]
    [InlineData("stage", false, 1)]
    [InlineData("final", false, 1)]
    public async Task RecordAndPayloadWaitsAreIndependentAndPreserveEarlierDeadlines(string kind, bool priorLock, int minutes)
    {
        var source = kind == "send";
        var request = Sign(ThreeTransfers(source) with { Waits = new(1, minutes) });
        var first = request.Items![0];
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        foreach (var item in request.Items)
        {
            fs.AddFile(source ? item.SourcePath! : item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
            if (!source)
                await artifacts.WriteSourceProofAsync(SourceProofFor(request, item, DigestA), item.SourceProofPath!);
        }
        var hash = new FakeHashCalculator(DigestA);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        var clock = new BatchClock();
        Queue(artifacts, fs, request);
        var detail = string.Empty;
        void Hold(string path, bool record)
        {
            detail = path;
            throw new FileBusyException(path, new IOException("Sharing violation")) { TransferRecord = record };
        }
        void HoldStage(string path, IProgress<HashProgress>? _)
        {
            if (path == first.StagedPayloadPath)
                Hold(path, false);
        }
        if (priorLock)
        {
            hash.OnCompute = HoldStage;
            await BuildService(fs, artifacts, hash, clock: clock).ProcessOneAsync(JobsRoot, request.EndpointId, policy);
            hash.OnCompute = null;
            clock.UtcNow = Now.AddSeconds(45);
        }
        artifacts.BeforeRecordRead = (path, intent) =>
        {
            if (path.Contains(first.ActionId, StringComparison.Ordinal) &&
                (intent ? kind == "intent" : kind is "proof" or "send"))
                Hold(path, true);
        };
        if (kind == "stage")
            hash.OnCompute = HoldStage;
        if (kind == "final")
            fs.BeforeRename = (_, destination) => { if (destination == first.DestinationPath) Hold(destination, false); };
        var worker = BuildService(fs, artifacts, hash, clock: clock);
        await worker.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        var rowPath = EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, request.OperationId.Value, first.ActionId);
        var held = (await artifacts.TryReadItemStateAsync(rowPath))!;
        Assert.NotEmpty(detail);
        Assert.Contains(detail, held.LastFailureMessage!);
        if (priorLock)
            Assert.Contains(first.StagedPayloadPath!, held.LastFailureMessage!);
        Assert.Equal(Now, held.LockedSinceUtc);
        Assert.Equal(0, held.AttemptCount);
        Assert.Equal(minutes == 0 ? EndpointWorkItemStatus.Failed : EndpointWorkItemStatus.WaitingForStorage, held.Status);
        Assert.All(request.Items.Skip(1), row => Assert.True(fs.HasFile(source ? row.StagedPayloadPath! : row.DestinationPath!)));
        var probes = hash.RequestedPaths.Count + fs.CopyWithHashCallCount;
        artifacts.BeforeRecordRead = null;
        hash.OnCompute = null;
        fs.BeforeRename = null;
        clock.UtcNow = Now.AddMinutes(1);
        var restarted = BuildService(fs, artifacts, hash, clock: clock);
        if (minutes > 0)
            await restarted.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        var result = await restarted.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Failed, result?.Status);
        Assert.Equal(1, Assert.Single(artifacts.Results.Values).ErrorCount);
        Assert.Equal(probes, hash.RequestedPaths.Count + fs.CopyWithHashCallCount);
        Assert.False(fs.HasFile(source ? first.StagedPayloadPath! : first.DestinationPath!));
    }

    [Fact]
    public async Task LostRenameAcknowledgementReconcilesTheIntentWithoutASecondRename()
    {
        var request = Sign(DestinationRequest("op-ack-lost"));
        var fs = new FakeFileSystem();
        fs.AddFile(request.StagedPayloadPath!, "payload"u8.ToArray(), Now);
        var artifacts = new FakeEndpointWorkArtifactStore();
        var hash = new FakeHashCalculator(DigestA);
        var renames = 0;
        fs.AfterRename = (_, _) => { renames++; throw new IOException("Acknowledgement lost."); };
        Queue(artifacts, fs, request);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        var first = await BuildService(fs, artifacts, hash).ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Running, first?.Status);
        Assert.Single(artifacts.FinalizationIntents);
        var clock = new FakeClock(Now.AddSeconds(5));
        var recovery = await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
        Assert.Equal(EndpointWorkRecoveryOutcome.RecoveredClaimedRequest, Assert.Single(recovery.Items).Outcome);
        var restarted = BuildService(fs, artifacts, hash, clock: clock);
        var finished = await restarted.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Succeeded, finished?.Status);
        Assert.Equal(1, renames);
        Assert.Equal(new[] { request.StagedPayloadPath!, request.DestinationPath! }, hash.RequestedPaths);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SingleTransferRetainsTwoFailedAttemptsAcrossALockAndRestart(bool source)
    {
        var request = Sign(source ? SourceRequest("op-mixed-send") : DestinationRequest("op-mixed-receive"));
        var fs = new FakeFileSystem();
        var path = source ? request.SourcePath! : request.StagedPayloadPath!;
        fs.AddFile(path, "payload"u8.ToArray(), Now);
        var artifacts = new FakeEndpointWorkArtifactStore();
        var hash = new FakeHashCalculator(DigestA);
        var calls = 0;
        void Fault()
        {
            if (++calls == 3)
                throw new FileBusyException(path, new IOException("Sharing violation"));
            throw new IOException("Access failed.");
        }
        hash.OnCompute = (_, _) => Fault();
        fs.BeforeCopyAsync = _ => { Fault(); return Task.CompletedTask; };
        Queue(artifacts, fs, request);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        var held = await BuildService(fs, artifacts, hash).ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Running, held?.Status);
        var retry = BuildService(fs, artifacts, hash, clock: new FakeClock(Now.AddSeconds(6)));
        var done = await retry.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Failed, done?.Status);
        Assert.Equal(4, calls);
        Assert.False(fs.HasFile(request.DestinationPath!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpiredSuccessfulProofIsNeverReopened(bool expired)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(SourceBatchRequest("op-durable-proof"));
        var first = request.Items![0];
        var proof = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, request.OperationId.Value, first.ActionId);
        var statePath = EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, request.OperationId.Value, first.ActionId);
        await artifacts.WriteSourceProofAsync(SourceProofFor(request, first, DigestA), proof);
        await artifacts.WriteItemStateAsync(
            ItemStateFor(request, first, EndpointWorkItemStatus.Succeeded, sourceProofPath: proof) with
            { ActualChecksum = DigestA, ChecksumAlgorithm = "SHA-256" }, statePath);
        artifacts.BeforeRecordRead = (path, _) =>
        {
            if (path == proof)
                throw new FileBusyException(path, new IOException("Locked proof.")) { TransferRecord = true };
        };
        fs.AddFile(request.Items[1].SourcePath!, "beta"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        var held = await BuildService(fs, artifacts).ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Running, held?.Status);
        Assert.NotNull(artifacts.ItemStates[statePath].RecordWait);
        artifacts.BeforeRecordRead = null;
        var reader = new EndpointTransferResultReader(artifacts, EndpointJobRootMap.FromAssignments([$"firebird={JobsRoot}"]));
        var stopped = new EndpointWorkResult
        {
            OperationId = request.OperationId, EndpointId = request.EndpointId,
            CompletedAt = Now.AddMinutes(expired ? 2 : 1), Status = EndpointOperationStatus.Failed
        };
        var partial = await reader.ReadAsync(request, stopped, CancellationToken.None);
        Assert.Equal(0, artifacts.ProofReads.GetValueOrDefault(proof));
        Assert.DoesNotContain(partial.Items!, row => row.ActionId == first.ActionId);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            reader.ReadAsync(request, stopped with { Status = EndpointOperationStatus.Succeeded }, CancellationToken.None));
        Assert.Equal(0, artifacts.ProofReads.GetValueOrDefault(proof));
        var retry = BuildService(fs, artifacts, clock: new FakeClock(Now.AddMinutes(expired ? 2 : 1)));
        var done = await retry.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(expired ? EndpointOperationStatus.Failed : EndpointOperationStatus.Succeeded, done?.Status);
        Assert.Equal(expired ? 0 : 1, artifacts.ProofReads.GetValueOrDefault(proof));
        Assert.Null(artifacts.ItemStates[statePath].RecordWait);
        Assert.Equal(1, fs.CopyWithHashCallCount);
    }

    // Two-way fixtures provide the identity and pin operations used by signed copy requests.
    private sealed class OverwriteFileSystem : FakeFileSystem, IMirrorFileSystem, IFileSystem
    {
        public Action<string>? BeforeVolume { get; set; }
        public FileSystemStorageLocation ResolveStorageLocation(string path)
        {
            BeforeVolume?.Invoke(path);
            return FileSystemStorageLocation.FromPath(path);
        }

        public ObservedSyncRoot ObserveSyncRoot(string path) => new(path, "volume", true, "root");
        public Action<string>? BeforePin { get; set; }
        public IDisposable PinSyncFile(string path) => Pin(path);
        public IDisposable PinMirrorDirectory(string path) => Pin(path);
        private IDisposable Pin(string path)
        {
            BeforePin?.Invoke(path);
            return new MemoryStream();
        }
        public MirrorPathKind InspectMirrorPath(string path) => throw new NotSupportedException();
        public FileObjectIdentity ReadMirrorDirectoryIdentity(string path) => throw new NotSupportedException();
        public void CreateMirrorDirectory(string path) => throw new NotSupportedException();
        public void RemoveEmptyMirrorDirectory(string path, FileObjectIdentity identity) => throw new NotSupportedException();
        public void MoveVerifiedMirrorFile(string path, string holdingPath, VerifiedFile expected) => throw new NotSupportedException();
        public MirrorFileDisposition DisposeHeldMirrorFile(string path, VerifiedFile expected) => throw new NotSupportedException();
    }

    private sealed class InaccessibleRoot(string root, bool offline) : IPathAllowlist
    {
        public Func<bool>? Available { get; set; }
        public IReadOnlyList<string> AllowedRoots => [root];
        public bool RestrictedModeEnabled => true;
        public int Checks { get; private set; }
        public bool IsAllowed(string absolutePath)
        {
            if (Available?.Invoke() == true) return true;
            Checks++;
            if (offline) throw new FileStorageUnavailableException(new IOException("Offline."));
            throw new FileBusyException(root, new IOException("Sharing violation."));
        }
    }

    private static EndpointWorkRequest TrackedPreparation() => Sign(PreparationRequest("op-root-wait") with
    {
        SchemaVersion = EndpointWorkRequest.TwoWaySchemaVersion, RunId = "prepare-task",
        TrackSyncRoot = true, IncludeDirectories = true, AllowMissingAsEmpty = true,
        Waits = new(FileLockMinutes: 1)
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task VolumeLookupFailureLeavesOtherRowsRunnable(bool source, bool denied)
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = await QueuePinBatchAsync(fs, artifacts, source);
        var first = request.Items![0];
        var attempts = 0;
        fs.BeforeVolume = path =>
        {
            if (path != Path.GetDirectoryName(first.DestinationPath)) return;
            attempts++;
            if (denied) throw new UnauthorizedAccessException("Cannot inspect the destination volume.");
            throw new IOException("Cannot read the directory's canonical identity.");
        };
        var clock = new BatchClock();
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA), clock: clock);
        var statuses = new List<EndpointOperationStatus?>();
        for (var pass = 0; pass < 4; pass++)
        {
            statuses.Add((await service.ProcessOneAsync(JobsRoot, request.EndpointId,
                UnrestrictedEndpointPathPolicy.Instance, TestContext.Current.CancellationToken))?.Status);
            if (statuses[^1] != EndpointOperationStatus.Running) break;
            clock.UtcNow = clock.UtcNow.AddSeconds(2);
        }
        Assert.True(attempts > 0);
        var healthy = request.Items.Skip(1).Count(item => fs.HasFile(source ? item.StagedPayloadPath! : item.DestinationPath!));
        Assert.True(statuses[^1] == EndpointOperationStatus.Failed,
            $"Statuses {string.Join(", ", statuses)}. Lookups {attempts}. Healthy files completed {healthy}/2.");
        var rows = Assert.Single(artifacts.Results.Values).Items!;
        Assert.Equal(3, rows.Count);
        Assert.Equal(3, attempts);
        Assert.Equal(3, rows[0].AttemptCount);
        Assert.DoesNotContain(artifacts.FinalizationIntents.Values, intent => intent.ActionId == first.ActionId);
        Assert.All(rows.Skip(1), row => Assert.Equal(EndpointOperationStatus.Succeeded, row.Status));
    }

    private static EndpointWorkRequest QueueMirrorSource(OverwriteFileSystem fs, FakeEndpointWorkArtifactStore artifacts)
    {
        var request = Sign(SourceBatchRequest("op-mirror") with
        {
            OperationId = EndpointMirrorOperations.SourceFor("run-1"),
            OperationKind = EndpointOperationKind.MirrorSourceCheck, RootPath = @"C:\Left",
            Items = [new EndpointWorkItem
            {
                ActionId = "act-0001", RelativePath = "dir", SourceSide = EndpointSide.Left,
                DestinationSide = EndpointSide.Right, MirrorAction = SyncActionType.CreateDirectory
            }]
        });
        Queue(artifacts, fs, request);
        return request;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MirrorSourceRejectsPermanentRootFailure(bool denied)
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = QueueMirrorSource(fs, artifacts);
        var pins = 0;
        fs.BeforePin = path =>
        {
            pins++;
            if (denied) throw new UnauthorizedAccessException("Cannot open source root.");
            throw new IOException("The reviewed source is no longer a directory.");
        };
        var clock = new BatchClock();
        var service = BuildService(fs, artifacts, clock: clock);
        var statuses = new List<EndpointOperationStatus?>();
        for (var pass = 0; pass < 4; pass++)
        {
            statuses.Add((await service.ProcessOneAsync(JobsRoot,
                request.EndpointId, new PathAllowlist([request.RootPath!])))?.Status);
            if (statuses[^1] != EndpointOperationStatus.Running) break;
            clock.UtcNow = clock.UtcNow.AddSeconds(2);
        }
        Assert.True(statuses[^1] is { } final && EndpointOperationStatusRules.IsTerminal(final),
            $"Expected a terminal refusal. Statuses {string.Join(", ", statuses)}. Pins {pins}.");
        Assert.NotEqual(EndpointOperationStatus.Succeeded, statuses[^1]);
        Assert.Equal(1, pins);
        Assert.Empty(artifacts.FinalizationIntents);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestrictedRootPublishesFileWaitOnRetry(bool checkSequence)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = TrackedPreparation();
        Queue(artifacts, fs, request);
        var clock = new BatchClock();
        var service = BuildService(fs, artifacts, clock: clock);
        async Task<EndpointWorkProgress> Sample()
        {
            var result = await service
                .ProcessOneAsync(JobsRoot, request.EndpointId, new InaccessibleRoot(request.RootPath!, false));
            Assert.Equal(EndpointOperationStatus.Running, result?.Status);
            return Assert.Single(artifacts.Progress.Values);
        }
        var first = await Sample();
        clock.UtcNow = Now.AddSeconds(12);
        var next = await Sample();
        if (checkSequence)
            Assert.True(first.SequenceNumber > 1 && next.SequenceNumber > first.SequenceNumber,
                $"Expected progress after 1, got {first.SequenceNumber} then {next.SequenceNumber}.");
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(first.FileWait), $"Missing initial FileWait. Message was {first.Message}");
            Assert.False(string.IsNullOrWhiteSpace(next.FileWait), $"Missing retry FileWait. Message was {next.Message}");
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    public async Task TwoWayPinFailureLeavesOtherRowsRunnable(bool source, bool denied, bool transient = false)
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = await QueuePinBatchAsync(fs, artifacts, source);
        var first = request.Items![0];
        var attempts = 0;
        fs.BeforePin = path =>
        {
            if (path != (source ? first.SourcePath : Path.GetDirectoryName(first.DestinationPath))) return;
            attempts++;
            if (transient && attempts > 1) return;
            if (denied) throw new UnauthorizedAccessException("Cannot verify path.");
            throw new IOException("Missing path component.");
        };
        var outcome = await BuildService(fs, artifacts, new FakeHashCalculator(DigestA)).ProcessOneAsync(
            JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance, TestContext.Current.CancellationToken);
        Assert.Equal(transient ? EndpointOperationStatus.Succeeded : EndpointOperationStatus.Failed, outcome?.Status);
        var rows = Assert.Single(artifacts.Results.Values).Items!;
        Assert.Equal(3, rows.Count);
        Assert.Equal(transient ? 2 : 3, attempts);
        Assert.Equal(transient ? 1 : 3, rows[0].AttemptCount);
        Assert.Equal(transient, fs.HasFile(source ? first.StagedPayloadPath! : first.DestinationPath!));
        if (!transient)
            Assert.DoesNotContain(artifacts.FinalizationIntents.Values, intent => intent.ActionId == first.ActionId);
        Assert.All(rows.Skip(1), row =>
        {
            Assert.Equal(EndpointOperationStatus.Succeeded, row.Status);
            Assert.Equal(0, row.AttemptCount);
        });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public Task TwoWayPinWaitDoesNotChargeAnAttempt(bool source, bool outage) =>
        AssertTransferWaitAsync(source, outage, volume: false);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task TwoWayVolumeOutageDoesNotChargeAnAttempt(bool source) =>
        AssertTransferWaitAsync(source, outage: true, volume: true);

    private static async Task AssertTransferWaitAsync(bool source, bool outage, bool volume)
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = await QueuePinBatchAsync(fs, artifacts, source);
        var first = request.Items![0];
        var probes = 0;
        void Block(string path)
        {
            if (path != (source && !volume ? first.SourcePath : Path.GetDirectoryName(first.DestinationPath))) return;
            probes++;
            if (outage) throw new FileStorageUnavailableException(new IOException("Offline."));
            throw new FileBusyException(path, new IOException("Sharing violation."));
        }
        if (volume) fs.BeforeVolume = Block;
        else fs.BeforePin = Block;
        var clock = new BatchClock();
        var hash = new FakeHashCalculator(DigestA);
        EndpointWorkService Start() => BuildService(fs, artifacts, hash, clock: clock);
        var service = Start();
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        EndpointWorkItemState State(EndpointWorkItem row) =>
            artifacts.ItemStates[EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, request.OperationId.Value, row.ActionId)];
        async Task AssertWaitingAsync(int expectedProbes)
        {
            Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
            Assert.Equal(expectedProbes, probes);
            var state = State(first);
            Assert.Equal(0, state.AttemptCount);
            Assert.Equal(EndpointWorkItemStatus.WaitingForStorage, state.Status);
            Assert.Equal(outage ? EndpointFailureKind.EndpointUnavailable : EndpointFailureKind.FileLocked, state.LastFailureKind);
            if (outage)
            {
                Assert.Null(state.LockedSinceUtc);
                Assert.Null(Assert.Single(artifacts.Progress.Values).FileWait);
            }
            else Assert.Equal(Now, state.LockedSinceUtc);
            Assert.False(fs.HasFile(source ? first.StagedPayloadPath! : first.DestinationPath!));
            Assert.DoesNotContain(artifacts.FinalizationIntents.Values, intent => intent.ActionId == first.ActionId);
            Assert.All(request.Items.Skip(1), row =>
            {
                Assert.Equal(EndpointWorkItemStatus.Succeeded, State(row).Status);
                Assert.True(fs.HasFile(source ? row.StagedPayloadPath! : row.DestinationPath!));
            });
            Assert.Equal(2, source ? fs.CopyWithHashCallCount : hash.RequestedPaths.Count);
        }
        await AssertWaitingAsync(1);
        service = Start();
        await AssertWaitingAsync(1);
        clock.UtcNow = Now.AddSeconds(1);
        await AssertWaitingAsync(2);
        Assert.Equal(Now.AddSeconds(3), State(first).RetryAfterUtc);
        fs.BeforePin = fs.BeforeVolume = null;
        clock.UtcNow = Now.AddSeconds(35);
        Assert.Equal(EndpointOperationStatus.Succeeded, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.Equal(3, source ? fs.CopyWithHashCallCount : hash.RequestedPaths.Count);
        Assert.All(Assert.Single(artifacts.Results.Values).Items!, row => Assert.Equal(0, row.AttemptCount));
    }

    [Fact]
    public async Task StorageOutageDoesNotMaskOrRenewAnIndependentFileLock()
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = await QueuePinBatchAsync(fs, artifacts, source: true);
        var first = request.Items![0];
        var second = request.Items[1];
        var clock = new BatchClock();
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        var probes = 0;
        fs.BeforePin = path =>
        {
            if (path == second.SourcePath && ++probes == 1)
                throw new FileBusyException(path, new IOException("Sharing violation."));
            if (path == first.SourcePath || path == second.SourcePath)
                throw new FileStorageUnavailableException(new IOException("Offline."));
        };
        async Task<EndpointWorkProgress> PollAsync()
        {
            var service = BuildService(fs, artifacts, clock: clock);
            Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
            return Assert.Single(artifacts.Progress.Values);
        }
        Assert.Contains(second.SourcePath!, (await PollAsync()).FileWait);
        Assert.True(fs.HasFile(request.Items[2].StagedPayloadPath!));
        clock.UtcNow = Now.AddSeconds(5);
        Assert.Contains(second.SourcePath!, (await PollAsync()).FileWait);
        Assert.Equal(2, probes);
        clock.UtcNow = Now.AddMinutes(request.Waits.FileLockMinutes);
        Assert.Null((await PollAsync()).FileWait);
        Assert.Equal(2, probes);
        fs.BeforePin = null;
        clock.UtcNow = clock.UtcNow.AddSeconds(35);
        var final = await BuildService(fs, artifacts, clock: clock).ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Failed, final?.Status);
        var rows = Assert.Single(artifacts.Results.Values).Items!;
        Assert.Equal(EndpointOperationStatus.Succeeded, rows[0].Status);
        Assert.Equal(EndpointFailureKind.FileLocked, rows[1].FailureKind);
        Assert.Equal(EndpointOperationStatus.Succeeded, rows[2].Status);
        Assert.All(rows, row => Assert.Equal(0, row.AttemptCount));
    }

    [Fact]
    public async Task DestinationAdvancesPastSourceStorageWaitOnlyWithMatchingEvidence()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(ThreeTransfers(source: false));
        var source = Sign(SourceBatchRequest("op-proof"));
        var first = request.Items![0];
        var statePath = EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, source.OperationId.Value, first.ActionId);
        var wait = ItemStateFor(source, first, EndpointWorkItemStatus.WaitingForStorage) with
        {
            RetryAfterUtc = Now.AddSeconds(1), LastFailureKind = EndpointFailureKind.EndpointUnavailable
        };
        foreach (var item in request.Items.Skip(1))
        {
            fs.AddFile(item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
            await artifacts.WriteSourceProofAsync(SourceProofFor(request, item, DigestA), item.SourceProofPath!);
        }
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        await artifacts.WriteItemStateAsync(wait with { RunId = "other-run" }, statePath);
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.All(request.Items, item => Assert.False(fs.HasFile(item.DestinationPath!)));
        await artifacts.WriteItemStateAsync(wait, statePath);
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.False(fs.HasFile(first.DestinationPath!));
        Assert.All(request.Items.Skip(1), item => Assert.True(fs.HasFile(item.DestinationPath!)));
        Assert.Empty(artifacts.Results);
        fs.AddFile(first.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
        await artifacts.WriteSourceProofAsync(SourceProofFor(request, first, DigestA), first.SourceProofPath!);
        Assert.Equal(EndpointOperationStatus.Succeeded, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
    }

    [Fact]
    public async Task TwoWayPinFailureAfterRenamePreservesRecoveryAndDoesNotRepeatTheWrite()
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = await QueuePinBatchAsync(fs, artifacts, source: false);
        var first = request.Items![0];
        var renames = 0;
        fs.AfterRename = (_, destination) =>
        {
            if (destination != first.DestinationPath) return;
            renames++;
            throw new IOException("Lost acknowledgement.");
        };
        var clock = new BatchClock();
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA), clock: clock);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.Single(artifacts.FinalizationIntents);
        fs.BeforePin = _ => throw new IOException("Cannot inspect the existing rename.");
        clock.UtcNow = Now.AddSeconds(5);
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.Empty(artifacts.Results);
        fs.BeforePin = null;
        clock.UtcNow = Now.AddSeconds(10);
        Assert.Equal(EndpointOperationStatus.Succeeded, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.Equal(1, renames);
        Assert.Equal(0, Assert.Single(artifacts.Results.Values).Items![0].AttemptCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(false, true)]
    public async Task RestartedRenameDefersVolumeErrorsWithoutSpendingAttempts(bool denied, bool outage = false)
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = await QueuePinBatchAsync(fs, artifacts, source: false);
        var first = request.Items![0];
        var renames = 0;
        fs.AfterRename = (_, destination) =>
        {
            if (destination != first.DestinationPath) return;
            renames++;
            throw new IOException("Acknowledgement lost.");
        };
        var clock = new BatchClock();
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        EndpointWorkService Start() => BuildService(fs, artifacts, new FakeHashCalculator(DigestA), clock: clock);
        Assert.Equal(EndpointOperationStatus.Running, (await Start().ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        var recovery = await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
        Assert.Equal(EndpointWorkRecoveryOutcome.RecoveredClaimedRequest, Assert.Single(recovery.Items).Outcome);
        var service = Start();
        var lookups = 0;
        fs.BeforeVolume = path =>
        {
            if (path != Path.GetDirectoryName(first.DestinationPath)) return;
            lookups++;
            if (outage) throw new FileStorageUnavailableException(new IOException("Volume offline."));
            if (denied) throw new UnauthorizedAccessException("Cannot confirm volume.");
            throw new IOException("Volume lookup failed.");
        };
        for (var poll = 1; poll <= 4; poll++)
        {
            clock.UtcNow = clock.UtcNow.AddSeconds(5);
            Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
            Assert.Equal(poll, lookups);
            Assert.Equal(0, Assert.Single(artifacts.ItemStates.Values).AttemptCount);
            Assert.Single(artifacts.FinalizationIntents);
            Assert.Empty(artifacts.Results);
        }
        fs.BeforeVolume = null;
        clock.UtcNow = clock.UtcNow.AddSeconds(5);
        Assert.Equal(EndpointOperationStatus.Succeeded, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.Equal(1, renames);
        Assert.All(Assert.Single(artifacts.Results.Values).Items!, item => Assert.Equal(0, item.AttemptCount));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoWayRootWaitClearsBeforeTransfersAndNeverReopensExpiredRoot(bool expire)
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = await QueuePinBatchAsync(fs, artifacts, source: true);
        var clock = new BatchClock();
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA), clock: clock);
        var policy = new InaccessibleRoot(request.RootPath!, false);
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        var first = Assert.Single(artifacts.Progress.Values);
        Assert.Contains(request.RootPath!, first.FileWait);
        clock.UtcNow = Now.AddSeconds(6);
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        var retry = Assert.Single(artifacts.Progress.Values);
        Assert.True(retry.SequenceNumber > first.SequenceNumber);
        Assert.Equal(first.FileWait, retry.FileWait);
        var pins = 0;
        fs.BeforePin = _ => pins++;
        clock.UtcNow = expire ? Now.AddMinutes(request.Waits.FileLockMinutes) : Now.AddSeconds(12);
        if (!expire) policy.Available = () => true;
        var outcome = await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(expire ? EndpointOperationStatus.Rejected : EndpointOperationStatus.Succeeded, outcome?.Status);
        Assert.Equal(2, policy.Checks);
        Assert.Equal(expire ? 0 : 3, pins);
        var final = Assert.Single(artifacts.Progress.Values);
        Assert.True(final.SequenceNumber > retry.SequenceNumber);
        Assert.Null(final.FileWait);
        Assert.All(request.Items!, item => Assert.Equal(!expire, fs.HasFile(item.StagedPayloadPath!)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignedStopWithBlockedReceiverPreservesUnconfirmedRename(bool expired)
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = await QueuePinBatchAsync(fs, artifacts, source: false);
        var clock = new BatchClock();
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA), clock: clock);
        var renames = 0;
        fs.AfterRename = (_, _) => { renames++; throw new IOException("Acknowledgement lost."); };
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(
            JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance))?.Status);
        clock.UtcNow = Now.AddSeconds(5);
        var policy = new InaccessibleRoot(request.RootPath!, false);
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.NotNull(Assert.Single(artifacts.Progress.Values).FileWait);
        if (expired) clock.UtcNow = clock.UtcNow.AddMinutes(request.Waits.FileLockMinutes);
        var path = EndpointJobLayout.ControlRequestPath(JobsRoot, request.OperationId.Value);
        var ticket = EndpointJobLayout.ControlTicket(request.OperationId, 1);
        artifacts.Requests[path] = Sign(new EndpointWorkRequest
        {
            OperationId = ticket, EndpointId = request.EndpointId, OrchestratorId = request.OrchestratorId,
            RunId = request.RunId, RootPath = request.OperationId.Value, OperationKind = EndpointOperationKind.CancelOperation,
            ControlMode = JobControlMode.Cancel, ControlRevision = 1, RequestedAt = clock.UtcNow
        });
        fs.AddFile(path, [], clock.UtcNow);
        var probes = new List<string>();
        fs.BeforePin = fs.BeforeMetadata = fs.BeforeIdentity = fs.BeforeVolume = probes.Add;
        Assert.Equal(EndpointOperationStatus.Rejected, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.Equal(expired ? 1 : 2, policy.Checks);
        Assert.Empty(probes);
        Assert.Equal(1, renames);
        Assert.Single(artifacts.FinalizationIntents);
        Assert.Null(Assert.Single(artifacts.Progress.Values).FileWait);
        Assert.True(fs.HasFile(request.Items![0].DestinationPath!));
        Assert.Equal(EndpointOperationStatus.Succeeded,
            artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, ticket.Value)).Status);
        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, request.OperationId.Value));
        Assert.Equal(expired ? EndpointFailureKind.FileLocked : EndpointFailureKind.FinalizationAmbiguous,
            result.Items![0].FailureKind);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task InitialRootWaitWriteFailureCannotRenewDeadlineOrReopenRoot(bool restart, bool retryWhileBlocked)
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = TrackedPreparation();
        var clock = new BatchClock();
        var policy = new InaccessibleRoot(request.RootPath!, false);
        Queue(artifacts, fs, request);
        var writes = new List<DateTimeOffset>();
        artifacts.BeforeRunWrite = checkpoint =>
        {
            if (checkpoint.Claims.SingleOrDefault()?.RootWait is not { } wait) return;
            writes.Add(wait.Since);
            if (writes.Count == 1 || retryWhileBlocked && writes.Count == 2)
                throw new IOException("Cannot publish initial root wait.");
        };
        var service = BuildService(fs, artifacts, clock: clock);
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.Equal(Now, Assert.Single(writes));
        if (restart)
        {
            var report = await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
            Assert.Equal(EndpointWorkRecoveryOutcome.RecoveredClaimedRequest, Assert.Single(report.Items).Outcome);
            service = BuildService(fs, artifacts, clock: clock);
        }
        if (retryWhileBlocked)
        {
            clock.UtcNow = Now.AddSeconds(12);
            Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
            Assert.Equal(1, policy.Checks);
            Assert.Equal(2, writes.Count);
        }
        clock.UtcNow = Now.AddMinutes(1);
        var outcome = await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(1, policy.Checks);
        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        Assert.Equal(EndpointFailureKind.FileLocked, Assert.Single(artifacts.Results.Values).FailureKind);
        Assert.All(writes, observed => Assert.Equal(Now, observed));
        Assert.Null(Assert.Single(artifacts.Progress.Values).FileWait);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RootWaitIsDurableBeforeTheFirstProbeAfterJournalRepair(bool restart)
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(TrackedPreparation() with { ObserveRootOnly = true, ComputeHash = false });
        var clock = new BatchClock();
        var policy = new InaccessibleRoot(request.RootPath!, false);
        Queue(artifacts, fs, request);
        var writes = 0;
        artifacts.BeforeRunWrite = checkpoint =>
        {
            if (checkpoint.Claims.SingleOrDefault()?.RootWait is not { } wait) return;
            Assert.Equal(Now, wait.Since);
            Assert.Equal(1, policy.Checks);
            if (++writes == 1) throw new UnauthorizedAccessException("Checkpoint temporarily unavailable.");
        };
        var service = BuildService(fs, artifacts, clock: clock);
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        if (restart)
        {
            await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
            service = BuildService(fs, artifacts, clock: clock);
        }
        clock.UtcNow = Now.AddSeconds(12);
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.Equal(2, writes);
        Assert.Equal(2, policy.Checks);
        Assert.Contains(request.RootPath!, Assert.Single(artifacts.Progress.Values).FileWait);
        var checkpoint = await artifacts.ReadRunAsync(EndpointJobLayout.ActiveRun(JobsRoot), TestContext.Current.CancellationToken);
        Assert.Equal(Now, Assert.Single(checkpoint!.Claims).RootWait?.Since);
        clock.UtcNow = Now.AddSeconds(18);
        policy.Available = () => true;
        var resumed = await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.True(resumed?.Status == EndpointOperationStatus.Succeeded, resumed?.Message);
        Assert.Null(Assert.Single(artifacts.Progress.Values).FileWait);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PauseDuringFirstRootLockCannotGrantAnotherProbeAfterResume(bool restart, bool failWaitWrite)
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = await QueuePinBatchAsync(fs, artifacts, source: true);
        await AssertLateResumeAfterRootLockAsync(fs, artifacts, request, restart, failWaitWrite);
        Assert.All(request.Items!, item => Assert.False(fs.HasFile(item.StagedPayloadPath!)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MirrorSourcePauseDuringDirectoryPinCannotReopenExpiredRoot(bool restart, bool failWaitWrite)
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = QueueMirrorSource(fs, artifacts);
        var volumeLookups = 0;
        fs.BeforeVolume = path => { if (path == request.RootPath) volumeLookups++; };

        await AssertLateResumeAfterRootLockAsync(fs, artifacts, request, restart, failWaitWrite);

        Assert.Equal(1, volumeLookups);
        Assert.False(artifacts.HasMirrorIntent);
        Assert.Empty(artifacts.FinalizationIntents);
    }

    private static async Task AssertLateResumeAfterRootLockAsync(OverwriteFileSystem fs,
        FakeEndpointWorkArtifactStore artifacts, EndpointWorkRequest request, bool restart, bool failWaitWrite)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = limit.Token;
        var clock = new BatchClock();
        var service = BuildService(fs, artifacts, clock: clock);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        var id = request.OperationId;
        var path = EndpointJobLayout.ControlRequestPath(JobsRoot, id.Value);
        var acknowledgement = EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, EndpointJobLayout.ControlTicket(id, 1).Value);
        void Publish(JobControlMode mode, long revision)
        {
            artifacts.Requests[path] = Sign(new EndpointWorkRequest
            {
                OperationId = EndpointJobLayout.ControlTicket(id, revision), EndpointId = request.EndpointId,
                OrchestratorId = request.OrchestratorId, RunId = request.RunId, RootPath = id.Value,
                OperationKind = EndpointOperationKind.CancelOperation, ControlMode = mode, ControlRevision = revision,
                RequestedAt = clock.UtcNow
            });
            fs.AddFile(path, [], clock.UtcNow);
        }

        using var readingPause = new ManualResetEventSlim();
        artifacts.OnRequestRead = name => { if (name == path) readingPause.Set(); };
        var probes = 0;
        void BlockRoot(string root)
        {
            if (root != request.RootPath) return;
            if (++probes == 1)
            {
                Publish(JobControlMode.Pause, 1);
                // The actual control watcher must pick up the ticket while the directory is still opening.
                readingPause.Wait(ct);
            }
            throw new FileBusyException(root, new IOException("Sharing violation."));
        }
        if (request.OperationKind == EndpointOperationKind.MirrorSourceCheck)
            fs.BeforePin = BlockRoot;
        else
            fs.BeforeVolume = BlockRoot;
        if (failWaitWrite)
            artifacts.BeforeRunWrite = checkpoint =>
            {
                if (checkpoint.Claims.SingleOrDefault()?.RootWait is null) return;
                artifacts.BeforeRunWrite = null;
                throw new IOException("Wait publication interrupted.");
            };
        var paused = await Task.Run(() => service.ProcessOneAsync(JobsRoot, request.EndpointId, policy, ct), ct);
        Assert.Equal(EndpointOperationStatus.Running, paused?.Status);
        if (failWaitWrite)
        {
            Assert.False(artifacts.ResultExists(acknowledgement));
            var pending = await artifacts.ReadRunAsync(EndpointJobLayout.ActiveRun(JobsRoot), ct);
            Assert.Equal(Now, Assert.Single(pending!.Claims).RootProbeStartedAt);
            await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId, ct);
            service = BuildService(fs, artifacts, clock: clock);
            clock.UtcNow = Now.AddSeconds(5);
            Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy, ct))?.Status);
        }
        var saved = await artifacts.ReadRunAsync(EndpointJobLayout.ActiveRun(JobsRoot), ct);
        var claim = Assert.Single(saved!.Claims);
        Assert.Equal(Now, claim.RootWait?.Since);
        Assert.NotNull(claim.PausedAt);
        Assert.Equal(EndpointOperationStatus.Succeeded, artifacts.ResultAt(acknowledgement).Status);
        clock.UtcNow = Now.AddMinutes(request.Waits.FileLockMinutes).AddSeconds(1);
        Publish(JobControlMode.Resume, 2);
        if (restart)
        {
            await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId, ct);
            service = BuildService(fs, artifacts, clock: clock);
        }
        var result = await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy, ct);
        Assert.Equal(1, probes);
        Assert.Equal(EndpointOperationStatus.Rejected, result?.Status);
        var rows = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, id.Value)).Items!;
        Assert.Equal(request.Items!.Select(item => item.ActionId), rows.Select(row => row.ActionId));
        Assert.All(rows, row => Assert.Equal(EndpointFailureKind.FileLocked, row.FailureKind));
        Assert.Null(Assert.Single(artifacts.Progress.Values).FileWait);
    }

    [Fact]
    public async Task RecoveredRootStorageWaitCannotExtendTheRecoveryWindow()
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(TrackedPreparation() with { RecoveryHours = 1 });
        var clock = new BatchClock();
        var policy = new InaccessibleRoot(request.RootPath!, true);
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts, clock: clock);
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.Null(Assert.Single(artifacts.Progress.Values).FileWait);
        clock.UtcNow = Now.AddMinutes(58);
        await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
        service = BuildService(fs, artifacts, clock: clock);
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        clock.UtcNow = Now.AddHours(1);
        Assert.Equal(EndpointOperationStatus.Rejected, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        Assert.Equal(2, policy.Checks);
        Assert.Equal(EndpointFailureKind.ClaimedRequestRecovered, Assert.Single(artifacts.Results.Values).FailureKind);
    }

    private static async Task<EndpointWorkRequest> QueuePinBatchAsync(
        OverwriteFileSystem fs, FakeEndpointWorkArtifactStore artifacts, bool source)
    {
        var draft = ThreeTransfers(source);
        var root = source ? @"C:\Left" : @"H:\Right";
        var first = draft.Items![0] with
        {
            RelativePath = "blocked/1.bin",
            SourcePath = source ? @"C:\Left\blocked\1.bin" : null,
            DestinationPath = @"H:\Right\blocked\1.bin"
        };
        var send = TwoWayOperations.Copy(draft.RunId!, EndpointSide.Left, onSource: true);
        var request = Sign(draft with
        {
            SchemaVersion = EndpointWorkRequest.TwoWaySchemaVersion, RootPath = root,
            ExpectedSyncRoot = fs.ObserveSyncRoot(root),
            OperationId = TwoWayOperations.Copy(draft.RunId!, EndpointSide.Left, onSource: source),
            SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right,
            Items = draft.Items.Select((item, index) => index == 0 ? first : item)
                .Select(item => source ? item : item with
                {
                    SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, send.Value, item.ActionId)
                }).ToArray()
        });
        foreach (var item in request.Items!)
        {
            fs.AddFile(source ? item.SourcePath! : item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
            if (!source)
                await artifacts.WriteSourceProofAsync(SourceProofFor(request, item, DigestA), item.SourceProofPath!);
        }
        Queue(artifacts, fs, request);
        return request;
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("metadata")]
    [InlineData("checksum")]
    public async Task OverwriteAccessFailureBeforeIntentDoesNotBlockLaterRows(string fault)
    {
        var fs = new OverwriteFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = ThreeTransfers(false);
        if (fault == "checksum")
            draft = draft with
            {
                SchemaVersion = EndpointWorkRequest.TwoWaySchemaVersion, RootPath = @"H:\Right",
                ExpectedSyncRoot = fs.ObserveSyncRoot(@"H:\Right"),
                OperationId = TwoWayOperations.Copy(draft.RunId!, EndpointSide.Left, onSource: false),
                Items = draft.Items!.Select(item => item with
                {
                    SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot,
                        TwoWayOperations.Copy(draft.RunId!, EndpointSide.Left, onSource: true).Value, item.ActionId)
                }).ToArray(),
                SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right
            };
        var first = draft.Items![0] with
        {
            FinalizationMode = FinalizationMode.Overwrite, ExpectedDestinationSizeBytes = 5,
            ExpectedDestinationLastModifiedUtc = Now, ExpectedDestinationChecksum = fault == "checksum" ? DigestA : null
        };
        var request = Sign(draft with { Items = [first, .. draft.Items.Skip(1)] });
        foreach (var item in request.Items!)
        {
            fs.AddFile(item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
            await artifacts.WriteSourceProofAsync(SourceProofFor(request, item, DigestA), item.SourceProofPath!);
        }
        fs.AddFile(first.DestinationPath!, "prior"u8.ToArray(), Now);
        var denied = 0;
        var hash = new FakeHashCalculator(DigestA);
        void Fail(string path)
        {
            if (path != first.DestinationPath)
                return;
            denied++;
            if (fault == "checksum")
                throw new IOException("Checksum stream failed.");
            throw new UnauthorizedAccessException("Access denied.");
        }
        if (fault == "metadata")
            fs.BeforeMetadata = Fail;
        else if (fault == "identity")
            fs.BeforeIdentity = Fail;
        else
            hash.OnCompute = (path, _) => Fail(path);
        Queue(artifacts, fs, request);
        var done = await BuildService(fs, artifacts, hash)
            .ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance);
        Assert.Equal(EndpointOperationStatus.Failed, done?.Status);
        Assert.Equal(3, denied);
        Assert.Equal("prior"u8.ToArray(), fs.GetContent(first.DestinationPath!));
        var results = Assert.Single(artifacts.Results.Values).Items!;
        Assert.Equal(3, results[0].AttemptCount);
        Assert.All(results.Skip(1), row => Assert.Equal(EndpointOperationStatus.Succeeded, row.Status));
        Assert.DoesNotContain(artifacts.FinalizationIntents.Values, intent => intent.ActionId == first.ActionId);
    }

    private static EndpointWorkRequest ThreeTransfers(bool source)
    {
        var draft = source ? SourceBatchRequest("op-fault-send") : DestinationBatchRequest("op-fault-receive");
        return draft with
        {
            Items = Enumerable.Range(1, 3).Select(index => draft.Items![0] with
            {
                ActionId = $"act-{index}", RelativePath = $"{index}.bin",
                SourcePath = source ? $@"C:\Left\{index}.bin" : null,
                StagedPayloadPath = $@"H:\.AegisSyncStaging\{index}.bin",
                DestinationPath = $@"H:\Right\{index}.bin", ExpectedChecksum = null,
                SourceProofPath = source ? null : EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-proof", $"act-{index}")
            }).ToArray()
        };
    }

    private sealed class BatchClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = Now;
    }

    [Fact]
    public async Task EachFileGetsItsOwnDeadlineAndANewOperationCanUseTheSamePath()
    {
        var clock = new BatchClock();
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(SourceBatchRequest("op-stagger"));
        var first = request.Items![0];
        var second = request.Items[1];
        fs.AddFile(first.SourcePath!, "alpha"u8.ToArray(), Now);
        fs.AddFile(second.SourcePath!, "beta"u8.ToArray(), Now);
        fs.BeforeCopyAsync = _ =>
        {
            if (fs.CopyWithHashCallCount == 2)
                clock.UtcNow = Now.AddMinutes(5);
            throw new FileBusyException("held", new IOException("Sharing violation"));
        };
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        Queue(artifacts, fs, request);
        var worker = BuildService(fs, artifacts, clock: clock);
        await worker.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        clock.UtcNow = Now.AddMinutes(10);
        fs.BeforeCopyAsync = null;
        await worker.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        var done = await worker.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Failed, done?.Status);
        Assert.False(fs.HasFile(first.StagedPayloadPath!));
        Assert.True(fs.HasFile(second.StagedPayloadPath!));
        var result = Assert.Single(artifacts.Results.Values);
        Assert.Equal(1, result.ErrorCount);
        Assert.Equal(EndpointFailureKind.FileLocked, result.Items![0].FailureKind);
        Assert.Equal(3, fs.CopyWithHashCallCount);

        var next = Sign(SourceBatchRequest("op-fresh") with { RunId = "run-2", Items = [first] });
        Queue(artifacts, fs, next);
        Assert.Equal(EndpointOperationStatus.Succeeded,
            (await worker.ProcessOneAsync(JobsRoot, next.EndpointId, policy))?.Status);
        Assert.True(fs.HasFile(first.StagedPayloadPath!));
    }

    [Fact]
    public async Task LockCanResolveWhileOtherRowsAreStillRunningAfterFourHours()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var clock = new BatchClock();
        var batch = SourceBatchRequest("op-long-batch");
        var third = batch.Items![1] with
        {
            ActionId = "act-0003", RelativePath = "c.bin", SourcePath = @"C:\Left\c.bin",
            DestinationPath = @"H:\Right\c.bin", StagedPayloadPath = @"H:\.AegisSyncStaging\c.bin"
        };
        var request = Sign(batch with { Items = [.. batch.Items, third] });
        fs.AddFile(batch.Items[0].SourcePath!, "alpha"u8.ToArray(), Now);
        fs.AddFile(batch.Items[1].SourcePath!, "beta"u8.ToArray(), Now);
        fs.AddFile(third.SourcePath!, "beta"u8.ToArray(), Now);
        fs.BeforeCopyAsync = _ =>
        {
            if (fs.CopyWithHashCallCount == 1)
                throw new FileBusyException("a.bin", new IOException("Sharing violation"));
            if (fs.CopyWithHashCallCount == 2)
                clock.UtcNow = Now.AddHours(4);
            return Task.CompletedTask;
        };
        Queue(artifacts, fs, request);
        var done = await BuildService(fs, artifacts, clock: clock)
            .ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance);
        Assert.Equal(EndpointOperationStatus.Succeeded, done?.Status);
        Assert.Equal(4, fs.CopyWithHashCallCount);
        Assert.Equal(request.Items!.Select(row => row.ActionId),
            Assert.Single(artifacts.Results.Values).Items!.Select(row => row.ActionId));
    }

    [Theory]
    [InlineData(true, 10)]
    [InlineData(false, 10)]
    [InlineData(false, 260000)]
    public async Task ExpiredLockSettlesFromEvidenceWithoutOpeningTheFileAgain(bool source, int minutes)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(source ? SourceBatchRequest("op-expired-source") : DestinationBatchRequest("op-expired-dest"));
        var first = request.Items![0];
        var second = request.Items[1];
        var hash = new FakeHashCalculator(DigestA);
        var error = new FileBusyException("a.bin", new IOException("Sharing violation"));
        if (source)
        {
            fs.AddFile(first.SourcePath!, "alpha"u8.ToArray(), Now);
            fs.AddFile(second.SourcePath!, "beta"u8.ToArray(), Now);
            fs.BeforeCopyAsync = _ => fs.CopyWithHashCallCount == 1 ? Task.FromException(error) : Task.CompletedTask;
        }
        else
        {
            fs.AddFile(first.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
            fs.AddFile(second.StagedPayloadPath!, "beta"u8.ToArray(), Now);
            hash.OnCompute = (path, _) =>
            {
                if (path == first.StagedPayloadPath) throw error;
            };
        }
        Queue(artifacts, fs, request);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        await BuildService(fs, artifacts, hash).ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        var path = EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, request.OperationId.Value, first.ActionId);
        Assert.Equal(Now, (await artifacts.TryReadItemStateAsync(path))?.LockedSinceUtc);
        hash.OnCompute = null;
        var restarted = BuildService(fs, artifacts, hash, clock: new FakeClock(Now.AddMinutes(minutes)));
        var firstPass = await restarted.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        var failed = await artifacts.TryReadItemStateAsync(path);
        Assert.Equal(EndpointWorkItemStatus.Failed, failed?.Status);
        Assert.Equal(EndpointFailureKind.FileLocked, failed?.LastFailureKind);
        var done = minutes >= 24 * 60 ? firstPass : await restarted.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Failed, done?.Status);
        Assert.Equal(2, source ? fs.CopyWithHashCallCount : hash.RequestedPaths.Count);
        Assert.False(fs.HasFile(source ? first.StagedPayloadPath! : first.DestinationPath!));
        Assert.True(fs.HasFile(source ? second.StagedPayloadPath! : second.DestinationPath!));
    }

    [Fact]
    public async Task ProcessOneAsync_SourceBatchWaitsForStorageAcrossRestartWithoutRepeatingCompletedRows()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(SourceBatchRequest("op-source-storage"));
        var endpoint = EndpointIdentity.Parse("firebird");
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        fs.AddFile(@"C:\Left\a.bin", "alpha"u8.ToArray(), Now);
        fs.AddFile(@"C:\Left\b.bin", "beta"u8.ToArray(), Now);
        fs.BeforeCopyAsync = _ => fs.CopyWithHashCallCount == 2
            ? Task.FromException(new FileStorageUnavailableException(new IOException("Staging share disconnected.")))
            : Task.CompletedTask;
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts);

        var interrupted = await service.ProcessOneAsync(JobsRoot, endpoint, policy);
        Assert.Equal(EndpointOperationStatus.Running, interrupted?.Status);
        var waitingPath = EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, request.OperationId.Value, "act-0002");
        var waiting = Assert.IsType<EndpointWorkItemState>(await artifacts.TryReadItemStateAsync(waitingPath));
        Assert.Equal(EndpointWorkItemStatus.WaitingForStorage, waiting.Status);
        Assert.Equal(EndpointFailureKind.EndpointUnavailable, waiting.LastFailureKind);
        Assert.Equal(0, waiting.AttemptCount);
        Assert.Equal(Now.AddSeconds(1), waiting.RetryAfterUtc);
        Assert.False(artifacts.ResultExists(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, request.OperationId.Value)));

        Assert.Null(await service.ProcessOneAsync(JobsRoot, endpoint, policy));
        var restarted = BuildService(fs, artifacts);
        Assert.Equal(EndpointOperationStatus.Running, (await restarted.ProcessOneAsync(JobsRoot, endpoint, policy))?.Status);
        Assert.Equal(2, fs.CopyWithHashCallCount);

        var recovered = BuildService(fs, artifacts, clock: new FakeClock(Now.AddSeconds(1)));
        Assert.Equal(EndpointOperationStatus.Succeeded, (await recovered.ProcessOneAsync(JobsRoot, endpoint, policy))?.Status);
        Assert.Equal(3, fs.CopyWithHashCallCount);
        var completed = Assert.IsType<EndpointWorkItemState>(await artifacts.TryReadItemStateAsync(waitingPath));
        Assert.Equal(EndpointWorkItemStatus.Succeeded, completed.Status);
        Assert.Equal(0, completed.AttemptCount);
        Assert.Null(completed.RetryAfterUtc);
    }

    [Fact]
    public async Task ProcessOneAsync_SourceTransferBatchFailsOnlyAfterThreeRealItemFailures()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(SourceBatchRequest("op-source-retries"));
        fs.AddFile(@"C:\Left\a.bin", "changed"u8.ToArray(), Now.AddMinutes(1));
        fs.AddFile(@"C:\Left\b.bin", "beta"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts);

        var outcome = await service.ProcessOneAsync(
            JobsRoot,
            EndpointIdentity.Parse("firebird"),
            UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Failed, outcome?.Status);
        Assert.Equal(1, fs.CopyWithHashCallCount);
        var state = await artifacts.TryReadItemStateAsync(
            EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, "op-source-retries", "act-0001"));
        Assert.NotNull(state);
        Assert.Equal(EndpointWorkItemStatus.Failed, state.Status);
        Assert.Equal(3, state.AttemptCount);
    }

    [Fact]
    public async Task ProcessOneAsync_SourceStagedPayloadOutsideDestinationStagingRootIsRejectedBeforeCopy()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        fs.AddFile(@"C:\Left\file.bin", "payload"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(SourceRequest("op-source-bad-staging") with
        {
            StagedPayloadPath = @"C:\Elsewhere\file.bin",
            ExpectedSizeBytes = 7,
            ExpectedLastModifiedUtc = Now
        }));
        var service = BuildService(fs, artifacts);

        var outcome = await service.ProcessOneAsync(
            JobsRoot,
            EndpointIdentity.Parse("firebird"),
            UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        Assert.False(fs.HasFile(@"C:\Elsewhere\file.bin"));
        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-source-bad-staging"));
        Assert.Equal(EndpointOperationStatus.Rejected, result.Status);
        Assert.Contains("staging root", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProcessOneAsync_SourceStagedPayloadOutsideRestrictedPolicyIsRejectedBeforeCopy()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        fs.AddFile(@"C:\Left\file.bin", "payload"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(SourceRequest("op-source-staging-policy")));
        var service = BuildService(fs, artifacts);

        var outcome = await service.ProcessOneAsync(
            JobsRoot,
            EndpointIdentity.Parse("firebird"),
            new PathAllowlist([@"C:\Left", @"H:\Right"]));

        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        Assert.False(fs.HasFile(ExpectedSourceStagedPath()));
        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-source-staging-policy"));
        Assert.Equal(EndpointOperationStatus.Rejected, result.Status);
        Assert.Contains("path policy", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProcessOneAsync_DestinationStagedPayloadOutsideStagingRootIsRejected()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        Queue(artifacts, fs, Sign(DestinationRequest("op-bad-staging") with
        {
            StagedPayloadPath = @"C:\Elsewhere\file.bin"
        }));
        var service = BuildService(fs, artifacts);

        await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-bad-staging"));
        Assert.Equal(EndpointOperationStatus.Rejected, result.Status);
        Assert.Contains("staging root", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProcessOneAsync_DestinationStagedPayloadOutsideRestrictedPolicyIsRejected()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var staged = DestinationVolumeStagingPaths.ResolveStagingRoot(@"H:\Right\file.bin") + @"\incoming\file.bin";
        fs.AddFile(staged, "payload"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(DestinationRequest("op-dest-staging-policy") with
        {
            StagedPayloadPath = staged,
            ExpectedSizeBytes = 7,
            ExpectedChecksum = DigestA
        }));
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));

        var outcome = await service.ProcessOneAsync(
            JobsRoot,
            _endpointId,
            new PathAllowlist([@"H:\Right"]));

        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        Assert.True(fs.HasFile(staged));
        Assert.False(fs.HasFile(@"H:\Right\file.bin"));
        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-dest-staging-policy"));
        Assert.Equal(EndpointOperationStatus.Rejected, result.Status);
        Assert.Contains("path policy", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task DefinitiveBatchMismatchRetainsEvidenceAndFinishesSibling(bool sizeMismatch, bool archiveUnavailable)
    {
        var fs = new FakeFileSystem { DenyPayloadArchive = archiveUnavailable };
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = DestinationBatchRequest("op-mismatch");
        var first = draft.Items![0] with { ExpectedChecksum = "different", ExpectedSizeBytes = sizeMismatch ? 6 : 5 };
        var request = Sign(draft with { Items = [first, draft.Items[1]] });
        fs.AddFile(first.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
        fs.AddFile(draft.Items[1].StagedPayloadPath!, "beta"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));
        await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);
        var rows = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-mismatch")).Items!;
        Assert.Equal(EndpointFailureKind.PayloadVerificationFailed, rows[0].FailureKind);
        Assert.Equal(1, rows[0].AttemptCount);
        Assert.Equal(sizeMismatch ? null : DigestA, rows[0].ActualChecksum);
        Assert.Equal("different", rows[0].ExpectedChecksum);
        Assert.True(fs.HasFile(rows[0].FailedPayloadPath!));
        if (archiveUnavailable)
        {
            Assert.Equal(first.StagedPayloadPath, rows[0].FailedPayloadPath);
            Assert.Contains("Archive unavailable", rows[0].Message);
        }
        else
            Assert.NotEqual(first.StagedPayloadPath, rows[0].FailedPayloadPath);
        Assert.False(fs.HasFile(first.DestinationPath!));
        Assert.Equal(EndpointOperationStatus.Succeeded, rows[1].Status);
        Assert.True(fs.HasFile(draft.Items[1].DestinationPath!));
        var state = artifacts.ItemStates[EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, "op-mismatch", first.ActionId)];
        Assert.Equal(EndpointWorkItemStatus.DestinationVerificationFailed, state.Status);
        Assert.Equal(rows[0].FailedPayloadPath, state.FailedPayloadPath);
        Assert.Equal(rows[0].ActualChecksum, state.ActualChecksum);
    }

    [Fact]
    public async Task RecoveryDoesNotProbeMismatchPayloadAfterPathAccessWasRevoked()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore { InterruptPreservation = false };
        var draft = DestinationBatchRequest("op-revoked");
        var item = draft.Items![0] with { ExpectedChecksum = "different" };
        var request = Sign(draft with { Items = [item] });
        fs.AddFile(item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var hash = new FakeHashCalculator(DigestA);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildService(fs, artifacts, hash)
            .ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance));
        var probes = new List<string>();
        fs.BeforeFileExists = probes.Add;
        await new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now)).RecoverAsync(JobsRoot, _endpointId);
        var result = await BuildService(fs, artifacts, hash)
            .ProcessOneAsync(JobsRoot, _endpointId, new PathAllowlist([@"C:\unrelated"]));
        Assert.DoesNotContain(item.StagedPayloadPath!, probes);
        Assert.DoesNotContain(item.DestinationPath!, probes);
        Assert.Equal(EndpointOperationStatus.Failed, result?.Status);
        var state = Assert.Single(artifacts.ItemStates.Values);
        Assert.True(state.FailedPayloadSettled);
        Assert.Null(state.FailedPayloadPath);
        Assert.Single(hash.RequestedPaths);
        Assert.Equal(0, fs.ArchiveAttempts);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RecoveryResolvesMismatchFromLocalEvidenceWithoutRepeatingPreservation(bool afterMove, bool restricted)
    {
        var fs = new FakeFileSystem { RetainStage = restricted };
        var artifacts = new FakeEndpointWorkArtifactStore { InterruptPreservation = afterMove };
        var draft = DestinationBatchRequest("op-preserve");
        var item = draft.Items![0] with { ExpectedChecksum = "different" };
        var request = Sign(draft with { Items = [item] });
        fs.AddFile(item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var hash = new FakeHashCalculator(DigestA);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            BuildService(fs, artifacts, hash).ProcessOneAsync(JobsRoot, _endpointId, policy));
        Assert.False(Assert.Single(artifacts.ItemStates.Values).FailedPayloadSettled);
        Assert.Empty(artifacts.Results);
        await new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now)).RecoverAsync(JobsRoot, _endpointId);
        var outcome = await BuildService(fs, artifacts, hash).ProcessOneAsync(JobsRoot, _endpointId, policy);
        Assert.Equal(EndpointOperationStatus.Failed, outcome?.Status);
        var state = Assert.Single(artifacts.ItemStates.Values);
        Assert.True(state.FailedPayloadSettled);
        Assert.Equal(afterMove ? 1 : 0, fs.ArchiveAttempts);
        Assert.Single(hash.RequestedPaths);
        Assert.Equal(!afterMove || restricted, item.StagedPayloadPath == state.FailedPayloadPath);
        Assert.Equal("alpha"u8.ToArray(), fs.GetContent(state.FailedPayloadPath!));
        Assert.Equal(state.FailedPayloadPath, Assert.Single(Assert.Single(artifacts.Results.Values).Items!).FailedPayloadPath);
        Assert.False(fs.HasFile(item.DestinationPath!));
    }

    [Fact]
    public async Task ProcessOneAsync_DestinationHashMismatchPreservesFailedPayloadEvidence()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var staged = DestinationVolumeStagingPaths.ResolveStagingRoot(@"H:\Right\file.bin") + @"\incoming\file.bin";
        fs.AddFile(staged, "payload"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(DestinationRequest("op-dest-hash") with
        {
            StagedPayloadPath = staged,
            ExpectedSizeBytes = 7,
            ExpectedChecksum = DigestA
        }));
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestB));

        await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.False(fs.HasFile(staged));
        Assert.True(fs.HasFile(Path.Combine(JobsRoot, "failed", "op-dest-hash", "payload.aegissync-failed")));
        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-dest-hash"));
        Assert.Equal(EndpointOperationStatus.Failed, result.Status);
        Assert.Equal(DigestB, result.ActualChecksum);
    }

    [Fact]
    public async Task ProcessOneAsync_DestinationVerifyReportsEndpointLocalHashProgress()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var staged = DestinationVolumeStagingPaths.ResolveStagingRoot(@"H:\Right\file.bin") + @"\incoming\file.bin";
        fs.AddFile(staged, "payload"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(DestinationRequest("op-dest-progress") with
        {
            StagedPayloadPath = staged,
            ExpectedSizeBytes = 7,
            ExpectedChecksum = DigestA
        }));
        var hash = new FakeHashCalculator(DigestA)
        {
            OnCompute = (_, progress) => progress?.Report(new HashProgress(7, 7))
        };
        var service = BuildService(fs, artifacts, hash);

        await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        var progressSnapshot = artifacts.ProgressAt(EndpointWorkProgressPath("op-dest-progress"));
        Assert.Equal(EndpointOperationStatus.Running, progressSnapshot.Status);
        Assert.Equal(7, progressSnapshot.BytesProcessed);
        Assert.Equal(7, progressSnapshot.TotalBytesExpected);
        Assert.Contains("verified", progressSnapshot.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProcessOneAsync_DestinationPreconditionDriftFailsBeforeFinalization()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var staged = DestinationVolumeStagingPaths.ResolveStagingRoot(@"H:\Right\file.bin") + @"\incoming\file.bin";
        fs.AddFile(staged, "payload"u8.ToArray(), Now);
        fs.AddFile(@"H:\Right\file.bin", "existing"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(DestinationRequest("op-dest-precondition") with
        {
            StagedPayloadPath = staged,
            ExpectedSizeBytes = 7,
            ExpectedChecksum = DigestA,
            FinalizationMode = FinalizationMode.Overwrite,
            ExpectedDestinationSizeBytes = 100,
            ExpectedDestinationLastModifiedUtc = Now.AddMinutes(-1)
        }));
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));

        await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.True(fs.HasFile(staged));
        Assert.Equal("existing"u8.ToArray(), fs.GetContent(@"H:\Right\file.bin"));
        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-dest-precondition"));
        Assert.Contains("changed", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProcessOneAsync_DestinationVerifyFinalizeMovesPayloadAndWritesSuccess()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var staged = DestinationVolumeStagingPaths.ResolveStagingRoot(@"H:\Right\file.bin") + @"\incoming\file.bin";
        fs.AddFile(staged, "payload"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(DestinationRequest("op-dest-success") with
        {
            StagedPayloadPath = staged,
            ExpectedSizeBytes = 7,
            ExpectedChecksum = DigestA,
            ExpectedLastModifiedUtc = Now.AddHours(-4)
        }));
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Succeeded, outcome?.Status);
        Assert.False(fs.HasFile(staged));
        Assert.Equal("payload"u8.ToArray(), fs.GetContent(@"H:\Right\file.bin"));
        Assert.Equal(Now.AddHours(-4), fs.TryGetMetadata(@"H:\Right\file.bin")?.LastModifiedUtc);
        Assert.Equal(
            EndpointOperationStatus.Succeeded,
            artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-dest-success")).Status);
    }

    [Theory]
    [InlineData("before rename", false)]
    [InlineData("after displacement", false)]
    [InlineData("after rename", false)]
    [InlineData("after timestamp", false)]
    [InlineData("after result", false)]
    [InlineData("before rename", true)]
    [InlineData("after rename", true)]
    [InlineData("after timestamp", true)]
    public async Task DestinationRestart_ConvergesAcrossCommitBoundaries(string crashAt, bool replaceDestination)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var original = DestinationBatchRequest("op-finalization-restart");
        var item = original.Items![0] with
        {
            FinalizationMode = FinalizationMode.Overwrite,
            ExpectedDestinationSizeBytes = 5,
            ExpectedDestinationLastModifiedUtc = Now.AddDays(-1)
        };
        var request = Sign(original with { Items = [item, original.Items[1]] });
        fs.AddFile(item.StagedPayloadPath!, "alpha"u8.ToArray(), Now.AddHours(-1));
        fs.AddFile(item.DestinationPath!, "prior"u8.ToArray(), Now.AddDays(-1));
        fs.AddFile(original.Items[1].StagedPayloadPath!, "beta"u8.ToArray(), Now);
        Queue(artifacts, fs, request);

        var itemRenames = 0;
        fs.BeforeRename = (_, destination) =>
        {
            if (destination == item.DestinationPath && crashAt == "before rename")
                throw new OperationCanceledException();
        };
        fs.AfterRename = (_, destination) =>
        {
            if (destination != item.DestinationPath)
                return;
            itemRenames++;
            if (crashAt == "after rename")
                throw new OperationCanceledException();
        };
        fs.AfterDisplacingDestination = destination =>
        {
            if (destination == item.DestinationPath && crashAt == "after displacement")
                throw new OperationCanceledException();
        };
        fs.AfterSetTimestamp = path =>
        {
            if (path == item.DestinationPath && crashAt == "after timestamp")
                throw new OperationCanceledException();
        };
        artifacts.AfterWriteResult = _ =>
        {
            if (crashAt == "after result")
                throw new OperationCanceledException();
        };

        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance));
        Assert.Contains(artifacts.FinalizationIntents.Values, intent => intent.ActionId == item.ActionId);
        fs.BeforeRename = null;
        fs.AfterDisplacingDestination = null;
        var rollbackRenames = 0;
        fs.AfterRename = (source, destination) =>
        {
            if (destination != item.DestinationPath)
                return;
            if (source == item.StagedPayloadPath)
                itemRenames++;
            else
                rollbackRenames++;
        };
        fs.AfterSetTimestamp = null;
        artifacts.AfterWriteResult = null;

        if (replaceDestination)
        {
            var oldMtime = fs.TryGetMetadata(item.DestinationPath!)!.LastModifiedUtc;
            fs.AddFile(item.DestinationPath!, "other"u8.ToArray(), oldMtime);
        }

        var recovery = new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now));
        var recoveryReport = await recovery.RecoverAsync(JobsRoot, _endpointId);
        Assert.Equal(
            crashAt == "after result" ? EndpointWorkRecoveryOutcome.TerminalResultPreserved
                : EndpointWorkRecoveryOutcome.RecoveredClaimedRequest,
            Assert.Single(recoveryReport.Items).Outcome);
        Assert.Equal(crashAt != "after result",
            await EndpointWorkInterruption.WasRecoveredAsync(artifacts, JobsRoot, request.OperationId, _endpointId,
                request.RunId!, CancellationToken.None));
        var restarted = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));
        await restarted.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);
        await recovery.RecoverAsync(JobsRoot, _endpointId);

        var resultPath = replaceDestination
            ? EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, request.OperationId.Value)
            : EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, request.OperationId.Value);
        var result = artifacts.ResultAt(resultPath);
        Assert.Equal(EndpointOperationStatus.Succeeded, result.Items![1].Status);
        Assert.Equal(replaceDestination ? "other" : "alpha",
            System.Text.Encoding.UTF8.GetString(fs.GetContent(item.DestinationPath!)));
        Assert.Equal(replaceDestination && crashAt == "before rename" ? 0 : 1, itemRenames);
        Assert.Equal(crashAt == "after displacement" ? 1 : 0, rollbackRenames);
        Assert.Equal(replaceDestination ? EndpointFailureKind.FinalizationAmbiguous : null, result.Items[0].FailureKind);
        Assert.Equal("beta"u8.ToArray(), fs.GetContent(original.Items[1].DestinationPath!));
    }

    [Fact]
    public async Task DestinationRestartRejectsEarlierFinalizationIntentBeforeReplacingFiles()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var original = DestinationBatchRequest("op-unsupported-intent-version");
        var item = original.Items![0] with
        {
            FinalizationMode = FinalizationMode.Overwrite,
            ExpectedDestinationSizeBytes = 5,
            ExpectedDestinationLastModifiedUtc = Now
        };
        var request = Sign(original with { Items = [item] });
        fs.AddFile(item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
        fs.AddFile(item.DestinationPath!, "prior"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        fs.BeforeRename = (_, _) => throw new OperationCanceledException();

        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance));

        var intent = Assert.Single(artifacts.FinalizationIntents);
        Assert.Equal(2, intent.Value.Version);
        artifacts.FinalizationIntents[intent.Key] = intent.Value with { Version = 1 };
        fs.BeforeRename = null;

        await new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now)).RecoverAsync(JobsRoot, request.EndpointId);
        await BuildService(fs, artifacts, new FakeHashCalculator(DigestA))
            .ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance);

        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, request.OperationId.Value));
        Assert.Equal(EndpointFailureKind.FinalizationAmbiguous, Assert.Single(result.Items!).FailureKind);
        Assert.Equal("prior"u8.ToArray(), fs.GetContent(item.DestinationPath!));
        Assert.Equal("alpha"u8.ToArray(), fs.GetContent(item.StagedPayloadPath!));
    }

    [Fact]
    public async Task DestinationReplacementRejectsAnObjectThatChangedAtTheMutationBoundary()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var original = DestinationBatchRequest("op-concurrent-destination-change");
        var item = original.Items![0] with
        {
            FinalizationMode = FinalizationMode.Overwrite,
            ExpectedDestinationSizeBytes = 5,
            ExpectedDestinationLastModifiedUtc = Now
        };
        var request = Sign(original with { Items = [item] });
        fs.AddFile(item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
        fs.AddFile(item.DestinationPath!, "prior"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        fs.BeforeRename = (_, destination) => fs.AddFile(destination, "other"u8.ToArray(), Now);

        await BuildService(fs, artifacts, new FakeHashCalculator(DigestA))
            .ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance);

        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, request.OperationId.Value));
        Assert.Equal(EndpointFailureKind.FinalizationAmbiguous, Assert.Single(result.Items!).FailureKind);
        Assert.Equal("other"u8.ToArray(), fs.GetContent(item.DestinationPath!));
        Assert.Equal("alpha"u8.ToArray(), fs.GetContent(item.StagedPayloadPath!));
    }

    [Fact]
    public async Task DestinationRestartWithCancelPreservesTheOutcomeOfARenameThatAlreadyOccurred()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(DestinationBatchRequest("op-between-rename-and-state"));
        var items = request.Items!;
        fs.AddFile(items[0].StagedPayloadPath!, "alpha"u8.ToArray(), Now);
        fs.AddFile(items[1].StagedPayloadPath!, "beta"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        fs.AfterRename = (_, destination) =>
        {
            if (destination == items[0].DestinationPath)
                throw new OperationCanceledException();
        };
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance));

        fs.AfterRename = null;
        var controlPath = EndpointJobLayout.ControlRequestPath(JobsRoot, request.OperationId.Value);
        artifacts.Requests[controlPath] = Sign(new EndpointWorkRequest
        {
            OperationId = EndpointJobLayout.ControlTicket(request.OperationId, 1),
            EndpointId = request.EndpointId,
            OrchestratorId = request.OrchestratorId,
            RunId = request.RunId,
            RootPath = request.OperationId.Value,
            OperationKind = EndpointOperationKind.CancelOperation,
            ControlMode = JobControlMode.Cancel,
            ControlRevision = 1,
            RequestedAt = Now
        });
        fs.AddFile(controlPath, [], Now);

        await new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now)).RecoverAsync(JobsRoot, request.EndpointId);
        await BuildService(fs, artifacts, new FakeHashCalculator(DigestA))
            .ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance);

        var result = artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, request.OperationId.Value));
        Assert.Equal(EndpointOperationStatus.Succeeded, result.Items![0].Status);
        Assert.Equal(EndpointOperationStatus.Cancelled, result.Items[1].Status);
        Assert.Equal("alpha"u8.ToArray(), fs.GetContent(items[0].DestinationPath!));
        Assert.False(fs.FileExists(items[1].DestinationPath!));
    }

    [Fact]
    public async Task ProcessOneAsync_DestinationVerifyFinalizeBatchFinalizesAllItemsAndWritesOneResult()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        fs.AddFile(@"H:\.AegisSyncStaging\a.bin", "alpha"u8.ToArray(), Now);
        fs.AddFile(@"H:\.AegisSyncStaging\b.bin", "beta"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(DestinationBatchRequest("op-dest-batch")));
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Succeeded, outcome?.Status);
        Assert.False(fs.HasFile(@"H:\.AegisSyncStaging\a.bin"));
        Assert.False(fs.HasFile(@"H:\.AegisSyncStaging\b.bin"));
        Assert.Equal("alpha"u8.ToArray(), fs.GetContent(@"H:\Right\a.bin"));
        Assert.Equal("beta"u8.ToArray(), fs.GetContent(@"H:\Right\b.bin"));
        var result = artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-dest-batch"));
        Assert.Equal(EndpointOperationStatus.Succeeded, result.Status);
        Assert.NotNull(result.Items);
        Assert.Equal(["act-0001", "act-0002"], result.Items.Select(item => item.ActionId).ToArray());
        Assert.Equal(2, result.FileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EndpointKeepsOneLaunchAcrossRestartWhileProofIsPending(bool sibling)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var launch = Guid.NewGuid();
        var draft = DestinationBatchRequest("op-owner");
        var owner = Sign(draft with
        {
            RunId = GroupedRunId.Create(launch, 0),
            Items = [draft.Items![0] with { SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-input", "act-0001") }]
        });
        Queue(artifacts, fs, owner);
        var service = BuildService(fs, artifacts);
        var waiting = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);
        Assert.Equal(EndpointOperationStatus.Running, waiting?.Status);

        // Force the competing claim to be seen first on restart, independent of directory iteration order.
        fs.Move(IncomingPath("op-owner"), WorkingPath("op-owner"), false);
        var other = Sign(PreparationRequest("op-other") with
        {
            AllowMissingAsEmpty = true,
            RootPath = @"H:\Missing",
            RunId = GroupedRunId.Create(sibling ? launch : Guid.NewGuid(), 1)
        });
        Queue(artifacts, fs, other);
        var restarted = BuildService(fs, artifacts);
        await restarted.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);
        Assert.Equal(sibling, artifacts.Results.ContainsKey(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-other")));
        Assert.Equal(!sibling, fs.HasFile(IncomingPath("op-other")));
    }

    [Fact]
    public async Task ZeroRecoveryHoursAllowsFirstExecutionButNeverResumesAfterInterruption()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = SourceBatchRequest("op-disabled-recovery");
        var item = draft.Items![0];
        var request = Sign(draft with { Items = [item], RecoveryHours = 0 });
        fs.AddFile(item.SourcePath!, "alpha"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        fs.BeforeCopyAsync = _ => throw new OperationCanceledException();
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            BuildService(fs, artifacts).ProcessOneAsync(JobsRoot, request.EndpointId, policy));
        fs.BeforeCopyAsync = null;
        await new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now)).RecoverAsync(JobsRoot, request.EndpointId);
        var outcome = await BuildService(fs, artifacts).ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        Assert.Equal(1, fs.CopyWithHashCallCount);
        Assert.False(fs.HasFile(item.StagedPayloadPath!));
    }

    [Fact]
    public async Task IncomingCancellationPreservesSignedOrderAndSettlesParkedAndUntouchedRows()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = SourceBatchRequest("op-mixed");
        var first = draft.Items![0];
        var second = draft.Items[1];
        var third = first with
        {
            ActionId = "act-0003", RelativePath = "c.bin", SourcePath = @"C:\Left\c.bin",
            DestinationPath = @"H:\Right\c.bin", StagedPayloadPath = @"H:\.AegisSyncStaging\c.bin"
        };
        var request = Sign(draft with { Items = [first, second, third] });
        fs.AddFile(first.SourcePath!, "alpha"u8.ToArray(), Now);
        fs.AddFile(second.SourcePath!, "beta"u8.ToArray(), Now);
        fs.AddFile(third.SourcePath!, "gamma"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        fs.BeforeCopyAsync = _ =>
        {
            if (fs.CopyWithHashCallCount == 1)
                throw new FileBusyException("a.bin", new IOException("Sharing violation"));
            Queue(artifacts, fs, Sign(new EndpointWorkRequest
            {
                OperationId = EndpointOperationId.Parse(request.OperationId.Value + "-cancel"),
                EndpointId = request.EndpointId, OrchestratorId = request.OrchestratorId,
                OperationKind = EndpointOperationKind.CancelOperation, RequestedAt = Now
            }));
            return Task.CompletedTask;
        };
        var outcome = await BuildService(fs, artifacts).ProcessOneAsync(JobsRoot, request.EndpointId,
            UnrestrictedEndpointPathPolicy.Instance);
        Assert.Equal(EndpointOperationStatus.Cancelled, outcome?.Status);
        var result = artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, request.OperationId.Value));
        Assert.Equal(request.Items!.Select(item => item.ActionId), result.Items!.Select(item => item.ActionId));
        Assert.Equal([EndpointOperationStatus.Cancelled, EndpointOperationStatus.Succeeded, EndpointOperationStatus.Cancelled],
            result.Items!.Select(item => item.Status));
        Assert.Equal(2, fs.CopyWithHashCallCount);
        Assert.Equal(second.ActionId, Assert.Single(artifacts.SourceProofs).Value.ActionId);
        Assert.False(fs.HasFile(third.StagedPayloadPath!));
    }

    [Theory]
    [InlineData("lock")]
    [InlineData("operator")]
    [InlineData("incoming")]
    [InlineData("expiry")]
    public async Task StoppedSourceRecognizesProofAfterReceiverFinalized(string stop)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore { FailNextSuccessWrite = true };
        var draft = SourceBatchRequest(EndpointCopyBatchOperations.SourceFor("run-1").Value);
        var item = draft.Items![0];
        var request = Sign(draft with { Items = [item] });
        fs.AddFile(item.SourcePath!, "alpha"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        if (stop == "lock")
        {
            fs.BeforeCopyAsync = _ => throw new FileBusyException("a.bin", new IOException("Sharing violation"));
            var waiting = await BuildService(fs, artifacts).ProcessOneAsync(JobsRoot, request.EndpointId, policy);
            Assert.Equal(EndpointOperationStatus.Running, waiting?.Status);
            fs.BeforeCopyAsync = null;
        }
        var started = stop == "lock" ? Now.AddMinutes(1) : Now;
        Assert.Equal(EndpointOperationStatus.Running, (await BuildService(fs, artifacts, clock: new FakeClock(started))
            .ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        var proof = Assert.Single(artifacts.SourceProofs).Value;
        // The receiver completed the rename while the source was offline.
        fs.Move(item.StagedPayloadPath!, item.DestinationPath!, overwrite: false);
        if (stop == "incoming")
        {
            // Publish after this batch has been selected, before its cancellation check.
            fs.BeforeMove = (_, target) =>
            {
                if (target != WorkingPath(request.OperationId.Value))
                    return;
                Queue(artifacts, fs, Sign(new EndpointWorkRequest
                {
                    OperationId = EndpointOperationId.Parse(request.OperationId.Value + "-cancel"),
                    EndpointId = request.EndpointId, OrchestratorId = request.OrchestratorId,
                    OperationKind = EndpointOperationKind.CancelOperation, RequestedAt = Now.AddHours(1)
                }));
            };
        }
        if (stop == "operator")
        {
            var control = EndpointJobLayout.ControlRequestPath(JobsRoot, request.OperationId.Value);
            artifacts.Requests[control] = Sign(new EndpointWorkRequest
            {
                OperationId = EndpointJobLayout.ControlTicket(request.OperationId, 1),
                EndpointId = request.EndpointId, OrchestratorId = request.OrchestratorId,
                RunId = request.RunId, RootPath = request.OperationId.Value,
                OperationKind = EndpointOperationKind.CancelOperation,
                ControlMode = JobControlMode.Cancel, ControlRevision = 1, RequestedAt = Now.AddHours(1)
            });
            fs.AddFile(control, [], Now.AddHours(1));
        }
        var stopped = BuildService(fs, artifacts, clock: new FakeClock(Now.AddHours(stop == "expiry" ? 25 : 1)));
        Assert.Equal(EndpointOperationStatus.Succeeded, (await stopped.ProcessOneAsync(
            JobsRoot, request.EndpointId, policy))?.Status);
        var result = artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, request.OperationId.Value));
        var row = Assert.Single(result.Items!);
        Assert.Equal(proof.CreatedAt, row.PerformedAt);
        Assert.Equal(proof.Checksum, row.ActualChecksum);
        Assert.Equal(stop == "lock" ? 2 : 1, fs.CopyWithHashCallCount);
        Assert.False(fs.HasFile(item.StagedPayloadPath!));
        Assert.True(fs.HasFile(item.DestinationPath!));

        var receiver = EndpointCopyBatchOperations.DestinationFor(request.RunId!);
        artifacts.Results[EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, receiver.Value)] =
            result with { EndpointId = _endpointId, OperationId = receiver };
        var job = new JobHandle
        {
            RunId = request.RunId!, JobFolder = JobsRoot, EventLog = new FakeActionEventLog(),
            Plan = new SyncPlan
            {
                RunIdCandidate = request.RunId!, SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Fast,
                LeftRoot = @"C:\Left", RightRoot = @"H:\Right", GeneratedAt = Now,
                Actions = [new SyncAction
                {
                    ActionId = item.ActionId, RelativePath = RelativeFilePath.Parse(item.RelativePath),
                    ExpectedSizeBytes = item.ExpectedSizeBytes, ExpectedLastModifiedUtc = Now,
                    Type = SyncActionType.CopyNew, Reason = ActionReason.MissingRight
                }]
            },
            Metadata = new JobMetadata
            {
                RunId = request.RunId!, CreatedAt = Now, Status = JobStatus.Running, InterruptedAt = proof.CreatedAt.AddMinutes(1),
                ExecutionDispatchProof = new JobExecutionDispatchProof
                {
                    ProofId = "test", CreatedAt = Now, PlanRevision = "test", PlanSafetyProofSatisfied = true,
                    DestinationSpaceProofSatisfied = true, EndpointOperationIds = [request.OperationId.Value, receiver.Value]
                }
            }
        };
        var roots = EndpointJobRootMap.FromDictionary(new Dictionary<string, string>
        {
            ["firebird"] = JobsRoot, ["aegis"] = JobsRoot
        });
        var reconciliation = new OrchestratorJobReconciliationService(artifacts, new FakeClock(Now.AddHours(25)), roots,
            dispatches: new HandoffDispatch(request, item));
        var outcome = await reconciliation.ReconcileAsync(job, JobsRoot, TestContext.Current.CancellationToken);
        Assert.Null(outcome.DisputedEvidence);
        Assert.False(outcome.Resumed);
        var report = await new ReportBuilder(new FakeClock(Now)).BuildAsync(job, TestContext.Current.CancellationToken);
        Assert.Equal(1, report.Summary.Finalized);
        Assert.Equal(proof.Checksum, Assert.Single(report.Actions).ActualChecksum);
    }

    private sealed class HandoffDispatch(EndpointWorkRequest source, EndpointWorkItem item) : IEndpointDispatchReader
    {
        public Task<EndpointWorkRequest?> ReadDispatchAsync(JobHandle job, EndpointOperationId operation, CancellationToken ct) =>
            Task.FromResult<EndpointWorkRequest?>(operation == source.OperationId ? source : source with
            {
                EndpointId = ManagedEndpointRoles.Right, OperationId = operation,
                OperationKind = EndpointOperationKind.DestinationVerifyFinalizeBatch,
                Items = [item with
                {
                    SourcePath = null,
                    SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, source.OperationId.Value, item.ActionId)
                }]
            });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(24)]
    public async Task RecoveredWorkingRequestWithoutCheckpointRetainsOriginalDeadline(int hours)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = DestinationBatchRequest("op-legacy");
        var item = draft.Items![0] with
        {
            SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-input", "act-0001")
        };
        var request = Sign(draft with { Items = [item], RecoveryHours = hours });
        var working = WorkingPath(request.OperationId.Value);
        fs.AddFile(working, "{}"u8.ToArray(), Now);
        artifacts.Requests[working] = request;
        fs.AddFile(item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
        var clock = new BatchClock { UtcNow = Now.AddHours(23) };
        await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
        var hash = new FakeHashCalculator(item.ExpectedChecksum!);
        var service = BuildService(fs, artifacts, hash, clock: clock);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        if (hours > 0)
        {
            var parked = await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
            Assert.Equal(EndpointOperationStatus.Running, parked?.Status);
            clock.UtcNow = Now.AddHours(24);
        }
        await artifacts.WriteSourceProofAsync(SourceProofFor(request, item, item.ExpectedChecksum!), item.SourceProofPath!);
        var outcome = await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        Assert.Empty(hash.RequestedPaths);
        Assert.False(fs.HasFile(item.DestinationPath!));
    }

    [Theory]
    [InlineData("source")]
    [InlineData("destination")]
    [InlineData("single-source")]
    [InlineData("single-destination")]
    [InlineData("scan")]
    public async Task RecoveredRequestCannotStartAfterWaitingPastDeadlineForVolume(string kind)
    {
        const string id = "op-lane";
        var draft = kind switch
        {
            "source" => SourceBatchRequest(id),
            "destination" => DestinationBatchRequest(id),
            "single-source" => SourceRequest(id),
            "single-destination" => DestinationRequest(id),
            _ => PreparationRequest(id) with { ComputeHash = true }
        };
        var first = draft.Items?.FirstOrDefault();
        var request = Sign(first is null ? draft : draft with { Items = [first] });
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var working = WorkingPath(id);
        fs.AddFile(working, "{}"u8.ToArray(), Now);
        artifacts.Requests[working] = request;
        var local = request.RootPath ?? first?.SourcePath ?? request.SourcePath ??
            first?.DestinationPath ?? request.DestinationPath!;
        fs.AddDirectory(@"H:\Right");
        fs.AddFile(first?.SourcePath ?? request.SourcePath ?? first?.StagedPayloadPath ??
            request.StagedPayloadPath ?? @"H:\Right\a.bin", first is null ? "payload"u8.ToArray() : "alpha"u8.ToArray(), Now);
        var clock = new BatchClock { UtcNow = Now.AddHours(24).AddTicks(-1) };
        await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
        var lanes = new EndpointVolumeWorkScheduler(new TestVolumes());
        var hash = new FakeHashCalculator(DigestA);
        var scan = new ScanService(new FakeFileSystemReader([
            new FileSystemEntry(RelativeFilePath.Parse("a.bin"), @"H:\Right\a.bin", 7, Now)
        ]), hash, new FakeManifestWriter(), clock);
        var service = BuildService(fs, artifacts, hash, scan, lanes, clock: clock);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder = lanes.RunAsync(new EndpointVolumeWorkItem(EndpointOperationId.Parse("op-holder"),
            request.OperationKind, local, EndpointVolumeWorkLaneKind.ContentHash), _ => release.Task, limit.Token);
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lanes.OnScheduled += change =>
        {
            if (change.OperationId == request.OperationId && change.State == EndpointVolumeWorkScheduleState.Queued)
                queued.TrySetResult();
        };
        var pending = service.ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance, limit.Token);
        var probes = new List<string>();
        try
        {
            await queued.Task.WaitAsync(limit.Token);
            Assert.False(pending.IsCompleted);
            clock.UtcNow = Now.AddHours(24);
            fs.BeforeMetadata = fs.BeforeIdentity = probes.Add;
        }
        finally
        {
            release.TrySetResult(true);
            await holder;
        }

        var outcome = await pending;
        Assert.Empty(probes);
        Assert.Empty(hash.RequestedPaths);
        Assert.Equal(0, fs.CopyWithHashCallCount);
        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        if ((first?.DestinationPath ?? request.DestinationPath) is { } destination)
            Assert.False(fs.HasFile(destination));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task FailedPayloadAttemptCannotRenewInterruptedRequest(bool source, bool batch)
    {
        const string id = "op-expiring-retry";
        var draft = (source, batch) switch
        {
            (true, true) => SourceBatchRequest(id),
            (false, true) => DestinationBatchRequest(id),
            (true, false) => SourceRequest(id),
            _ => DestinationRequest(id)
        };
        var first = draft.Items?.FirstOrDefault();
        var request = Sign(first is null ? draft : draft with { Items = [first] });
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var working = WorkingPath(id);
        fs.AddFile(working, "{}"u8.ToArray(), Now);
        artifacts.Requests[working] = request;
        var payload = source ? first?.SourcePath ?? request.SourcePath! : first?.StagedPayloadPath ?? request.StagedPayloadPath!;
        fs.AddFile(payload, batch ? "alpha"u8.ToArray() : "payload"u8.ToArray(), Now);
        var clock = new BatchClock { UtcNow = Now.AddHours(23) };
        await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
        var hash = new FakeHashCalculator(DigestA);
        var calls = 0;
        void Fail()
        {
            calls++;
            clock.UtcNow = Now.AddHours(24);
            throw new IOException("Payload stream failed before resumption.");
        }
        fs.BeforeCopyAsync = _ => { Fail(); return Task.CompletedTask; };
        hash.OnCompute = (_, _) => Fail();
        var scheduler = new RecordingEndpointVolumeWorkScheduler();
        var outcome = await BuildService(fs, artifacts, hash, volumeScheduler: scheduler, clock: clock)
            .ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance);
        Assert.Equal(1, calls);
        Assert.Single(scheduler.Items);
        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
    }

    [Fact]
    public async Task CancellationWhileWaitingForVolumeCannotRestoreAFileAfterExpiry()
    {
        const string id = "op-expiring-cancel";
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = DestinationBatchRequest(id);
        var item = draft.Items![0] with
        {
            FinalizationMode = FinalizationMode.Overwrite, ExpectedDestinationSizeBytes = 5,
            ExpectedDestinationLastModifiedUtc = Now
        };
        var request = Sign(draft with { Items = [item] });
        fs.AddFile(item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
        fs.AddFile(item.DestinationPath!, "prior"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        fs.AfterDisplacingDestination = _ => throw new OperationCanceledException();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildService(fs, artifacts, new FakeHashCalculator(DigestA))
            .ProcessOneAsync(JobsRoot, request.EndpointId, policy));
        fs.AfterDisplacingDestination = null;
        Assert.Single(artifacts.FinalizationIntents);
        Assert.False(fs.HasFile(item.DestinationPath!));

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var clock = new BatchClock { UtcNow = Now.AddHours(23) };
        await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
        var lanes = new EndpointVolumeWorkScheduler(new TestVolumes());
        var service = BuildService(fs, artifacts, volumeScheduler: lanes, clock: clock);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder = lanes.RunAsync(new EndpointVolumeWorkItem(EndpointOperationId.Parse("op-held"),
            request.OperationKind, item.DestinationPath!, EndpointVolumeWorkLaneKind.ContentHash), _ => release.Task, limit.Token);
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lanes.OnScheduled += change =>
        {
            if (change.OperationId == request.OperationId && change.State == EndpointVolumeWorkScheduleState.Queued)
                queued.TrySetResult();
        };
        try
        {
            var pending = service.ProcessOneAsync(JobsRoot, request.EndpointId, policy, limit.Token);
            await queued.Task.WaitAsync(limit.Token);
            clock.UtcNow = Now.AddHours(24);
            var probes = new List<string>();
            fs.BeforeMetadata = fs.BeforeIdentity = probes.Add;
            fs.BeforeRename = (_, destination) => probes.Add(destination);
            var path = EndpointJobLayout.ControlRequestPath(JobsRoot, id);
            var ticket = EndpointJobLayout.ControlTicket(request.OperationId, 1);
            artifacts.Requests[path] = Sign(new EndpointWorkRequest
            {
                OperationId = ticket, EndpointId = request.EndpointId, OrchestratorId = request.OrchestratorId,
                RunId = request.RunId, RootPath = id, OperationKind = EndpointOperationKind.CancelOperation,
                ControlMode = JobControlMode.Cancel, ControlRevision = 1, RequestedAt = clock.UtcNow
            });
            fs.AddFile(path, [], clock.UtcNow);
            var outcome = await pending;
            Assert.Empty(probes);
            Assert.False(fs.HasFile(item.DestinationPath!));
            Assert.True(fs.HasFile(item.StagedPayloadPath!));
            Assert.Single(artifacts.FinalizationIntents);
            Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
            Assert.Contains(artifacts.Results.Values, result => result.OperationId == ticket &&
                result.Status == EndpointOperationStatus.Succeeded);
        }
        finally
        {
            release.TrySetResult(true);
            await holder;
        }
    }

    [Fact]
    public async Task InterleavedScanRetryCannotOutlastTheRecoveryWindow()
    {
        const string id = "op-expiring-scan";
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"H:\Right");
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(PreparationRequest(id) with { ComputeHash = true });
        fs.AddFile(WorkingPath(id), "{}"u8.ToArray(), Now);
        artifacts.Requests[WorkingPath(id)] = request;
        var clock = new BatchClock { UtcNow = Now.AddHours(24).AddSeconds(-6) };
        await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
        var calls = 0;
        var hash = new FakeHashCalculator(path =>
        {
            if (++calls == 1)
                throw new FileBusyException(path, new IOException("Sharing violation"));
            clock.UtcNow = Now.AddHours(24);
            return new HashOutcome("SHA-256", DigestA, FileStatus.Ok);
        });
        var scan = new ScanService(new FakeFileSystemReader(new[] { "a", "b", "c" }.Select(name =>
            new FileSystemEntry(RelativeFilePath.Parse(name), Path.Combine(request.RootPath!, name), 5, Now)).ToArray()),
            hash, new FakeManifestWriter(), clock);
        var outcome = await BuildService(fs, artifacts, hash, scan, clock: clock)
            .ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance);
        Assert.Single(hash.RequestedPaths, path => path == @"H:\Right\a");
        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
    }

    [Fact]
    public async Task ReplayedSourceProofCannotExtendAnInterruption()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore { FailNextSuccessWrite = true };
        var request = Sign(SourceBatchRequest("op-proof-crash"));
        fs.AddFile(@"C:\Left\a.bin", "alpha"u8.ToArray(), Now);
        fs.AddFile(@"C:\Left\b.bin", "beta"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        async Task<ProcessOutcome?> Restart(int hours)
        {
            var clock = new FakeClock(Now.AddHours(hours));
            await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
            return await BuildService(fs, artifacts, clock: clock)
                .ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance);
        }

        Assert.Equal(EndpointOperationStatus.Running, (await Restart(0))?.Status);
        var proof = Assert.Single(artifacts.SourceProofs).Value;
        fs.BeforeCopyAsync = _ => throw new OperationCanceledException();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Restart(23));
        fs.BeforeCopyAsync = null;
        Assert.Equal(EndpointOperationStatus.Rejected, (await Restart(24))?.Status);
        Assert.False(fs.HasFile(request.Items![1].StagedPayloadPath!));
        Assert.Equal(proof.CreatedAt, artifacts.ItemStates.Values.Single(s => s.ActionId == proof.ActionId).PerformedAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MirrorPolicyDenialReleasesLaunch(bool source)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var service = BuildService(fs, artifacts);
        var draft = SourceBatchRequest("op-mirror");
        var request = Sign(draft with
        {
            OperationId = source ? EndpointMirrorOperations.SourceFor("run-1") : EndpointMirrorOperations.DestinationFor("run-1"),
            OperationKind = source ? EndpointOperationKind.MirrorSourceCheck : EndpointOperationKind.MirrorDestinationApply,
            EndpointId = source ? draft.EndpointId : _endpointId,
            RootPath = source ? @"C:\Denied" : JobsRoot,
            Items = [new EndpointWorkItem
            {
                ActionId = "act-0001", RelativePath = "dir", SourceSide = EndpointSide.Left,
                DestinationSide = EndpointSide.Right, MirrorAction = SyncActionType.CreateDirectory
            }]
        });
        Queue(artifacts, fs, request);
        var outcome = await service.ProcessOneAsync(JobsRoot, request.EndpointId, new PathAllowlist([@"H:\EndpointJobs"]));
        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        Assert.Equal(EndpointFailureKind.PathPolicyRejected, artifacts.ResultAt(
            EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, request.OperationId.Value)).FailureKind);
        var next = Sign((source ? SourceBatchRequest("op-next") : DestinationBatchRequest("op-next")) with { RunId = "run-2" });
        Queue(artifacts, fs, next);
        Assert.NotNull(await service.ProcessOneAsync(JobsRoot, next.EndpointId, UnrestrictedEndpointPathPolicy.Instance));
    }

    [Fact]
    public async Task ThreeSeparateEighteenHourInterruptionsAllowGenuineProgress()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = SourceBatchRequest("op-multiple");
        var items = Enumerable.Range(1, 3).Select(i => draft.Items![0] with
        {
            ActionId = $"act-{i:0000}", RelativePath = $"{i}.bin", SourcePath = $@"C:\Left\{i}.bin",
            StagedPayloadPath = $@"H:\.AegisSyncStaging\{i}.bin", DestinationPath = $@"H:\Right\{i}.bin"
        }).ToArray();
        var request = Sign(draft with { Items = items });
        foreach (var item in items)
            fs.AddFile(item.SourcePath!, "alpha"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        for (var restart = 0; restart <= 3; restart++)
        {
            var clock = new FakeClock(Now.AddHours(restart * 18));
            await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
            var endpoint = BuildService(fs, artifacts, new FakeHashCalculator(DigestA), clock: clock);
            var remaining = restart == 0 ? 0 : 1;
            fs.BeforeCopyAsync = _ => remaining-- > 0 ? Task.CompletedTask : throw new OperationCanceledException();
            Task<ProcessOutcome?> Run() => endpoint.ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance);
            if (restart < 3)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(Run);
            else
                Assert.Equal(EndpointOperationStatus.Succeeded, (await Run())?.Status);
            Assert.Equal(restart, items.Count(item => fs.HasFile(item.StagedPayloadPath!)));
        }
    }

    [Fact]
    public async Task ContinuousEndpointWorkOutlivesRecoveryLimit()
    {
        var clock = new BatchClock();
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(SourceBatchRequest("op-long"));
        foreach (var item in request.Items!)
            fs.AddFile(item.SourcePath!, item.RelativePath == "a.bin" ? "alpha"u8.ToArray() : "beta"u8.ToArray(), Now);
        fs.BeforeCopyAsync = _ =>
        {
            clock.UtcNow = clock.UtcNow.AddDays(2);
            return Task.CompletedTask;
        };
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA), clock: clock);
        var outcome = await service.ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance);
        Assert.Equal(EndpointOperationStatus.Succeeded, outcome?.Status);
        Assert.Equal(2, fs.CopyWithHashCallCount);
    }

    [Fact]
    public async Task RemoteClockAheadDoesNotRejectOrExtendLocalRecovery()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = SourceBatchRequest("op-clock");
        var request = Sign(draft with { Items = [draft.Items![0]], RequestedAt = Now.AddHours(1) });
        Queue(artifacts, fs, request);
        fs.AddFile(request.Items![0].SourcePath!, "alpha"u8.ToArray(), Now);
        fs.BeforeCopyAsync = _ => throw new OperationCanceledException();
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            BuildService(fs, artifacts).ProcessOneAsync(JobsRoot, request.EndpointId, policy));
        var clock = new FakeClock(Now.AddHours(24));
        await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
        var outcome = await BuildService(fs, artifacts, clock: clock).ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task OfflineRestartHonorsOriginalCheckpointAcrossFailedAttempts(int ticks)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = SourceBatchRequest("op-crash");
        var item = draft.Items![0];
        var request = Sign(draft with { Items = [item] });
        Queue(artifacts, fs, request);
        fs.AddFile(item.SourcePath!, "alpha"u8.ToArray(), Now);
        var copies = 0;
        fs.BeforeCopyAsync = _ =>
        {
            copies++;
            throw new OperationCanceledException();
        };
        async Task<ProcessOutcome?> Restart(DateTimeOffset now)
        {
            var clock = new FakeClock(now);
            await new EndpointWorkRecoveryService(fs, artifacts, clock).RecoverAsync(JobsRoot, request.EndpointId);
            return await BuildService(fs, artifacts, new FakeHashCalculator(DigestA), clock: clock)
                .ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance);
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Restart(Now));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Restart(Now.AddHours(23)));
        fs.BeforeCopyAsync = _ => { copies++; return Task.CompletedTask; };
        var outcome = await Restart(Now.AddHours(24).AddTicks(ticks));
        Assert.Equal(ticks < 0 ? EndpointOperationStatus.Succeeded : EndpointOperationStatus.Rejected, outcome?.Status);
        Assert.Equal(ticks < 0 ? 3 : 2, copies);
        Assert.Equal(ticks < 0, fs.HasFile(item.StagedPayloadPath!));
    }

    [Fact]
    public async Task ParkedRecoveryCannotAcceptLateSourceProofInTheSameProcess()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = DestinationBatchRequest("op-parked");
        var item = draft.Items![0] with
        {
            SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-input", "act-0001")
        };
        var request = Sign(draft with { Items = [item] });
        fs.AddFile(item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        Assert.Equal(EndpointOperationStatus.Running, (await BuildService(fs, artifacts).ProcessOneAsync(
            JobsRoot, request.EndpointId, policy))?.Status);
        var clock = new BatchClock { UtcNow = Now.AddHours(23) };
        var hash = new FakeHashCalculator(DigestA);
        var resumed = BuildService(fs, artifacts, hash, clock: clock);
        Assert.Equal(EndpointOperationStatus.Running, (await resumed.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
        clock.UtcNow = Now.AddHours(24);
        await artifacts.WriteSourceProofAsync(SourceProofFor(request, item, DigestA), item.SourceProofPath!);
        var outcome = await resumed.ProcessOneAsync(JobsRoot, request.EndpointId, policy);
        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        Assert.Empty(hash.RequestedPaths);
        Assert.False(fs.HasFile(item.DestinationPath!));
    }

    [Theory]
    [InlineData("malformed")]
    [InlineData("identity")]
    [InlineData("trust")]
    public async Task RejectionOfParkedWorkReleasesItsLaunch(string fault)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = DestinationBatchRequest("op-parked");
        var request = Sign(draft with { Items = [draft.Items![0] with
        {
            SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-input", "act-0001")
        }] });
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, _endpointId, policy))?.Status);
        var path = Path.Combine(EndpointJobLayout.Working(JobsRoot), EndpointJobLayout.EndpointWorkRequestFileName("op-parked"));
        if (fault == "malformed")
            artifacts.ThrowOnRead.Add(path);
        else
            artifacts.Requests[path] = fault == "trust" ? request with { Authorization = null } :
                request with { OperationId = EndpointOperationId.Parse("op-another") };
        var rejected = await service.ProcessOneAsync(JobsRoot, _endpointId, policy);
        Assert.True(rejected?.Status is EndpointOperationStatus.Failed or EndpointOperationStatus.Rejected);
        Queue(artifacts, fs, Sign(PreparationRequest("op-next") with
        {
            RunId = "run-2", AllowMissingAsEmpty = true, RootPath = @"H:\Missing"
        }));
        Assert.Equal(EndpointOperationStatus.Succeeded, (await service.ProcessOneAsync(JobsRoot, _endpointId, policy))?.Status);
    }

    [Theory]
    [InlineData("move")]
    [InlineData("move", true)]
    [InlineData("denied", true)]
    [InlineData("denied", false)]
    [InlineData("admit")]
    [InlineData("release")]
    public async Task TerminalMoveRetryReleasesLaunchWithoutAnotherRestart(string fault, bool source = false)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = source ? SourceBatchRequest("op-retry-move") : DestinationBatchRequest("op-retry-move");
        var item = draft.Items![0];
        var request = Sign(draft with { Items = [item] });
        fs.AddFile(source ? item.SourcePath! : item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        var hash = new FakeHashCalculator(DigestA);
        var clock = new BatchClock { UtcNow = Now };
        var service = BuildService(fs, artifacts, hash, clock: clock);
        var failures = 0;
        fs.BeforeMove = (_, target) =>
        {
            if (fault is "move" or "denied" && target.Contains(@"\completed\op-retry-move\", StringComparison.OrdinalIgnoreCase) && failures < 2)
            {
                failures++;
                if (fault == "denied")
                    throw new UnauthorizedAccessException("Terminal request move was blocked.");
                throw new IOException("Terminal request move was interrupted.");
            }
        };
        artifacts.BeforeRunWrite = checkpoint =>
        {
            if (failures < 2 && (fault == "admit" && checkpoint.Claims.Any(c => c.OperationId == request.OperationId.Value) ||
                fault == "release" && checkpoint.Claims.Length == 0))
            {
                failures++;
                throw new IOException("Launch journal locked.");
            }
        };
        var sibling = Sign(PreparationRequest("op-sibling") with
        {
            RunId = request.RunId, EndpointId = request.EndpointId, AllowMissingAsEmpty = true, RootPath = @"H:\Other"
        });
        Queue(artifacts, fs, sibling);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var runner = new EndpointWorkRunner(service, TimeSpan.FromMilliseconds(5), maxConcurrentWork: 2);
        var finished = new List<ProcessOutcome>();
        runner.OnProcessed += result =>
        {
            finished.Add(result);
            if (finished.Count == 2)
                limit.Cancel();
        };
        var running = runner.RunAsync(JobsRoot, request.EndpointId, policy, limit.Token);
        while (!running.IsCompleted)
        {
            clock.UtcNow = clock.UtcNow.AddSeconds(2);
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        await running;
        Assert.Equal(2, failures);
        Assert.Equal(2, finished.Count);
        Assert.All(finished, result => Assert.Equal(EndpointOperationStatus.Succeeded, result.Status));
        Assert.False(artifacts.ResultExists(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, request.OperationId.Value)));
        if (source)
            Assert.Equal(1, fs.CopyWithHashCallCount);
        else
            Assert.Single(hash.RequestedPaths);
        var next = Sign(PreparationRequest("op-next") with
        {
            RunId = "run-2", EndpointId = request.EndpointId, AllowMissingAsEmpty = true, RootPath = @"H:\Missing"
        });
        Queue(artifacts, fs, next);
        Assert.Equal(EndpointOperationStatus.Succeeded, (await service.ProcessOneAsync(JobsRoot, request.EndpointId, policy))?.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DestinationWaitsForConsistentSourceFailure(bool both)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = DestinationBatchRequest("op-disputed");
        var item = draft.Items![0] with
        {
            SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-input", "act-0001")
        };
        var request = Sign(draft with { Items = [item] });
        var result = new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse("op-input"), EndpointId = request.SourceEndpointId!,
            Status = EndpointOperationStatus.Failed, CompletedAt = Now
        };
        var completed = EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-input");
        var failed = EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-input");
        artifacts.Results[completed] = both ? result with { Status = EndpointOperationStatus.Succeeded } : result;
        if (both) artifacts.Results[failed] = result;
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts);
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        Assert.Equal(EndpointOperationStatus.Running, (await service.ProcessOneAsync(JobsRoot, _endpointId, policy))?.Status);
        Assert.Equal(EndpointWorkItemStatus.WaitingForSourceProof, Assert.Single(artifacts.ItemStates.Values).Status);
        artifacts.Results.Remove(completed);
        artifacts.Results[failed] = result;
        Assert.Equal(EndpointOperationStatus.Failed, (await service.ProcessOneAsync(JobsRoot, _endpointId, policy))?.Status);
    }

    [Fact]
    public async Task ProcessOneAsync_DestinationBatchWaitsForMissingSourceProofWithoutFailureAttempt()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(DestinationBatchRequest("op-dest-wait") with
        {
            Items =
            [
                DestinationBatchRequest("op-dest-wait").Items![0] with
                {
                    SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-source-wait", "act-0001")
                }
            ]
        });
        fs.AddFile(@"H:\.AegisSyncStaging\a.bin", "alpha"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Running, outcome?.Status);
        Assert.Empty(artifacts.Results);
        Assert.True(fs.HasFile(@"H:\.AegisSyncStaging\a.bin"));
        var state = await artifacts.TryReadItemStateAsync(
            EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, "op-dest-wait", "act-0001"));
        Assert.NotNull(state);
        Assert.Equal(EndpointWorkItemStatus.WaitingForSourceProof, state.Status);
        Assert.Equal(0, state.AttemptCount);
    }

    [Fact]
    public async Task ProcessOneAsync_DestinationCursorRestartsAtMissingProofAndKeepsIdleProgressUnchanged()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var baseRequest = DestinationBatchRequest("op-dest-cursor");
        var items = baseRequest.Items!.Select(item => item with
        {
            SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-source-cursor", item.ActionId)
        }).ToArray();
        var request = Sign(baseRequest with { Items = items });
        fs.AddFile(@"H:\.AegisSyncStaging\a.bin", "alpha"u8.ToArray(), Now);
        fs.AddFile(@"H:\.AegisSyncStaging\b.bin", "beta"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        await artifacts.WriteSourceProofAsync(SourceProofFor(request, items[0], DigestA), items[0].SourceProofPath!);
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA), timeProvider: new FixedProgressTime());

        await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);
        Assert.True(fs.HasFile(@"H:\Right\a.bin"));
        Assert.False(fs.HasFile(@"H:\Right\b.bin"));
        var initialProgressWrites = artifacts.ProgressWriteCount;

        var restarted = BuildService(fs, artifacts, new FakeHashCalculator(DigestA), timeProvider: new FixedProgressTime());
        await restarted.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);
        Assert.Equal(1, artifacts.ProofReads[items[0].SourceProofPath!]);
        Assert.Equal(2, artifacts.ProofReads[items[1].SourceProofPath!]);
        Assert.Equal(initialProgressWrites, artifacts.ProgressWriteCount);

        await artifacts.WriteSourceProofAsync(SourceProofFor(request, items[1], DigestA), items[1].SourceProofPath!);
        var outcome = await restarted.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);
        Assert.Equal(EndpointOperationStatus.Succeeded, outcome?.Status);
        Assert.Equal(1, artifacts.ProofReads[items[0].SourceProofPath!]);
        Assert.Equal(3, artifacts.ProofReads[items[1].SourceProofPath!]);
        var finalProgress = artifacts.ProgressAt(EndpointWorkProgressPath("op-dest-cursor"));
        Assert.Equal(2, finalProgress.WorkerTiming?.Work?.Settled.Tiny.Files);
    }

    [Fact]
    public async Task ProcessOneAsync_DestinationBatchRejectsMismatchedSourceProof()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var proofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-source-mismatch", "act-0001");
        var request = Sign(DestinationBatchRequest("op-dest-mismatch") with
        {
            Items =
            [
                DestinationBatchRequest("op-dest-mismatch").Items![0] with
                {
                    SourceProofPath = proofPath
                }
            ]
        });
        await artifacts.WriteSourceProofAsync(
            SourceProofFor(request, request.Items![0], DigestB),
            proofPath);
        fs.AddFile(@"H:\.AegisSyncStaging\a.bin", "alpha"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-dest-mismatch"));
        Assert.Equal(EndpointOperationStatus.Rejected, result.Status);
        Assert.Contains("Source proof", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProcessOneAsync_DestinationBatchRejectsSourceProofFromDifferentRun()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var proofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-source-wrong-run", "act-0001");
        var request = Sign(DestinationBatchRequest("op-dest-wrong-run") with
        {
            Items =
            [
                DestinationBatchRequest("op-dest-wrong-run").Items![0] with
                {
                    SourceProofPath = proofPath
                }
            ]
        });
        await artifacts.WriteSourceProofAsync(
            SourceProofFor(request, request.Items![0], DigestA) with
            {
                RunId = "another-run"
            },
            proofPath);
        fs.AddFile(@"H:\.AegisSyncStaging\a.bin", "alpha"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-dest-wrong-run"));
        Assert.Equal(EndpointOperationStatus.Rejected, result.Status);
        Assert.Contains("Source proof", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessOneAsync_DestinationBatchFinalizesAfterMatchingSourceProofAndChecksum(bool distinctSourcePaths)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var proofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, "op-source-proof", "act-0001");
        var sourceView = distinctSourcePaths
            ? new EndpointTransferPathView(@"\\aegis\mirror\.AegisSyncStaging\a.bin", @"\\aegis\mirror\Right\a.bin")
            : null;
        var request = Sign(DestinationBatchRequest("op-dest-proof") with
        {
            Items =
            [
                DestinationBatchRequest("op-dest-proof").Items![0] with
                {
                    SourceProofPath = proofPath,
                    SourcePathView = sourceView
                }
            ]
        });
        var proof = SourceProofFor(request, request.Items![0], DigestA);
        if (sourceView is not null)
            proof = proof with { StagedPayloadPath = sourceView.StagedPayloadPath, FinalDestinationPath = sourceView.DestinationPath };
        await artifacts.WriteSourceProofAsync(proof, proofPath);
        fs.AddFile(@"H:\.AegisSyncStaging\a.bin", "alpha"u8.ToArray(), Now);
        Queue(artifacts, fs, request);
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Succeeded, outcome?.Status);
        Assert.False(fs.HasFile(@"H:\.AegisSyncStaging\a.bin"));
        Assert.Equal("alpha"u8.ToArray(), fs.GetContent(@"H:\Right\a.bin"));
        var state = await artifacts.TryReadItemStateAsync(
            EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, "op-dest-proof", "act-0001"));
        Assert.NotNull(state);
        Assert.Equal(EndpointWorkItemStatus.Succeeded, state.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DestinationBatch_TerminalSourceOutcomeClosesOnlyItsRow(bool cancelled)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var source = Sign(SourceBatchRequest("op-source-negative"));
        var draft = DestinationBatchRequest("op-destination-negative");
        var destination = Sign(draft with
        {
            Items = draft.Items!.Select(item => item with
            {
                SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, source.OperationId.Value, item.ActionId)
            }).ToArray()
        });
        var rejected = destination.Items![0];
        var healthy = destination.Items[1];
        fs.AddFile(healthy.StagedPayloadPath!, "beta"u8.ToArray(), Now);

        await artifacts.WriteItemStateAsync(ItemStateFor(source, source.Items![0],
                cancelled ? EndpointWorkItemStatus.Cancelled : EndpointWorkItemStatus.Failed,
                attemptCount: cancelled ? 0 : 3),
            EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, source.OperationId.Value, rejected.ActionId));
        await artifacts.WriteSourceProofAsync(SourceProofFor(destination, healthy, DigestA), healthy.SourceProofPath!);
        Queue(artifacts, fs, destination);

        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));
        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);
        var path = cancelled
            ? EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, destination.OperationId.Value)
            : EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, destination.OperationId.Value);

        Assert.Equal(cancelled ? EndpointOperationStatus.Cancelled : EndpointOperationStatus.Failed, outcome?.Status);
        Assert.False(fs.HasFile(rejected.DestinationPath!));
        Assert.Equal("beta"u8.ToArray(), fs.GetContent(healthy.DestinationPath!));
        Assert.Equal(EndpointOperationStatus.Succeeded, artifacts.ResultAt(path).Items![1].Status);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false, "earlyResume")]
    [InlineData(true, false, false, "earlyCancel")]
    [InlineData(true, false, false, "busyAck")]
    [InlineData(true, false, false, "missedResume")]
    [InlineData(true, false, false, "shortGap")]
    [InlineData(true, false, false, "legacyGap")]
    public async Task OperatorControl_StopsActiveEndpointIoAndIsRetainedAcrossRestart(
        bool source, bool cancel, bool offlineAfterResume = false, string? race = null)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var enteredIo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task WaitInsideIo(CancellationToken ct)
        {
            enteredIo.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }

        var draft = source ? SourceBatchRequest("op-controlled") : DestinationBatchRequest("op-controlled");
        var item = draft.Items![0];
        var request = Sign(draft with { Items = [item] });
        if (source)
            fs.BeforeCopyAsync = WaitInsideIo;
        fs.AddFile(source ? item.SourcePath! : item.StagedPayloadPath!, "alpha"u8.ToArray(), Now);

        void PublishControl(JobControlMode mode, long revision, int? hours = null)
        {
            var path = EndpointJobLayout.ControlRequestPath(JobsRoot, request.OperationId.Value);
            artifacts.Requests[path] = Sign(new EndpointWorkRequest
            {
                OperationId = EndpointJobLayout.ControlTicket(request.OperationId, revision),
                EndpointId = request.EndpointId,
                OrchestratorId = request.OrchestratorId,
                RunId = request.RunId,
                RootPath = request.OperationId.Value,
                OperationKind = EndpointOperationKind.CancelOperation,
                ControlMode = mode,
                ControlRevision = revision,
                Pauses = revision == 4 && race != "legacyGap"
                    ? [new(Now, Now.AddHours(race == "shortGap" ? 20 : 1)), new(Now.AddHours(26), Now.AddHours(27))]
                    : null,
                RequestedAt = hours.HasValue ? Now.AddHours(hours.Value) : revision == 2 && race is not null ? Now.AddSeconds(1)
                    : mode == JobControlMode.Resume ? Now.AddDays(offlineAfterResume ? 1 : 3) : Now
            });
            fs.AddFile(path, [], Now);
        }

        Queue(artifacts, fs, request);
        var controlledHash = source ? new FakeHashCalculator(DigestA) : (IHashCalculator)new BlockingHash(WaitInsideIo);
        var clock = new BatchClock { UtcNow = Now };
        var service = BuildService(fs, artifacts, controlledHash, clock: clock);
        var active = service.ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance, limit.Token);
        await enteredIo.Task.WaitAsync(limit.Token);
        if (race is not null)
            clock.UtcNow = Now.AddSeconds(5);
        if (race == "busyAck")
            artifacts.BeforeWriteResult = result =>
            {
                if (result.OperationId != EndpointJobLayout.ControlTicket(request.OperationId, 1))
                    return;
                artifacts.BeforeWriteResult = null;
                throw new IOException("Pause acknowledgement is temporarily locked.");
            };
        PublishControl(cancel ? JobControlMode.Cancel : JobControlMode.Pause, 1);
        var outcome = await active.WaitAsync(limit.Token);
        var ticket = EndpointJobLayout.ControlTicket(request.OperationId, 1);
        if (race is "missedResume" or "shortGap" or "legacyGap")
        {
            fs.BeforeCopyAsync = null;
            var eligible = race == "shortGap";
            PublishControl(JobControlMode.Resume, 2, eligible ? 20 : 1);
            PublishControl(JobControlMode.Pause, 3, 26);
            PublishControl(JobControlMode.Resume, 4, 27);
            var endpoint = BuildService(fs, artifacts, clock: new FakeClock(Now.AddHours(27)));
            Assert.Equal(eligible ? EndpointOperationStatus.Succeeded : EndpointOperationStatus.Rejected, (await endpoint.ProcessOneAsync(
                JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance, limit.Token))?.Status);
            Assert.Equal(eligible, fs.FileExists(item.StagedPayloadPath!));
            return;
        }
        if (race is not null)
        {
            fs.BeforeCopyAsync = null;
            var mode = race == "earlyCancel" ? JobControlMode.Cancel : JobControlMode.Resume;
            PublishControl(mode, 2);
            clock.UtcNow = Now.AddSeconds(10);
            var next = await service.ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance, limit.Token);
            Assert.Equal(mode == JobControlMode.Cancel ? EndpointOperationStatus.Cancelled : EndpointOperationStatus.Succeeded,
                next?.Status);
            Assert.Equal(mode == JobControlMode.Resume, fs.FileExists(item.StagedPayloadPath!));
            return;
        }
        Assert.Equal(EndpointOperationStatus.Succeeded,
            artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, ticket.Value)).Status);
        Assert.False(fs.FileExists(item.DestinationPath!));
        Assert.False(fs.FileExists(item.StagedPayloadPath!) && source);

        fs.BeforeCopyAsync = null;
        var restarted = BuildService(fs, artifacts, new FakeHashCalculator(DigestA), clock: new FakeClock(Now.AddDays(3)));
        Assert.Null(await restarted.ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance, limit.Token));
        if (cancel)
        {
            Assert.Equal(EndpointOperationStatus.Cancelled, outcome?.Status);
            return;
        }

        Assert.Equal(EndpointOperationStatus.Running, outcome?.Status);
        PublishControl(JobControlMode.Resume, 2);
        if (offlineAfterResume)
        {
            Assert.Equal(EndpointOperationStatus.Rejected, (await restarted.ProcessOneAsync(
                JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance, limit.Token))?.Status);
            Assert.False(fs.FileExists(source ? item.StagedPayloadPath! : item.DestinationPath!));
            return;
        }
        Assert.Equal(EndpointOperationStatus.Succeeded, (await restarted.ProcessOneAsync(
            JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance, limit.Token))?.Status);
        Assert.Equal("alpha"u8.ToArray(), fs.GetContent(source ? item.StagedPayloadPath! : item.DestinationPath!));
    }

    [Fact]
    public async Task OperatorCancellation_StopsQueuedPreparationBeforeLocalWork()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(PreparationRequest("op-prep-cancel") with { RunId = "prepare-task" });
        Queue(artifacts, fs, request);
        var ticket = EndpointJobLayout.ControlTicket(request.OperationId, 1);
        var controlPath = EndpointJobLayout.ControlRequestPath(JobsRoot, request.OperationId.Value);
        artifacts.Requests[controlPath] = Sign(new EndpointWorkRequest
        {
            OperationId = ticket,
            EndpointId = request.EndpointId,
            OrchestratorId = request.OrchestratorId,
            RunId = request.RunId,
            RootPath = request.OperationId.Value,
            OperationKind = EndpointOperationKind.CancelOperation,
            ControlMode = JobControlMode.Cancel,
            ControlRevision = 1,
            RequestedAt = Now
        });
        fs.AddFile(controlPath, [], Now);
        var hash = new FakeHashCalculator(DigestA);
        var service = BuildService(fs, artifacts, hash);

        var outcome = await service.ProcessOneAsync(JobsRoot, request.EndpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Cancelled, outcome?.Status);
        Assert.Equal(EndpointOperationStatus.Cancelled,
            artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, request.OperationId.Value)).Status);
        Assert.Equal(EndpointOperationStatus.Succeeded,
            artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, ticket.Value)).Status);
        Assert.Empty(hash.RequestedPaths);
    }

    // Holds hash work at a controlled boundary so the test can observe the in-flight state.
    private sealed class BlockingHash(Func<CancellationToken, Task> wait) : IHashCalculator
    {
        public string AlgorithmName => "SHA-256";

        public async Task<HashOutcome> ComputeAsync(
            string absolutePath, CancellationToken cancellationToken = default, IProgress<HashProgress>? progress = null)
        {
            await wait(cancellationToken);
            return new(AlgorithmName, DigestA, FileStatus.Ok);
        }
    }

    [Fact]
    public async Task ProcessOneAsync_DestinationCancellationDuringHashDoesNotFinalize()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var staged = DestinationVolumeStagingPaths.ResolveStagingRoot(@"H:\Right\file.bin") + @"\incoming\file.bin";
        fs.AddFile(staged, "payload"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(DestinationRequest("op-dest-cancel") with
        {
            StagedPayloadPath = staged,
            ExpectedSizeBytes = 7,
            ExpectedChecksum = DigestA
        }));
        using var cts = new CancellationTokenSource();
        var hash = new FakeHashCalculator(DigestA)
        {
            OnCompute = (_, _) => cts.Cancel()
        };
        var service = BuildService(fs, artifacts, hash);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance, cts.Token));

        Assert.True(fs.HasFile(staged));
        Assert.False(fs.HasFile(@"H:\Right\file.bin"));
        Assert.Empty(artifacts.Results);
    }

    [Fact]
    public async Task ProcessOneAsync_AuthorizedCancelRequestBeforeFinalizationCancelsOriginalOperation()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var staged = DestinationVolumeStagingPaths.ResolveStagingRoot(@"H:\Right\file.bin") + @"\incoming\file.bin";
        fs.AddFile(staged, "payload"u8.ToArray(), Now);
        Queue(artifacts, fs, Sign(DestinationRequest("op-dest-artifact-cancel") with
        {
            StagedPayloadPath = staged,
            ExpectedSizeBytes = 7,
            ExpectedChecksum = DigestA
        }));
        Queue(artifacts, fs, Sign(new EndpointWorkRequest
        {
            OperationId = EndpointOperationId.Parse("op-dest-artifact-cancel-cancel"),
            OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
            EndpointId = _endpointId,
            OperationKind = EndpointOperationKind.CancelOperation,
            RequestedAt = Now
        }));
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Cancelled, outcome?.Status);
        Assert.True(fs.HasFile(staged));
        Assert.False(fs.HasFile(@"H:\Right\file.bin"));
        Assert.Equal(
            EndpointOperationStatus.Cancelled,
            artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(
                JobsRoot,
                "op-dest-artifact-cancel")).Status);
    }

    [Fact]
    public async Task ExpiredScanPublishesOneFailureAndReleasesNextLaunch()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"H:\Right");
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(PreparationRequest("op-expired-scan"));
        var journal = Path.Combine(EndpointJobLayout.Working(JobsRoot), "op-expired-scan.scan-locks.json");
        await artifacts.SaveLocksAsync(journal, [new("locked.bin", Now.AddMinutes(-11), "locked.bin")], CancellationToken.None);
        Queue(artifacts, fs, request);
        var reader = new FakeFileSystemReader([
            new FileSystemEntry(RelativeFilePath.Parse("locked.bin"), @"H:\Right\locked.bin", 5, Now)
        ]);
        var scan = new ScanService(reader, new FakeHashCalculator(DigestA), new FakeManifestWriter(), new FakeClock(Now));
        var runner = BuildService(fs, artifacts, scanService: scan);
        Task<ProcessOutcome?> Run() => runner.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);
        Assert.Equal(EndpointOperationStatus.Failed, (await Run())?.Status);
        var failure = Assert.Single(artifacts.Results).Value;
        Assert.Equal(EndpointOperationStatus.Failed, failure.Status);
        Assert.Contains("locked.bin", failure.Message);
        Assert.Equal(0, reader.Traversals);
        Queue(artifacts, fs, Sign(PreparationRequest("op-next-scan")));
        Assert.Equal(EndpointOperationStatus.Succeeded, (await Run())?.Status);
        Assert.Equal(1, reader.Traversals);
        Assert.Null(await Run());
        Assert.Single(artifacts.Results.Values, result => result.Status == EndpointOperationStatus.Failed);
    }

    [Fact]
    public async Task ProcessOneAsync_EnumerateAndHashWritesEndpointManifestResult()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"H:\Right");
        var artifacts = new FakeEndpointWorkArtifactStore();
        Queue(artifacts, fs, Sign(PreparationRequest("op-prep-success")));
        var writer = new FakeManifestWriter();
        var scan = new ScanService(
            new FakeFileSystemReader([
                new FileSystemEntry(RelativeFilePath.Parse("a.txt"), @"H:\Right\a.txt", 5, Now),
                new FileSystemEntry(RelativeFilePath.Parse("b.txt"), @"H:\Right\b.txt", 7, Now)
            ]),
            new FakeHashCalculator("hash"),
            writer,
            new FakeClock(Now));
        var service = BuildService(fs, artifacts, scanService: scan);

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Succeeded, outcome?.Status);
        var result = artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-prep-success"));
        Assert.Equal(EndpointOperationStatus.Succeeded, result.Status);
        Assert.Equal(EndpointJobLayout.CompletedEndpointWorkManifestPath(JobsRoot, "op-prep-success"), result.ManifestPath);
        Assert.Equal(2, result.FileCount);
        Assert.Equal(0, result.ErrorCount);
        Assert.Equal(12, result.TotalBytes);
        Assert.Equal(2, writer.WrittenEntries.Count);
        Assert.Equal("pair-1", writer.WrittenHeader?.FolderPairId);
        var progressPath = Path.Combine(
            JobsRoot,
            "working",
            EndpointJobLayout.EndpointWorkProgressFileName("op-prep-success"));
        Assert.True(artifacts.Progress.ContainsKey(progressPath));
        Assert.Equal(12, artifacts.Progress[progressPath].TotalBytesExpected);
    }

    [Fact]
    public async Task ProcessOneAsync_EnumerateAndHashUsesVolumeSchedulerAfterAuthorization()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"H:\Right");
        var artifacts = new FakeEndpointWorkArtifactStore();
        Queue(artifacts, fs, Sign(PreparationRequest("op-prep-scheduled")));
        var scheduler = new RecordingEndpointVolumeWorkScheduler();
        var service = BuildService(
            fs,
            artifacts,
            scanService: BuildScanService(),
            volumeScheduler: scheduler);

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Succeeded, outcome?.Status);
        var item = Assert.Single(scheduler.Items);
        Assert.Equal("op-prep-scheduled", item.OperationId.Value);
        Assert.Equal(EndpointOperationKind.EnumerateAndHash, item.OperationKind);
        Assert.Equal(@"H:\Right", item.LocalPath);
        Assert.Equal(EndpointVolumeWorkLaneKind.ContentHash, item.LaneKind);
    }

    [Fact]
    public async Task ProcessOneAsync_MetadataOnlyPreparationUsesMetadataSchedulerLane()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"H:\Right");
        var artifacts = new FakeEndpointWorkArtifactStore();
        Queue(artifacts, fs, Sign(PreparationRequest("op-prep-metadata-lane") with
        {
            ComputeHash = false
        }));
        var scheduler = new RecordingEndpointVolumeWorkScheduler();
        var service = BuildService(
            fs,
            artifacts,
            scanService: BuildScanService(),
            volumeScheduler: scheduler);

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Succeeded, outcome?.Status);
        var item = Assert.Single(scheduler.Items);
        Assert.Equal("op-prep-metadata-lane", item.OperationId.Value);
        Assert.Equal(EndpointVolumeWorkLaneKind.MetadataEnumeration, item.LaneKind);
    }

    [Fact]
    public async Task ProcessOneAsync_MetadataOnlyPreparationThrottlesProgressAndSkipsHashActivity()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"H:\Right");
        var artifacts = new FakeEndpointWorkArtifactStore();
        Queue(artifacts, fs, Sign(PreparationRequest("op-prep-metadata-throttle") with
        {
            ComputeHash = false
        }));
        var entries = Enumerable
            .Range(1, 207)
            .Select(index => new FileSystemEntry(
                RelativeFilePath.Parse($"file-{index:000}.jpg"),
                $@"H:\Right\file-{index:000}.jpg",
                1,
                Now))
            .ToArray();
        var scan = new ScanService(
            new FakeFileSystemReader(entries),
            new FakeHashCalculator("hash"),
            new FakeManifestWriter(),
            new FakeClock(Now));
        var service = BuildService(fs, artifacts, scanService: scan);

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Succeeded, outcome?.Status);
        Assert.InRange(artifacts.ProgressWriteCount, 1, 8);
        Assert.Empty(artifacts.Activity);
        var progress = artifacts.ProgressAt(EndpointWorkProgressPath("op-prep-metadata-throttle"));
        Assert.Equal(207, progress.FilesDiscovered);
        Assert.Equal(207, progress.TotalBytesExpected);
    }

    [Fact]
    public async Task ProcessOneAsync_EnumerateAndHashCoalescesProgressAndBatchesActivityForEveryFile()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"H:\Right");
        var artifacts = new FakeEndpointWorkArtifactStore();
        Queue(artifacts, fs, Sign(PreparationRequest("op-prep-activity")));
        var paths = Enumerable.Range(0, 500).Select(index => $"file-{index}.txt").ToArray();
        var scan = new ScanService(
            new FakeFileSystemReader(paths.Select(path =>
                new FileSystemEntry(RelativeFilePath.Parse(path), Path.Combine(@"H:\Right", path), 5, Now)).ToArray()),
            new FakeHashCalculator("hash"),
            new FakeManifestWriter(),
            new FakeClock(Now));
        var service = BuildService(fs, artifacts, scanService: scan, timeProvider: new FixedProgressTime());

        await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        var activityPath = Path.Combine(
            JobsRoot,
            "working",
            EndpointJobLayout.EndpointWorkActivityFileName("op-prep-activity"));
        var rows = artifacts.Activity[activityPath];
        Assert.Equal(paths, rows
            .Where(row => row.State == "Checked")
            .Select(row => row.RelativePath)
            .ToArray());
        Assert.InRange(artifacts.ProgressWriteCount, 1, 4);
        Assert.InRange(artifacts.ActivityWriteCount, 1, 10);
    }

    [Fact]
    public async Task ProcessOneAsync_ConcurrentCallsClaimDifferentIncomingRequestsBeforeAwaitedRead()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore
        {
            ReadRequestDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            ReadRequestStartedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        Queue(artifacts, fs, Sign(PreparationRequest("op-prep-1") with
        {
            RunId = "shared-preparation",
            AllowMissingAsEmpty = true,
            RootPath = @"H:\Missing1"
        }));
        Queue(artifacts, fs, Sign(PreparationRequest("op-prep-2") with
        {
            RunId = "shared-preparation",
            AllowMissingAsEmpty = true,
            RootPath = @"H:\Missing2"
        }));
        var service = BuildService(fs, artifacts, scanService: BuildScanService());

        var first = service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);
        await artifacts.ReadRequestStartedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        artifacts.ReadRequestDelayGate.SetResult();
        var outcomes = await Task.WhenAll(first, second);

        Assert.Contains(outcomes, outcome => outcome?.ActionId == "op-prep-1");
        Assert.Contains(outcomes, outcome => outcome?.ActionId == "op-prep-2");
        Assert.True(artifacts.Results.ContainsKey(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-prep-1")));
        Assert.True(artifacts.Results.ContainsKey(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-prep-2")));
    }

    [Fact]
    public async Task ProcessOneAsync_ProgressWriteAccessDeniedDoesNotFailPreparation()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"H:\Right");
        var artifacts = new FakeEndpointWorkArtifactStore
        {
            ThrowOnProgressWrite = true
        };
        Queue(artifacts, fs, Sign(PreparationRequest("op-prep-progress-race")));
        var writer = new FakeManifestWriter();
        var scan = new ScanService(
            new FakeFileSystemReader([
                new FileSystemEntry(RelativeFilePath.Parse("a.txt"), @"H:\Right\a.txt", 5, Now)
            ]),
            new FakeHashCalculator("hash"),
            writer,
            new FakeClock(Now));
        var service = BuildService(fs, artifacts, scanService: scan);

        var outcome = await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointOperationStatus.Succeeded, outcome?.Status);
        var result = artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-prep-progress-race"));
        Assert.Equal(EndpointOperationStatus.Succeeded, result.Status);
        Assert.Equal(1, result.FileCount);
        Assert.Equal(0, result.ErrorCount);
        Assert.Single(writer.WrittenEntries);
    }

    [Fact]
    public async Task ProcessOneAsync_PreparationMissingRootAllowedWritesEmptyManifest()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        Queue(artifacts, fs, Sign(PreparationRequest("op-prep-missing") with
        {
            AllowMissingAsEmpty = true,
            RootPath = @"H:\Missing"
        }));
        var writer = new FakeManifestWriter();
        var service = BuildService(fs, artifacts, scanService: BuildScanService(writer: writer));

        await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        var result = artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-prep-missing"));
        Assert.Equal(EndpointOperationStatus.Succeeded, result.Status);
        Assert.Equal(0, result.FileCount);
        Assert.Equal(0, result.ErrorCount);
        Assert.Equal(0, result.TotalBytes);
        Assert.Equal(0, writer.WrittenFooter?.TotalFiles);
        Assert.Equal(@"H:\Missing", writer.WrittenHeader?.RootPath);
    }

    [Fact]
    public async Task ProcessOneAsync_PreparationRootOutsidePolicyIsRejectedBeforeScan()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"H:\Right");
        var artifacts = new FakeEndpointWorkArtifactStore();
        Queue(artifacts, fs, Sign(PreparationRequest("op-prep-policy")));
        var writer = new FakeManifestWriter();
        var service = BuildService(fs, artifacts, scanService: BuildScanService(writer: writer));

        var outcome = await service.ProcessOneAsync(
            JobsRoot,
            _endpointId,
            new PathAllowlist([@"H:\Allowed"]));

        Assert.Equal(EndpointOperationStatus.Rejected, outcome?.Status);
        Assert.Empty(writer.WrittenEntries);
        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-prep-policy"));
        Assert.Equal(EndpointOperationStatus.Rejected, result.Status);
        Assert.Contains("path policy", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProcessOneAsync_MalformedRequestWritesDurableFailure()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var path = IncomingPath("op-malformed");
        fs.AddFile(path, "{}"u8.ToArray(), Now);
        artifacts.ThrowOnRead.Add(path);
        var service = BuildService(fs, artifacts);

        await service.ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(
            EndpointOperationStatus.Failed,
            artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-malformed")).Status);
    }

    [Fact]
    public async Task RecoverAsync_ValidWorkingRequestIsRecoveredForProcessing()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(DestinationRequest("op-working"));
        var workingPath = WorkingPath("op-working");
        var incomingPath = IncomingPath("op-working");
        artifacts.Requests[workingPath] = request;
        fs.AddFile(workingPath, "{}"u8.ToArray(), Now);
        var recovery = new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now));

        var report = await recovery.RecoverAsync(JobsRoot, _endpointId);

        var item = Assert.Single(report.Items);
        Assert.Equal("op-working", item.OperationId);
        Assert.Equal(EndpointWorkRecoveryOutcome.RecoveredClaimedRequest, item.Outcome);
        Assert.False(fs.HasFile(workingPath));
        Assert.True(fs.HasFile(incomingPath));
        Assert.False(artifacts.Results.ContainsKey(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-working")));
    }

    [Fact]
    public async Task RecoverAsync_MalformedWorkingRequestIsFailedAndPreserved()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var workingPath = WorkingPath("op-malformed-working");
        fs.AddFile(workingPath, "{}"u8.ToArray(), Now);
        artifacts.ThrowOnRead.Add(workingPath);
        var recovery = new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now));

        var report = await recovery.RecoverAsync(JobsRoot, _endpointId);

        var item = Assert.Single(report.Items);
        Assert.Equal("op-malformed-working", item.OperationId);
        Assert.Equal(EndpointWorkRecoveryOutcome.FailedClaimedRequest, item.Outcome);
        Assert.False(fs.HasFile(workingPath));
        Assert.True(fs.HasFile(FailedRequestPath("op-malformed-working")));
        Assert.Equal(
            EndpointOperationStatus.Failed,
            artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-malformed-working")).Status);
    }

    [Fact]
    public async Task RecoverAsync_WrongEndpointWorkingRequestIsFailedAndPreserved()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(DestinationRequest("op-wrong-working") with
        {
            EndpointId = EndpointIdentity.Parse("firebird")
        });
        var workingPath = WorkingPath("op-wrong-working");
        artifacts.Requests[workingPath] = request;
        fs.AddFile(workingPath, "{}"u8.ToArray(), Now);
        var recovery = new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now));

        var report = await recovery.RecoverAsync(JobsRoot, _endpointId);

        var item = Assert.Single(report.Items);
        Assert.Equal("op-wrong-working", item.OperationId);
        Assert.Equal(EndpointWorkRecoveryOutcome.FailedClaimedRequest, item.Outcome);
        Assert.False(fs.HasFile(workingPath));
        Assert.True(fs.HasFile(FailedRequestPath("op-wrong-working")));
        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-wrong-working"));
        Assert.Equal(EndpointOperationStatus.Failed, result.Status);
        Assert.Contains("not local endpoint", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RecoverAsync_DuplicateIncomingRequestFailsClaimedRequestForInspection()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(DestinationRequest("op-duplicate-recovery"));
        var workingPath = WorkingPath("op-duplicate-recovery");
        var incomingPath = IncomingPath("op-duplicate-recovery");
        artifacts.Requests[workingPath] = request;
        artifacts.Requests[incomingPath] = request;
        fs.AddFile(workingPath, "{}"u8.ToArray(), Now);
        fs.AddFile(incomingPath, "{}"u8.ToArray(), Now);
        var recovery = new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now));

        var report = await recovery.RecoverAsync(JobsRoot, _endpointId);

        var item = Assert.Single(report.Items);
        Assert.Equal(EndpointWorkRecoveryOutcome.FailedClaimedRequest, item.Outcome);
        Assert.True(fs.HasFile(incomingPath));
        Assert.False(fs.HasFile(workingPath));
        Assert.True(fs.HasFile(FailedRequestPath("op-duplicate-recovery")));
        var result = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, "op-duplicate-recovery"));
        Assert.Equal(EndpointOperationStatus.Failed, result.Status);
        Assert.Contains("duplicate", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("foreign")]
    [InlineData("wrong-folder")]
    [InlineData("both")]
    public async Task RecoveryKeepsClaimWhenCessationEvidenceIsAmbiguous(string issue)
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(DestinationRequest("op-uncertain"));
        var id = request.OperationId.Value;
        artifacts.Requests[WorkingPath(id)] = request;
        fs.AddFile(WorkingPath(id), "{}"u8.ToArray(), Now);
        var result = new EndpointWorkResult
        {
            OperationId = issue == "foreign" ? EndpointOperationId.Parse("op-foreign") : request.OperationId,
            EndpointId = request.EndpointId,
            Status = issue == "wrong-folder" ? EndpointOperationStatus.Failed : EndpointOperationStatus.Succeeded,
            CompletedAt = Now
        };
        artifacts.Results[EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, id)] = result;
        if (issue == "both")
            artifacts.Results[EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, id)] =
                result with { Status = EndpointOperationStatus.Failed };

        var recovery = new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now));
        await Assert.ThrowsAsync<InvalidDataException>(() => recovery.RecoverAsync(JobsRoot, request.EndpointId));
        Assert.True(fs.HasFile(WorkingPath(id)));
        Assert.False(fs.HasFile(IncomingPath(id)));
    }

    [Fact]
    public async Task ExpiredInvalidSuccessDoesNotStopRestartedRunnerOrRevisitPayload()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var draft = SourceBatchRequest("op-expired-bad");
        var item = draft.Items![0];
        var expired = Sign(draft with { Items = [item], RecoveryHours = 0 });
        var id = expired.OperationId.Value;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Queue(artifacts, fs, expired);
        await artifacts.WriteRunAsync(EndpointJobLayout.ActiveRun(JobsRoot), new(1, expired.EndpointId.Value,
            [new EndpointRunClaim(id, "orchestrator/run-1", expired.Authorization!.Signature, Now.AddDays(-2))]), limit.Token);
        var proof = EndpointJobLayout.EndpointSourceProofPath(JobsRoot, id, item.ActionId);
        await artifacts.WriteItemStateAsync(ItemStateFor(expired, item, EndpointWorkItemStatus.Succeeded,
            sourceProofPath: proof) with { ActualChecksum = DigestA, ChecksumAlgorithm = "SHA-256" },
            EndpointJobLayout.EndpointWorkItemStatePath(JobsRoot, id, item.ActionId), limit.Token);
        var healthy = Sign(draft with
        {
            OperationId = EndpointOperationId.Parse("op-healthy"), RunId = "next", Items = [draft.Items[1]]
        });
        fs.AddFile(item.SourcePath!, "alpha"u8.ToArray(), Now);
        fs.AddFile(draft.Items[1].SourcePath!, "beta"u8.ToArray(), Now);
        Queue(artifacts, fs, healthy);
        var service = BuildService(fs, artifacts, new FakeHashCalculator(DigestA));
        var runner = new EndpointWorkRunner(service, TimeSpan.FromMilliseconds(5), maxConcurrentWork: 1);
        var count = 0;
        runner.OnProcessed += _ => { if (++count == 2) limit.Cancel(); };
        await runner.RunAsync(JobsRoot, expired.EndpointId, UnrestrictedEndpointPathPolicy.Instance, limit.Token);
        Assert.Equal(2, count);
        var failed = artifacts.ResultAt(EndpointJobLayout.FailedEndpointWorkFailurePath(JobsRoot, id));
        Assert.Equal(EndpointFailureKind.InvalidOrUntrustedResponse, Assert.Single(failed.Items!).FailureKind);
        var succeeded = artifacts.ResultAt(EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, healthy.OperationId.Value));
        Assert.Equal(EndpointOperationStatus.Succeeded, succeeded.Status);
        Assert.Equal(1, fs.CopyWithHashCallCount);
        Assert.False(fs.HasFile(item.StagedPayloadPath!));
    }

    [Fact]
    public async Task RecoverAsync_DoesNotOverwriteCompletedTerminalResult()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(DestinationRequest("op-terminal"));
        var workingPath = WorkingPath("op-terminal");
        var completedRequestPath = Path.Combine(JobsRoot, "completed", "op-terminal", EndpointJobLayout.EndpointWorkRequestFileName("op-terminal"));
        artifacts.Requests[workingPath] = request;
        fs.AddFile(workingPath, "{}"u8.ToArray(), Now);
        var completedPath = EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-terminal");
        artifacts.Results[completedPath] = new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse("op-terminal"),
            EndpointId = _endpointId,
            Status = EndpointOperationStatus.Succeeded,
            CompletedAt = Now.AddMinutes(-1),
            Message = "original terminal result"
        };
        var recovery = new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now));

        var report = await recovery.RecoverAsync(JobsRoot, _endpointId);

        var item = Assert.Single(report.Items);
        Assert.Equal(EndpointWorkRecoveryOutcome.TerminalResultPreserved, item.Outcome);
        Assert.False(fs.HasFile(workingPath));
        Assert.True(fs.HasFile(completedRequestPath));
        var result = artifacts.ResultAt(completedPath);
        Assert.Equal(EndpointOperationStatus.Succeeded, result.Status);
        Assert.Equal("original terminal result", result.Message);
    }

    [Fact]
    public async Task DisputedRowsSurviveRequestRetirementAndJournalRecovery()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(DestinationBatchRequest("op-terminal"));
        var working = WorkingPath("op-terminal");
        artifacts.Requests[working] = request;
        fs.AddFile(working, "{}"u8.ToArray(), Now);
        var path = EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-terminal");
        var row = new EndpointWorkResultItem
        {
            ActionId = request.Items![0].ActionId, RelativePath = request.Items[0].RelativePath,
            AttemptCount = 1, Status = EndpointOperationStatus.Succeeded
        };
        artifacts.Results[path] = new EndpointWorkResult
        {
            OperationId = request.OperationId, EndpointId = _endpointId, CompletedAt = Now,
            Status = EndpointOperationStatus.Succeeded, Items = [row, row]
        };
        await artifacts.WriteRunAsync(EndpointJobLayout.ActiveRun(JobsRoot), new(1, _endpointId.Value,
            [new EndpointRunClaim("op-terminal", "orchestrator/run-1", request.Authorization!.Signature, Now)]),
            TestContext.Current.CancellationToken);
        var recovery = new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now));
        var report = await recovery.RecoverAsync(JobsRoot, _endpointId);
        Assert.Equal(EndpointWorkRecoveryOutcome.TerminalResultPreserved, Assert.Single(report.Items).Outcome);
        Assert.False(fs.HasFile(working));

        // A second restart after the move, before the launch journal has been released.
        var next = Sign(PreparationRequest("op-next") with
        {
            RunId = "next", EndpointId = _endpointId, AllowMissingAsEmpty = true, RootPath = @"H:\Other"
        });
        Queue(artifacts, fs, next);
        var result = await BuildService(fs, artifacts).ProcessOneAsync(JobsRoot, _endpointId, UnrestrictedEndpointPathPolicy.Instance);
        Assert.Equal(EndpointOperationStatus.Succeeded, result?.Status);
        Assert.Equal(2, artifacts.ResultAt(path).Items!.Count);
    }

    [Fact]
    public async Task RecoverAsync_DoesNotIncrementItemAttemptCount()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var request = Sign(SourceBatchRequest("op-attempt-recovery"));
        var first = request.Items![0];
        var workingPath = WorkingPath("op-attempt-recovery");
        artifacts.Requests[workingPath] = request;
        fs.AddFile(workingPath, "{}"u8.ToArray(), Now);
        var itemStatePath = EndpointJobLayout.EndpointWorkItemStatePath(
            JobsRoot,
            "op-attempt-recovery",
            first.ActionId);
        artifacts.ItemStates[itemStatePath] = ItemStateFor(
            request,
            first,
            EndpointWorkItemStatus.Queued,
            attemptCount: 2) with
        {
            UpdatedAt = Now.AddMinutes(-1),
            LastFailureKind = EndpointFailureKind.EndpointReturnedError,
            LastFailureMessage = "interrupted after a real earlier failure"
        };
        var recovery = new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now));

        await recovery.RecoverAsync(JobsRoot, EndpointIdentity.Parse("firebird"));

        var state = artifacts.ItemStates[itemStatePath];
        Assert.Equal(2, state.AttemptCount);
        Assert.Equal(EndpointWorkItemStatus.Queued, state.Status);
    }

    [Fact]
    public async Task RecoverAsync_CompletedEndpointWorkResultSurvivesRestart()
    {
        var fs = new FakeFileSystem();
        var artifacts = new FakeEndpointWorkArtifactStore();
        var completedPath = EndpointJobLayout.CompletedEndpointWorkResultPath(JobsRoot, "op-complete");
        artifacts.Results[completedPath] = new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse("op-complete"),
            EndpointId = _endpointId,
            Status = EndpointOperationStatus.Succeeded,
            CompletedAt = Now
        };
        var recovery = new EndpointWorkRecoveryService(fs, artifacts, new FakeClock(Now));

        var report = await recovery.RecoverAsync(JobsRoot, _endpointId);

        Assert.Empty(report.Items);
        Assert.Equal(EndpointOperationStatus.Succeeded, artifacts.ResultAt(completedPath).Status);
    }

    private static EndpointWorkService BuildService(
        FakeFileSystem fs,
        FakeEndpointWorkArtifactStore artifacts,
        IHashCalculator? hash = null,
        ScanService? scanService = null,
        IEndpointVolumeWorkScheduler? volumeScheduler = null,
        TimeProvider? timeProvider = null,
        IClock? clock = null) =>
        new(
            fs,
            hash ?? new FakeHashCalculator(),
            scanService ?? BuildScanService(hash),
            artifacts,
            new FakeEndpointWorkTrustService(),
            clock ?? new FakeClock(Now),
            volumeScheduler: volumeScheduler,
            timeProvider: timeProvider);

    // Provides predictable progress time values so assertions can depend on stable evidence.
    private sealed class FixedProgressTime : TimeProvider
    {
        public override long GetTimestamp() => 100;
    }

    private static ScanService BuildScanService(
        IHashCalculator? hash = null,
        FakeManifestWriter? writer = null) =>
        new(
            new FakeFileSystemReader([]),
            hash ?? new FakeHashCalculator(),
            writer ?? new FakeManifestWriter(),
            new FakeClock(Now));

    private static EndpointWorkRequest Sign(EndpointWorkRequest request) =>
        new FakeEndpointWorkTrustService().Sign(request);

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    private static EndpointWorkRequest SourceRequest(string operationId) => new()
    {
        OperationId = EndpointOperationId.Parse(operationId),
        OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
        EndpointId = EndpointIdentity.Parse("firebird"),
        OperationKind = EndpointOperationKind.SourceTransfer,
        RunId = "run-1",
        SourceEndpointId = EndpointIdentity.Parse("firebird"),
        DestinationEndpointId = EndpointIdentity.Parse("aegis"),
        SourceSide = EndpointSide.Left,
        DestinationSide = EndpointSide.Right,
        SourcePath = @"C:\Left\file.bin",
        DestinationPath = @"H:\Right\file.bin",
        StagedPayloadPath = ExpectedSourceStagedPath(),
        ExpectedSizeBytes = 7,
        ExpectedLastModifiedUtc = Now,
        ExpectedChecksum = null,
        ExpectedChecksumAlgorithm = "SHA-256",
        RequestedAt = Now
    };

    private static EndpointWorkRequest SourceBatchRequest(string operationId) => new()
    {
        OperationId = EndpointOperationId.Parse(operationId),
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
                RelativePath = "a.bin",
                SourceSide = EndpointSide.Left,
                DestinationSide = EndpointSide.Right,
                SourcePath = @"C:\Left\a.bin",
                DestinationPath = @"H:\Right\a.bin",
                StagedPayloadPath = @"H:\.AegisSyncStaging\a.bin",
                ExpectedSizeBytes = 5,
                ExpectedLastModifiedUtc = Now,
                FinalizationMode = FinalizationMode.CreateNew
            },
            new EndpointWorkItem
            {
                ActionId = "act-0002",
                RelativePath = "b.bin",
                SourceSide = EndpointSide.Left,
                DestinationSide = EndpointSide.Right,
                SourcePath = @"C:\Left\b.bin",
                DestinationPath = @"H:\Right\b.bin",
                StagedPayloadPath = @"H:\.AegisSyncStaging\b.bin",
                ExpectedSizeBytes = 4,
                ExpectedLastModifiedUtc = Now,
                FinalizationMode = FinalizationMode.CreateNew
            }
        ]
    };

    private static EndpointWorkRequest DestinationRequest(string operationId) => new()
    {
        OperationId = EndpointOperationId.Parse(operationId),
        OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
        EndpointId = EndpointIdentity.Parse("aegis"),
        OperationKind = EndpointOperationKind.DestinationVerifyFinalize,
        RunId = "run-1",
        SourceEndpointId = EndpointIdentity.Parse("firebird"),
        DestinationEndpointId = EndpointIdentity.Parse("aegis"),
        SourceSide = EndpointSide.Left,
        DestinationSide = EndpointSide.Right,
        DestinationPath = @"H:\Right\file.bin",
        StagedPayloadPath = DestinationVolumeStagingPaths.ResolveStagingRoot(@"H:\Right\file.bin") + @"\incoming\file.bin",
        ExpectedSizeBytes = 7,
        ExpectedLastModifiedUtc = Now,
        ExpectedChecksum = DigestA,
        ExpectedChecksumAlgorithm = "SHA-256",
        RequestedAt = Now,
        FinalizationMode = FinalizationMode.CreateNew
    };

    private static EndpointWorkRequest DestinationBatchRequest(string operationId) => new()
    {
        OperationId = EndpointOperationId.Parse(operationId),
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
                RelativePath = "a.bin",
                SourceSide = EndpointSide.Left,
                DestinationSide = EndpointSide.Right,
                DestinationPath = @"H:\Right\a.bin",
                StagedPayloadPath = @"H:\.AegisSyncStaging\a.bin",
                ExpectedSizeBytes = 5,
                ExpectedLastModifiedUtc = Now,
                ExpectedChecksum = DigestA,
                ExpectedChecksumAlgorithm = "SHA-256",
                FinalizationMode = FinalizationMode.CreateNew
            },
            new EndpointWorkItem
            {
                ActionId = "act-0002",
                RelativePath = "b.bin",
                SourceSide = EndpointSide.Left,
                DestinationSide = EndpointSide.Right,
                DestinationPath = @"H:\Right\b.bin",
                StagedPayloadPath = @"H:\.AegisSyncStaging\b.bin",
                ExpectedSizeBytes = 4,
                ExpectedLastModifiedUtc = Now,
                ExpectedChecksum = DigestA,
                ExpectedChecksumAlgorithm = "SHA-256",
                FinalizationMode = FinalizationMode.CreateNew
            }
        ]
    };

    private static EndpointWorkItemState ItemStateFor(
        EndpointWorkRequest request,
        EndpointWorkItem item,
        EndpointWorkItemStatus status,
        int attemptCount = 0,
        string? sourceProofPath = null) => new()
    {
        OperationId = request.OperationId,
        EndpointId = request.EndpointId,
        RunId = request.RunId!,
        ActionId = item.ActionId,
        RelativePath = item.RelativePath,
        SourceSide = item.SourceSide!.Value,
        DestinationSide = item.DestinationSide!.Value,
        Status = status,
        AttemptCount = attemptCount,
        SourceProofPath = sourceProofPath,
        StagedPayloadPath = item.StagedPayloadPath,
        FinalDestinationPath = item.DestinationPath,
        ExpectedChecksum = item.ExpectedChecksum,
        ChecksumAlgorithm = item.ExpectedChecksum is null ? null : item.ExpectedChecksumAlgorithm,
        FinalSizeBytes = status == EndpointWorkItemStatus.Succeeded ? item.ExpectedSizeBytes : null,
        UpdatedAt = Now
    };

    private static EndpointSourceProof SourceProofFor(
        EndpointWorkRequest request,
        EndpointWorkItem item,
        string checksum) => new()
    {
        OperationId = item.SourceProofPath is null
            ? request.OperationId
            : EndpointOperationId.Parse(Path.GetFileName(item.SourceProofPath)[..^($".{item.ActionId}.endpoint-source-proof.json".Length)]),
        RunId = request.RunId!,
        ActionId = item.ActionId,
        RelativePath = item.RelativePath,
        SourceSide = item.SourceSide!.Value,
        DestinationSide = item.DestinationSide!.Value,
        SourceEndpointId = request.SourceEndpointId!,
        DestinationEndpointId = request.DestinationEndpointId!,
        StagedPayloadPath = item.StagedPayloadPath!,
        FinalDestinationPath = item.DestinationPath!,
        FinalSizeBytes = item.ExpectedSizeBytes!.Value,
        Checksum = checksum,
        ChecksumAlgorithm = item.ExpectedChecksumAlgorithm,
        ExpectedSourceSizeBytes = item.ExpectedSizeBytes.Value,
        ExpectedSourceLastModifiedUtc = item.ExpectedLastModifiedUtc!.Value,
        FinalizationMode = item.FinalizationMode!.Value,
        CreatedAt = Now
    };

    private static EndpointWorkRequest PreparationRequest(string operationId) => new()
    {
        OperationId = EndpointOperationId.Parse(operationId),
        OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
        EndpointId = EndpointIdentity.Parse("aegis"),
        OperationKind = EndpointOperationKind.EnumerateAndHash,
        Side = EndpointSide.Right,
        FolderPairId = "pair-1",
        RootPath = @"H:\Right",
        AllowMissingAsEmpty = false,
        RequestedAt = Now
    };

    private static void Queue(
        FakeEndpointWorkArtifactStore artifacts,
        FakeFileSystem fs,
        EndpointWorkRequest request)
    {
        var path = IncomingPath(request.OperationId.Value);
        artifacts.Requests[path] = request;
        fs.AddFile(path, "{}"u8.ToArray(), Now);
    }

    private static string IncomingPath(string operationId) =>
        Path.Combine(JobsRoot, "incoming", EndpointJobLayout.EndpointWorkRequestFileName(operationId));

    private static string WorkingPath(string operationId) =>
        Path.Combine(JobsRoot, "working", EndpointJobLayout.EndpointWorkRequestFileName(operationId));

    private static string FailedRequestPath(string operationId) =>
        Path.Combine(JobsRoot, "failed", operationId, EndpointJobLayout.EndpointWorkRequestFileName(operationId));

    private static string EndpointWorkProgressPath(string operationId) =>
        Path.Combine(JobsRoot, "working", EndpointJobLayout.EndpointWorkProgressFileName(operationId));

    private static string ExpectedSourceStagedPath() =>
        Path.Combine(DestinationVolumeStagingPaths.ResolveStagingRoot(@"H:\Right\file.bin"), "incoming", "file.bin");

    // Provides a controllable endpoint work artifact store so the test can exercise its caller in isolation.
    private sealed class FakeEndpointWorkArtifactStore : IEndpointWorkArtifactStore
    {
        private readonly Dictionary<string, EndpointRunCheckpoint> _checkpoints = new(StringComparer.OrdinalIgnoreCase);
        public Action<EndpointRunCheckpoint>? BeforeRunWrite { get; set; }
        public Task<EndpointRunCheckpoint?> ReadRunAsync(string path, CancellationToken ct) =>
            Task.FromResult(_checkpoints.GetValueOrDefault(path));
        public Task WriteRunAsync(string path, EndpointRunCheckpoint checkpoint, CancellationToken ct)
        {
            BeforeRunWrite?.Invoke(checkpoint);
            _checkpoints[path] = checkpoint;
            return Task.CompletedTask;
        }

        private readonly Dictionary<string, SingleTransferAttempts> _attempts = [];
        public Task<SingleTransferAttempts?> ReadAttemptsAsync(string path, CancellationToken ct) =>
            Task.FromResult(_attempts.GetValueOrDefault(path));
        public Task SaveAttemptsAsync(string path, SingleTransferAttempts attempts, CancellationToken ct)
        {
            _attempts[path] = attempts;
            return Task.CompletedTask;
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, FakeScanLockJournal.State> _scans = new();
        public IScanLockJournal OpenScanLocks(string path, string? revision) =>
            new FakeScanLockJournal(_scans.GetOrAdd(path, key => new FakeScanLockJournal.State(revision, _locks.GetValueOrDefault(key) ?? [], change =>
                LockBytes += System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(change, LockOptions).Length)), revision);

        private readonly Dictionary<string, EndpointFileLock[]> _locks = [];
        public int RowReads { get; private set; }
        public long LockBytes { get; private set; }
        private static readonly System.Text.Json.JsonSerializerOptions LockOptions = new() { WriteIndented = true };
        public Task<EndpointFileLock[]> ReadLocksAsync(string path, CancellationToken ct) =>
            Task.FromResult(_locks.GetValueOrDefault(path) ?? []);
        public Task SaveLocksAsync(string path, EndpointFileLock[] locks, CancellationToken ct)
        {
            LockBytes += System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(locks, LockOptions).Length;
            _locks[path] = locks;
            return Task.CompletedTask;
        }

        public Dictionary<string, EndpointFinalizationIntent> FinalizationIntents { get; } = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, EndpointRecoveredClaim> _recoveredClaims = new(StringComparer.OrdinalIgnoreCase);
        public Action<EndpointWorkResult>? AfterWriteResult { get; set; }
        public Action<EndpointWorkResult>? BeforeWriteResult { get; set; }

        public Task WriteRecoveredClaimAsync(EndpointRecoveredClaim claim, string path, CancellationToken cancellationToken)
        {
            lock (_gate)
                _recoveredClaims[path] = claim;
            return Task.CompletedTask;
        }

        public Task<EndpointRecoveredClaim?> TryReadRecoveredClaimAsync(string path, CancellationToken cancellationToken)
        {
            lock (_gate)
                return Task.FromResult(_recoveredClaims.GetValueOrDefault(path));
        }

        public Task WriteFinalizationIntentAsync(
            EndpointFinalizationIntent intent, string path, CancellationToken cancellationToken)
        {
            lock (_gate)
                FinalizationIntents[path] = intent;
            return Task.CompletedTask;
        }

        public Action<string, bool>? BeforeRecordRead { get; set; }
        public Task<EndpointFinalizationIntent?> TryReadFinalizationIntentAsync(
            string path, CancellationToken cancellationToken)
        {
            BeforeRecordRead?.Invoke(path, true);
            lock (_gate)
                return Task.FromResult(FinalizationIntents.GetValueOrDefault(path));
        }
        private readonly object _gate = new();
        public Dictionary<string, EndpointWorkRequest> Requests { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, EndpointWorkProgress> Progress { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<EndpointWorkActivity>> Activity { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, EndpointWorkResult> Results { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, EndpointWorkItemState> ItemStates { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, EndpointSourceProof> SourceProofs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> ProofReads { get; } = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, EndpointDestinationCursor> _destinationCursors = new(StringComparer.OrdinalIgnoreCase);
        public int ProgressWriteCount { get; private set; }
        public int ActivityWriteCount { get; private set; }
        public HashSet<string> ThrowOnRead { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool ThrowOnProgressWrite { get; init; }
        public bool FailNextSuccessWrite { get; set; }
        public TaskCompletionSource? ReadRequestDelayGate { get; init; }
        public TaskCompletionSource? ReadRequestStartedSignal { get; init; }
        public Action<string>? OnRequestRead { get; set; }

        public async Task<EndpointWorkRequest> ReadRequestAsync(string path, CancellationToken cancellationToken = default)
        {
            OnRequestRead?.Invoke(path);
            ReadRequestStartedSignal?.TrySetResult();
            if (ReadRequestDelayGate is not null)
                await ReadRequestDelayGate.Task.WaitAsync(cancellationToken);
            if (ThrowOnRead.Contains(path))
                throw new InvalidDataException("bad endpoint work request");
            lock (_gate)
            {
                if (Requests.TryGetValue(path, out var request))
                    return request;

                var fileName = Path.GetFileName(path);
                var movedRequest = Requests.First(pair =>
                    string.Equals(Path.GetFileName(pair.Key), fileName, StringComparison.OrdinalIgnoreCase));
                Requests[path] = movedRequest.Value;
                return movedRequest.Value;
            }
        }

        public Task WriteRequestAsync(EndpointWorkRequest request, string path, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                Requests[path] = request;
            }
            return Task.CompletedTask;
        }

        public Task WriteProgressAsync(EndpointWorkProgress progress, string path, CancellationToken cancellationToken = default)
        {
            if (ThrowOnProgressWrite)
                throw new UnauthorizedAccessException("Access to the path is denied.");
            lock (_gate)
            {
                ProgressWriteCount++;
                Progress[path] = progress;
            }
            return Task.CompletedTask;
        }

        public Task<EndpointWorkProgress> ReadProgressAsync(string path, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                return Task.FromResult(Progress[path]);
            }
        }

        public Task AppendActivityAsync(
            IReadOnlyList<EndpointWorkActivity> activities,
            string path,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!Activity.TryGetValue(path, out var rows))
                {
                    rows = [];
                    Activity[path] = rows;
                }

                ActivityWriteCount++;
                rows.AddRange(activities);
            }

            return Task.CompletedTask;
        }

        public Task WriteResultAsync(EndpointWorkResult result, string path, CancellationToken cancellationToken = default)
        {
            BeforeWriteResult?.Invoke(result);
            lock (_gate)
            {
                Results[path] = result;
            }
            AfterWriteResult?.Invoke(result);
            return Task.CompletedTask;
        }

        public bool ResultExists(string path)
        {
            lock (_gate)
            {
                return Results.ContainsKey(path);
            }
        }

        public async Task<EndpointWorkResult> ReadResultEnvelopeAsync(string path, CancellationToken cancellationToken) =>
            (await ReadResultAsync(path, cancellationToken)) with { Items = null };

        public Task<EndpointWorkResult> ReadResultAsync(string path, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                return Task.FromResult(Results[path]);
            }
        }

        public bool? InterruptPreservation { get; set; }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, EndpointMirrorIntent>
            _mirror = new(StringComparer.OrdinalIgnoreCase);

        public bool HasMirrorIntent => !_mirror.IsEmpty;

        public Task WriteMirrorIntentAsync(EndpointMirrorIntent intent, string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _mirror[path] = intent;
            return Task.CompletedTask;
        }

        public Task<EndpointMirrorIntent?> TryReadMirrorIntentAsync(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_mirror.GetValueOrDefault(path));
        }

        public Task WriteItemStateAsync(
            EndpointWorkItemState state,
            string path,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (state.Status == EndpointWorkItemStatus.DestinationVerificationFailed &&
                    InterruptPreservation == state.FailedPayloadSettled)
                {
                    InterruptPreservation = null;
                    if (!state.FailedPayloadSettled)
                        ItemStates[path] = state;
                    throw new OperationCanceledException("Interrupt before or after preservation.");
                }
                if (state.Status == EndpointWorkItemStatus.Succeeded && FailNextSuccessWrite)
                {
                    FailNextSuccessWrite = false;
                    throw new IOException("Unable to publish state after proof.");
                }
                ItemStates[path] = state;
            }

            return Task.CompletedTask;
        }

        public Task<EndpointWorkItemState?> TryReadItemStateAsync(
            string path,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                RowReads++;
                return Task.FromResult(ItemStates.TryGetValue(path, out var state) ? state : null);
            }
        }

        public Task<IReadOnlyList<EndpointWorkItemState>> ReadItemStatesAsync(
            string directory,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                return Task.FromResult<IReadOnlyList<EndpointWorkItemState>>(
                    ItemStates
                        .Where(pair => string.Equals(Path.GetDirectoryName(pair.Key), directory, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(pair => pair.Value)
                        .ToArray());
            }
        }

        public Task WriteSourceProofAsync(
            EndpointSourceProof proof,
            string path,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                SourceProofs[path] = proof;
            }

            return Task.CompletedTask;
        }

        public Task<EndpointSourceProof?> TryReadSourceProofAsync(
            string path,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                BeforeRecordRead?.Invoke(path, false);
                ProofReads[path] = ProofReads.GetValueOrDefault(path) + 1;
                return Task.FromResult(SourceProofs.TryGetValue(path, out var proof) ? proof : null);
            }
        }

        public void LoseCursor(bool corrupt)
        {
            var (key, saved) = Assert.Single(_destinationCursors);
            if (corrupt)
                _destinationCursors[key] = saved with { NextItem = 3 };
            else
                _destinationCursors.Clear();
        }

        public Task<EndpointDestinationCursor?> ReadDestinationCursorAsync(string path, CancellationToken cancellationToken)
        {
            lock (_gate)
                return Task.FromResult(_destinationCursors.GetValueOrDefault(path));
        }

        public Task WriteDestinationCursorAsync(
            EndpointDestinationCursor cursor, string path, CancellationToken cancellationToken)
        {
            lock (_gate)
                _destinationCursors[path] = cursor;
            return Task.CompletedTask;
        }

        public EndpointWorkResult ResultAt(string path)
        {
            lock (_gate)
            {
                return Results[path];
            }
        }

        public EndpointWorkProgress ProgressAt(string path)
        {
            lock (_gate)
            {
                return Progress[path];
            }
        }
    }

    // Records endpoint volume work scheduler interactions so the test can assert what was sent.
    private sealed class RecordingEndpointVolumeWorkScheduler : IEndpointVolumeWorkScheduler
    {
        public List<EndpointVolumeWorkItem> Items { get; } = [];

        public Task<T> RunAsync<T>(
            EndpointVolumeWorkItem item,
            Func<CancellationToken, Task<T>> work,
            CancellationToken cancellationToken = default)
        {
            Items.Add(item);
            return work(cancellationToken);
        }
    }

    // Provides a controllable endpoint work trust service so the test can exercise its caller in isolation.
    private sealed class FakeEndpointWorkTrustService : IEndpointWorkTrustService
    {

        public EndpointWorkRequest Sign(EndpointWorkRequest request) => request with
        {
            Authorization = new EndpointWorkAuthorization
            {
                OrchestratorId = request.OrchestratorId.Value,
                EndpointId = request.EndpointId.Value,
                KeyId = "test",
                Signature = "signed"
            }
        };

        public EndpointWorkTrustValidation Validate(EndpointWorkRequest request) =>
            request.Authorization?.Signature == "signed"
                ? EndpointWorkTrustValidation.Authorized
                : EndpointWorkTrustValidation.Rejected("Endpoint work request is not signed by a trusted orchestrator.");
    }
}
