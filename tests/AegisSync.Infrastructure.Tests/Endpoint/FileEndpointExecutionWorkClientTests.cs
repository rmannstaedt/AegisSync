namespace AegisSync.Infrastructure.Tests;

// Verifies file endpoint execution work client behavior against its callers' expectations.
public sealed class FileEndpointExecutionWorkClientTests : IDisposable
{
    private const string DigestA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string DigestB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private readonly TempDirectory _dir = new();
    private readonly JsonEndpointWorkArtifactStore _store = new();
    private static readonly DateTimeOffset Now = new(2026, 6, 4, 21, 0, 0, TimeSpan.Zero);

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void RecoveryHoursAreCoveredByTheEndpointSignature()
    {
        var trust = new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret");
        var work = new EndpointWorkRequest
        {
            OperationId = EndpointOperationId.Parse("op-policy"), EndpointId = EndpointIdentity.Parse("aegis"),
            OrchestratorId = OrchestratorIdentity.Parse("orchestrator"), OperationKind = EndpointOperationKind.EnumerateAndHash,
            Side = EndpointSide.Right, FolderPairId = "pair", RootPath = _dir.Root, RequestedAt = Now
        };
        var original = trust.Sign(work);
        foreach (var limits in new[] { new WaitLimits(FileLockMinutes: 0), new(TransferRecordMinutes: 0),
                     new(JobRecordMinutes: 0), new(PreparationPickupMinutes: 0), new(StalledEndpointMinutes: 0) })
        {
            Assert.False(trust.Validate(original with { Waits = limits }).IsAuthorized);
            var custom = trust.Sign(work with { Waits = limits });
            Assert.True(trust.Validate(custom).IsAuthorized);
            Assert.False(trust.Validate(custom with { Waits = WaitLimits.Defaults }).IsAuthorized);
        }
        foreach (var hours in new[] { 0, 24, 36 })
        {
            var signed = trust.Sign(work with { RecoveryHours = hours });
            Assert.True(trust.Validate(signed).IsAuthorized);
            Assert.False(trust.Validate(signed with { RecoveryHours = hours == 24 ? 0 : 24 }).IsAuthorized);
        }
    }

    [Fact]
    public async Task ControlSignatureProtectsEachPauseAcrossMissedRevisions()
    {
        var ct = TestContext.Current.CancellationToken;
        var operation = EndpointOperationId.Parse("op-offline");
        var endpoint = EndpointIdentity.Parse("firebird");
        var trust = new HmacEndpointWorkTrustService("orchestrator", "firebird", "k1", "shared-secret");
        var resume = new JobControlIntent("run-1", 4, JobControlMode.Resume, Now.AddHours(27), false)
        {
            Pauses = [new(Now, Now.AddHours(1)), new(Now.AddHours(26), Now.AddHours(27))]
        };
        Assert.True(await BuildClient().DeliverOperatorControlAsync(resume, operation, endpoint, ct));
        var signed = await _store.ReadRequestAsync(EndpointJobLayout.ControlRequestPath(FirebirdRoot, operation.Value), ct);
        Assert.Equal(resume.Pauses, signed.Pauses);
        Assert.True(trust.Validate(signed).IsAuthorized);
        Assert.False(trust.Validate(signed with { Pauses = [new(Now, Now.AddHours(27))] }).IsAuthorized);
        Assert.False(trust.Validate(signed with { Pauses = null }).IsAuthorized);
        Assert.Throws<ArgumentException>(() => (signed with
        {
            Pauses = [new(Now, Now.AddHours(27)), resume.Pauses[1]]
        }).Validate());
    }

    [Fact]
    public async Task ExecutionProbeRejectsContradictoryOrMisfiledEvidence()
    {
        var ct = TestContext.Current.CancellationToken;
        var endpoint = EndpointIdentity.Parse("firebird");
        var worker = new FileEndpointRunPreparationWorker(
            EndpointJobRootMap.FromDictionary(new Dictionary<string, string> { ["firebird"] = FirebirdRoot }),
            _store, new HmacEndpointWorkTrustService("orchestrator", "firebird", "k1", "shared-secret"),
            new FakeClock(Now), OrchestratorIdentity.Parse("orchestrator"));
        foreach (var id in new[] { "conflict", "misfiled" })
        {
            var operation = EndpointOperationId.Parse(id);
            var rootId = PreparationRootOperation.For(operation, 0);
            var request = new EndpointRunPreparationRequest(operation, endpoint, EndpointSide.Left,
                [new("pair", _dir.Root, Path.Combine(_dir.Root, "manifest.jsonl"), true,
                    IncludeDirectories: true, TrackSyncRoot: true, ObserveRootOnly: true)], Hash: false)
                { ExecutionRunId = "run-1" };
            var success = new EndpointWorkResult
            {
                OperationId = rootId, EndpointId = endpoint, Status = EndpointOperationStatus.Succeeded,
                CompletedAt = Now, FileCount = 0, ErrorCount = 0, TotalBytes = 0,
                ManifestPath = EndpointJobLayout.CompletedEndpointWorkManifestPath(FirebirdRoot, rootId.Value)
            };
            if (id == "conflict")
                await _store.WriteResultAsync(success, EndpointJobLayout.CompletedEndpointWorkResultPath(FirebirdRoot, rootId.Value), ct);
            await _store.WriteResultAsync(id == "conflict"
                ? success with { Status = EndpointOperationStatus.Failed, FailureKind = EndpointFailureKind.EndpointReturnedError }
                : success, EndpointJobLayout.FailedEndpointWorkFailurePath(FirebirdRoot, rootId.Value), ct);
            await Assert.ThrowsAsync<EndpointWorkStillRunningException>(() => worker.PrepareAsync(request, cancellationToken: ct));
        }
    }

    [Fact]
    public async Task TryResumeMirrorObservation_RequiresPublicationAndMatchingSignedWork()
    {
        var ct = TestContext.Current.CancellationToken;
        var job = Path.Combine(_dir.Root, "job");
        var operation = EndpointMirrorOperations.DestinationFor("mirror-run");
        var item = new EndpointWorkItem
        {
            ActionId = "act-0001", RelativePath = "extra", MirrorAction = SyncActionType.RemoveEmptyDirectory,
            SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right
        };
        var request = new EndpointMirrorBatchRequest(operation, "mirror-run", EndpointSide.Right,
            EndpointSide.Left, Path.Combine(_dir.Root, "destination"), [item]);
        var client = BuildClient();
        Assert.False(await client.TryResumeMirrorObservationAsync(job, request, ct));
        Assert.False(Directory.Exists(job));

        await client.DeliverMirrorBatchAsync(job, request, ct);
        var recovered = BuildClient();
        await Assert.ThrowsAsync<InvalidDataException>(() => recovered.TryResumeMirrorObservationAsync(
            job, request with { Items = [item with { RelativePath = "another" }] }, ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => recovered.TryResumeMirrorObservationAsync(
            job, request with { RootPath = _dir.Root }, ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => recovered.TryResumeMirrorObservationAsync(
            Path.Combine(_dir.Root, "unrelated-job"), request, ct));
        Assert.Null(await recovered.GetExecutionStatusAsync(operation, ct));

        // A crash between sealing and publication leaves only the local signed request.
        var incoming = Path.Combine(EndpointJobLayout.Incoming(AegisRoot), EndpointJobLayout.EndpointWorkRequestFileName(operation.Value));
        File.Move(incoming, Path.Combine(_dir.Root, "withheld-request"));
        Assert.False(await recovered.TryResumeMirrorObservationAsync(job, request, ct));
        Assert.False(File.Exists(incoming));
    }

    [Theory]
    [InlineData(SyncMode.OneWayLeftToRight, false)]
    [InlineData(SyncMode.OneWayRightToLeft, true)]
    [InlineData(SyncMode.OneWayRightToLeft, false, true)]
    public async Task DeferredMirror_ObservesDispatchedRemovalWithoutRepeatingSourceWork(
        SyncMode direction, bool restart, bool expireDuringCheck = false)
    {
        var ct = TestContext.Current.CancellationToken;
        var fs = new SystemFileSystem();
        var clock = new ClaimClock(Now);
        var checksum = new string('a', 64);
        var action = new SyncAction
        {
            ActionId = "act-0001", Type = SyncActionType.Delete, RelativePath = RelativeFilePath.Parse("extra/nested/a.txt"),
            Reason = direction.SourceSide().MissingReason(), ExpectedDestinationSizeBytes = 1,
            ExpectedDestinationLastModifiedUtc = Now, ExpectedDestinationChecksum = checksum,
            ExpectedDestinationChecksumAlgorithm = "SHA-256"
        };
        var plan = new SyncPlan
        {
            RunIdCandidate = "mirror-run", SyncMode = direction, Actions = [action], GeneratedAt = Now,
            LeftRoot = Directory.CreateDirectory(Path.Combine(_dir.Root, "left")).FullName,
            RightRoot = Directory.CreateDirectory(Path.Combine(_dir.Root, "right")).FullName
        };
        var sourceId = EndpointMirrorOperations.SourceFor(plan.RunIdCandidate);
        var destinationId = EndpointMirrorOperations.DestinationFor(plan.RunIdCandidate);
        var proof = new JobExecutionDispatchProof
        {
            ProofId = "mirror-proof", CreatedAt = Now, DestinationSpaceProofSatisfied = true, PlanSafetyProofSatisfied = true,
            SourceSide = plan.SourceSide, EndpointOperationIds = [sourceId.Value, destinationId.Value],
            PathReservation = new(fs.ResolveStorageLocation(plan.SourceRoot).CanonicalPath,
                fs.ResolveStorageLocation(plan.DestinationRoot).CanonicalPath)
        };
        var jobs = new FileSystemJobStore(Path.Combine(_dir.Root, "jobs"), clock);
        var job = await jobs.CreateJobAsync(plan, dispatchProof: proof, cancellationToken: ct,
            recovery: expireDuringCheck ? new JobRecoveryContext(24, Now.AddHours(-23)) : null);
        var item = new EndpointWorkItem
        {
            ActionId = action.ActionId, RelativePath = action.RelativePath.Value, MirrorAction = action.Type,
            SourceSide = plan.SourceSide, DestinationSide = plan.DestinationSide, ExpectedDestinationSizeBytes = 1,
            ExpectedDestinationLastModifiedUtc = Now, ExpectedChecksum = checksum, ExpectedChecksumAlgorithm = "SHA-256"
        };
        var client = BuildClient();
        var request = new EndpointMirrorBatchRequest(destinationId, job.RunId, plan.DestinationSide,
            plan.SourceSide, plan.DestinationRoot, [item]);
        var receiving = plan.DestinationSide == EndpointSide.Left ? FirebirdRoot : AegisRoot;
        var sending = plan.SourceSide == EndpointSide.Left ? FirebirdRoot : AegisRoot;
        if (expireDuringCheck)
        {
            var live = new EndpointCoordinatedStagedExecutor(BuildClient(clock: clock), clock,
                new() { PollInterval = TimeSpan.FromMilliseconds(10), PerActionTimeout = TimeSpan.FromSeconds(2),
                    StagingRoots = new(Path.Combine(_dir.Root, "safe-stage")) }, fileSystem: fs);
            var running = live.ExecuteAsync(job, receiving, new EndpointExecutionDispatchPreconditions(true, true), ct);
            var sourcePath = Path.Combine(EndpointJobLayout.Incoming(sending),
                EndpointJobLayout.EndpointWorkRequestFileName(sourceId.Value));
            while (!File.Exists(sourcePath) && !running.IsCompleted)
                await Task.Delay(10, ct);
            if (running.IsCompleted)
                await running;
            Assert.True(File.Exists(sourcePath));
            clock.UtcNow = Now.AddHours(1);
            await _store.WriteResultAsync(new EndpointWorkResult
            {
                OperationId = sourceId, EndpointId = ManagedEndpointRoles.ForSide(plan.SourceSide),
                Status = EndpointOperationStatus.Succeeded, CompletedAt = clock.UtcNow,
                Items = [new EndpointWorkResultItem
                {
                    ActionId = action.ActionId, RelativePath = item.RelativePath, Status = EndpointOperationStatus.Succeeded
                }]
            }, EndpointJobLayout.CompletedEndpointWorkResultPath(sending, sourceId.Value), ct);
            await Assert.ThrowsAsync<EndpointWorkStillRunningException>(() => running);
            Assert.False(File.Exists(Path.Combine(EndpointJobLayout.Incoming(receiving),
                EndpointJobLayout.EndpointWorkRequestFileName(destinationId.Value))));
            return;
        }
        // The current staging configuration is unsafe for a new dispatch. It must not
        // prevent read-only observation of work published under the original configuration.
        var executor = new EndpointCoordinatedStagedExecutor(restart ? BuildClient() : client, clock,
            new() { DeferBatchObservation = true, StagingRoots = new(plan.DestinationRoot) }, fileSystem: fs);
        Task Observe() => executor.ExecuteAsync(job, receiving, new EndpointExecutionDispatchPreconditions(true, true), ct);
        var blocked = await Assert.ThrowsAsync<InvalidOperationException>(Observe);
        Assert.Contains("outside the destination tree", blocked.Message);
        Assert.False(Directory.Exists(EndpointJobLayout.Incoming(sending)));

        await client.DeliverMirrorBatchAsync(job.JobFolder, request, ct);
        var file = EndpointJobLayout.EndpointWorkRequestFileName(destinationId.Value);
        Directory.CreateDirectory(EndpointJobLayout.Working(receiving));
        File.Move(Path.Combine(EndpointJobLayout.Incoming(receiving), file), Path.Combine(EndpointJobLayout.Working(receiving), file));

        // The receiver owns the removal. The absent target alone cannot prove success.
        await Assert.ThrowsAsync<EndpointWorkStillRunningException>(Observe);
        Assert.False(Directory.Exists(EndpointJobLayout.Incoming(sending)));
        Assert.False(File.Exists(Path.Combine(EndpointJobLayout.Incoming(receiving), file)));
        Assert.Empty(await job.EventLog.ReadAllAsync(ct).ToListAsync(ct));

        var holding = Path.Combine(_dir.Root, "stage", "mirror-removals", "a.txt");
        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = destinationId, EndpointId = ManagedEndpointRoles.ForSide(plan.DestinationSide),
            Status = EndpointOperationStatus.Succeeded, CompletedAt = Now,
            Items = [new EndpointWorkResultItem
            {
                ActionId = action.ActionId, RelativePath = item.RelativePath, Status = EndpointOperationStatus.Succeeded,
                ActualChecksum = checksum, StagedPayloadPath = holding, Message = "Moved to the Recycle Bin.",
                DestinationPath = Path.Combine(plan.DestinationRoot, "extra", "nested", "a.txt")
            }]
        }, EndpointJobLayout.CompletedEndpointWorkResultPath(receiving, destinationId.Value), ct);
        await Observe();
        var settled = Assert.Single(await job.EventLog.ReadAllAsync(ct).ToListAsync(ct));
        Assert.Equal(ActionState.Finalized, settled.ToState);
        Assert.Equal(checksum, settled.Details!["actualHash"]);
        Assert.Equal(holding, settled.Details["mirrorHoldingPath"]);
        Assert.False(Directory.Exists(EndpointJobLayout.Incoming(sending)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MirrorSourceLossAfterRootWaitFailsTheActionWithoutDispatchingRemoval(bool replacedByFile)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = limit.Token;
        var clock = new ClaimClock(Now);
        var fs = new SystemFileSystem();
        var hash = new StreamingSha256HashCalculator();
        var trust = new HmacEndpointWorkTrustService("orchestrator", "firebird", "k1", "shared-secret");
        var endpoint = new EndpointWorkService(fs, hash,
            new ScanService(new FileSystemReader(), hash, new JsonlManifestWriter(), clock), _store, trust, clock);
        var plan = new SyncPlan
        {
            RunIdCandidate = "mirror-wait", SyncMode = SyncMode.OneWayLeftToRight, GeneratedAt = Now,
            LeftRoot = Directory.CreateDirectory(Path.Combine(_dir.Root, "photos")).FullName,
            RightRoot = Directory.CreateDirectory(Path.Combine(_dir.Root, "backup")).FullName,
            Actions = [new SyncAction
            {
                ActionId = "act-0001", Type = SyncActionType.Delete, RelativePath = RelativeFilePath.Parse("extra.txt"),
                Reason = EndpointSide.Left.MissingReason(), ExpectedDestinationSizeBytes = 1,
                ExpectedDestinationLastModifiedUtc = Now, ExpectedDestinationChecksum = DigestA,
                ExpectedDestinationChecksumAlgorithm = "SHA-256"
            }]
        };
        var retained = Path.Combine(plan.DestinationRoot, "extra.txt");
        await File.WriteAllTextAsync(retained, "x", ct);
        var source = EndpointMirrorOperations.SourceFor(plan.RunIdCandidate);
        var receiver = EndpointMirrorOperations.DestinationFor(plan.RunIdCandidate);
        var proof = new JobExecutionDispatchProof
        {
            ProofId = "mirror-proof", CreatedAt = Now, DestinationSpaceProofSatisfied = true, PlanSafetyProofSatisfied = true,
            SourceSide = plan.SourceSide, EndpointOperationIds = [source.Value, receiver.Value],
            PathReservation = new(fs.ResolveStorageLocation(plan.SourceRoot).CanonicalPath,
                fs.ResolveStorageLocation(plan.DestinationRoot).CanonicalPath)
        };
        var jobs = new FileSystemJobStore(Path.Combine(_dir.Root, "jobs"), clock);
        var job = await jobs.CreateJobAsync(plan, dispatchProof: proof, cancellationToken: ct);
        var reader = new OrchestratorJobReconciliationService(_store, clock);
        var client = BuildClient(clock: clock);
        var executor = new EndpointCoordinatedStagedExecutor(client, clock,
            new() { PollInterval = TimeSpan.FromMilliseconds(10), PerActionTimeout = TimeSpan.FromSeconds(10),
                StagingRoots = new(Path.Combine(_dir.Root, "stage")) }, fileSystem: fs);
        var running = executor.ExecuteAsync(job, AegisRoot, new EndpointExecutionDispatchPreconditions(true, true), ct);
        var incoming = Path.Combine(EndpointJobLayout.Incoming(FirebirdRoot), EndpointJobLayout.EndpointWorkRequestFileName(source.Value));
        while (!File.Exists(incoming) && !running.IsCompleted)
            await Task.Delay(10, ct);
        if (running.IsCompleted) await running;
        Assert.True(File.Exists(incoming));
        var locked = new MirrorRootPolicy(plan.SourceRoot, offline: false);
        Assert.Equal(EndpointOperationStatus.Running, (await endpoint.ProcessOneAsync(FirebirdRoot, ManagedEndpointRoles.Left, locked, ct))?.Status);
        var visible = await client.GetExecutionStatusAsync(source, ct);
        Assert.NotNull(visible);
        Assert.Null(visible.CurrentRelativePath);
        Assert.NotEqual(EndpointExecutionStatus.ObservationUnavailable, visible.Status);
        await reader.ObserveOtherWaitsAsync(job.Metadata, [FirebirdRoot, AegisRoot], ct);
        Assert.Contains(plan.SourceRoot, reader.FileWaits.For(job.Metadata));
        clock.UtcNow = Now.AddSeconds(6);
        Assert.Equal(EndpointOperationStatus.Running, (await endpoint.ProcessOneAsync(FirebirdRoot, ManagedEndpointRoles.Left,
            new MirrorRootPolicy(plan.SourceRoot, offline: true), ct))?.Status);
        Directory.Delete(plan.SourceRoot);
        if (replacedByFile) await File.WriteAllTextAsync(plan.SourceRoot, "replacement", ct);
        clock.UtcNow = Now.AddSeconds(12);
        Assert.Equal(EndpointOperationStatus.Rejected, (await endpoint.ProcessOneAsync(FirebirdRoot, ManagedEndpointRoles.Left,
            UnrestrictedEndpointPathPolicy.Instance, ct))?.Status);
        await running;
        await reader.ObserveOtherWaitsAsync(job.Metadata, [FirebirdRoot, AegisRoot], ct);
        Assert.Null(reader.FileWaits.For(job.Metadata));
        Assert.Equal(ActionState.Failed, Assert.Single(await job.EventLog.ReadAllAsync(ct).ToListAsync(ct)).ToState);
        Assert.False(File.Exists(Path.Combine(EndpointJobLayout.Incoming(AegisRoot),
            EndpointJobLayout.EndpointWorkRequestFileName(receiver.Value))));
        Assert.Equal("x", await File.ReadAllTextAsync(retained, ct));
    }

    private sealed class MirrorRootPolicy(string root, bool offline) : IPathAllowlist
    {
        public IReadOnlyList<string> AllowedRoots => [root];
        public bool RestrictedModeEnabled => true;
        public bool IsAllowed(string absolutePath)
        {
            if (offline) throw new FileStorageUnavailableException(new IOException("Offline."));
            throw new FileBusyException(absolutePath, new IOException("Sharing violation."));
        }
    }

    [Theory]
    [InlineData(FileShare.None)]
    [InlineData(FileShare.Delete)]
    public async Task LockedRequestDefersWithoutBlockingTheNextRequest(FileShare sharing)
    {
        if (!OperatingSystem.IsWindows())
            return;
        var ct = TestContext.Current.CancellationToken;
        var fs = new SystemFileSystem();
        var clock = new ClaimClock(Now);
        var hash = new StreamingSha256HashCalculator();
        var trust = new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret");
        var endpoint = EndpointIdentity.Parse("aegis");
        var service = new EndpointWorkService(fs, hash,
            new ScanService(new FileSystemReader(), hash, new JsonlManifestWriter(), clock), _store, trust, clock);
        var policy = new PathAllowlist([_dir.Root]);
        var data = Directory.CreateDirectory(Path.Combine(_dir.Root, "data")).FullName;
        foreach (var id in new[] { "op-a", "op-b" })
        {
            var request = new EndpointWorkRequest
            {
                OperationId = EndpointOperationId.Parse(id), EndpointId = endpoint,
                OrchestratorId = OrchestratorIdentity.Parse("orchestrator"),
                OperationKind = EndpointOperationKind.EnumerateAndHash, Side = EndpointSide.Right,
                FolderPairId = "pair", RootPath = data, RequestedAt = Now
            };
            await _store.WriteRequestAsync(trust.Sign(request),
                Path.Combine(AegisRoot, "incoming", EndpointJobLayout.EndpointWorkRequestFileName(id)), ct);
        }

        var first = fs.EnumerateFiles(Path.Combine(AegisRoot, "incoming"), "*.endpoint-work.json").First();
        using (File.Open(first, FileMode.Open, FileAccess.Read, sharing))
        {
            Assert.Null(await service.ProcessOneAsync(AegisRoot, endpoint, policy, ct));
            Assert.Equal(EndpointOperationStatus.Succeeded, (await service.ProcessOneAsync(AegisRoot, endpoint, policy, ct))?.Status);
        }
        clock.UtcNow = Now.AddSeconds(2);
        Assert.Equal(EndpointOperationStatus.Succeeded, (await service.ProcessOneAsync(AegisRoot, endpoint, policy, ct))?.Status);
        Assert.Null(await service.ProcessOneAsync(AegisRoot, endpoint, policy, ct));
    }

    // Advances the claim retry deadline independently of machine speed.
    private sealed class ClaimClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    [Fact]
    public async Task SubmitSourcePushAsync_WritesSignedRequestIntoSourceEndpointIncomingRoot()
    {
        var client = BuildClient();
        var request = SourceRequest();

        var submission = await client.SubmitSourcePushAsync(request);

        Assert.Equal(request.OperationId, submission.OperationId);
        Assert.Equal(request.SourceEndpointId, submission.EndpointId);
        Assert.Equal(EndpointOperationStatus.Queued, submission.Status);
        var written = await _store.ReadRequestAsync(
            Path.Combine(FirebirdRoot, "incoming", EndpointJobLayout.EndpointWorkRequestFileName("op-source")));
        Assert.Equal(EndpointOperationKind.SourceTransfer, written.OperationKind);
        Assert.Equal(request.SourcePath, written.SourcePath);
        Assert.Equal(request.FinalDestinationPath, written.DestinationPath);
        Assert.Equal(request.DestinationStagedPayloadPath, written.StagedPayloadPath);
        Assert.True(new HmacEndpointWorkTrustService("orchestrator", "firebird", "k1", "shared-secret")
            .Validate(written)
            .IsAuthorized);
    }

    [Fact]
    public async Task SubmitDestinationVerifyFinalizeAsync_WritesSignedRequestIntoDestinationEndpointIncomingRoot()
    {
        var client = BuildClient();
        var request = DestinationRequest();

        await client.SubmitDestinationVerifyFinalizeAsync(request);

        var written = await _store.ReadRequestAsync(
            Path.Combine(AegisRoot, "incoming", EndpointJobLayout.EndpointWorkRequestFileName("op-destination")));
        Assert.Equal(EndpointOperationKind.DestinationVerifyFinalize, written.OperationKind);
        Assert.Equal(request.FinalDestinationPath, written.DestinationPath);
        Assert.Equal(request.StagedPayloadPath, written.StagedPayloadPath);
        Assert.Equal(request.ExpectedChecksum, written.ExpectedChecksum);
        Assert.True(new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret")
            .Validate(written)
            .IsAuthorized);
    }

    [Fact]
    public async Task SubmitSourceTransferBatchAsync_WritesSignedBatchRequestIntoSourceEndpointIncomingRoot()
    {
        var client = BuildClient();
        var request = SourceBatchRequest();

        await client.SubmitSourceTransferBatchAsync(request);

        var written = await _store.ReadRequestAsync(
            Path.Combine(FirebirdRoot, "incoming", EndpointJobLayout.EndpointWorkRequestFileName("op-source-batch")));
        Assert.Equal(EndpointOperationKind.SourceTransferBatch, written.OperationKind);
        Assert.Equal("firebird", written.EndpointId.Value);
        Assert.NotNull(written.Items);
        Assert.Equal(["act-0001", "act-0002"], written.Items.Select(item => item.ActionId).ToArray());
        Assert.True(new HmacEndpointWorkTrustService("orchestrator", "firebird", "k1", "shared-secret")
            .Validate(written)
            .IsAuthorized);
    }

    [Fact]
    public async Task SubmitSourceTransferBatchAsync_DoesNotRepublishPreviouslyRegisteredOperation()
    {
        var client = BuildClient();
        var request = SourceBatchRequest();
        await client.SubmitSourceTransferBatchAsync(request);
        var path = Path.Combine(FirebirdRoot, "incoming", EndpointJobLayout.EndpointWorkRequestFileName(request.OperationId.Value));
        File.Move(path, path + ".unavailable");

        await client.SubmitSourceTransferBatchAsync(request);

        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task FailedSourceAfterRestartCannotWaitForAnUnpublishedSibling()
    {
        var run = Path.Combine(_dir.Root, "local-run");
        var source = SourceBatchRequest() with { OperationId = EndpointCopyBatchOperations.SourceFor("run-1") };
        var destination = DestinationBatchRequest() with { OperationId = EndpointCopyBatchOperations.DestinationFor("run-1") };
        Directory.CreateDirectory(AegisRoot);
        var blocked = EndpointJobLayout.Incoming(AegisRoot);
        await File.WriteAllTextAsync(blocked, "temporarily unavailable");
        await Assert.ThrowsAsync<EndpointWorkStillRunningException>(() =>
            BuildClient().DeliverCopyBatchAsync(run, source, destination, CancellationToken.None));
        File.Delete(blocked);
        var result = new EndpointWorkResult
        {
            OperationId = source.OperationId, EndpointId = EndpointIdentity.Parse("firebird"),
            Status = EndpointOperationStatus.Failed, CompletedAt = Now
        };
        await _store.WriteResultAsync(result, EndpointJobLayout.FailedEndpointWorkFailurePath(FirebirdRoot, source.OperationId.Value));
        var restarted = BuildClient();
        var sourceRoute = new JobEndpointOperation(source.OperationId.Value, "firebird");
        Assert.Equal(EndpointDispatchState.Unknown, await restarted.InspectAsync(run, sourceRoute, CancellationToken.None));
        var name = EndpointJobLayout.EndpointWorkRequestFileName(source.OperationId.Value);
        File.Move(Path.Combine(EndpointJobLayout.Incoming(FirebirdRoot), name),
            Path.Combine(FirebirdRoot, EndpointJobLayout.FailedDir, name));
        Assert.Equal(EndpointDispatchState.Stopped, await restarted.InspectAsync(run,
            new JobEndpointOperation(source.OperationId.Value, "firebird"), CancellationToken.None));
        var route = new JobEndpointOperation(destination.OperationId.Value, "aegis");
        Assert.Equal(EndpointDispatchState.NotPublished, await restarted.InspectAsync(run, route, CancellationToken.None));

        var legacy = Path.Combine(run, "endpoint-dispatch",
            EndpointJobLayout.EndpointWorkRequestFileName(destination.OperationId.Value));
        File.Move(legacy + ".prepared", legacy);
        Assert.Equal(EndpointDispatchState.Unknown, await restarted.InspectAsync(run, route, CancellationToken.None));
    }

    [Fact]
    public async Task InvalidDispatchEntryIsNotEvidenceThatPublicationNeverStarted()
    {
        var run = Path.Combine(_dir.Root, "local-run");
        var id = EndpointCopyBatchOperations.DestinationFor("run-1");
        Directory.CreateDirectory(AegisRoot);
        Directory.CreateDirectory(Path.Combine(run, "endpoint-dispatch", EndpointJobLayout.EndpointWorkRequestFileName(id.Value)));
        await Assert.ThrowsAsync<InvalidDataException>(() => BuildClient().InspectAsync(run,
            new JobEndpointOperation(id.Value, "aegis"), CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyBatchDelivery_RestartWithOneUnavailableSpoolKeepsTheOriginalSignatures(bool blockSource)
    {
        var runFolder = Path.Combine(_dir.Root, "local-run");
        var source = SourceBatchRequest() with { OperationId = EndpointCopyBatchOperations.SourceFor("run-1") };
        var destination = DestinationBatchRequest() with { OperationId = EndpointCopyBatchOperations.DestinationFor("run-1") };
        var sourceName = EndpointJobLayout.EndpointWorkRequestFileName(source.OperationId.Value);
        var destinationName = EndpointJobLayout.EndpointWorkRequestFileName(destination.OperationId.Value);
        var blockedRoot = blockSource ? FirebirdRoot : AegisRoot;
        Directory.CreateDirectory(blockedRoot);
        var blockedIncoming = EndpointJobLayout.Incoming(blockedRoot);
        await File.WriteAllTextAsync(blockedIncoming, "temporarily unavailable");

        await Assert.ThrowsAsync<EndpointWorkStillRunningException>(() =>
            BuildClient().DeliverCopyBatchAsync(runFolder, source, destination, CancellationToken.None));
        var savedSource = await _store.ReadRequestAsync(Path.Combine(runFolder, "endpoint-dispatch",
            blockSource ? sourceName + ".prepared" : sourceName));
        var savedDestination = await _store.ReadRequestAsync(Path.Combine(runFolder, "endpoint-dispatch", destinationName + ".prepared"));

        var sourceIncoming = Path.Combine(EndpointJobLayout.Incoming(FirebirdRoot), sourceName);
        var sourceWorking = Path.Combine(EndpointJobLayout.Working(FirebirdRoot), sourceName);
        if (!blockSource)
        {
            Directory.CreateDirectory(EndpointJobLayout.Working(FirebirdRoot));
            File.Move(sourceIncoming, sourceWorking);
        }

        File.Delete(blockedIncoming);
        var restarted = BuildClient(now: Now.AddDays(21));
        Assert.True(restarted.NeedsCopyBatchDelivery(source.RunId));
        source = source with { SourceRoot = Path.Combine(_dir.Root, "source") };
        destination = destination with { DestinationRoot = Path.Combine(_dir.Root, "destination") };
        await restarted.DeliverCopyBatchAsync(runFolder, source, destination, CancellationToken.None);
        await restarted.DeliverCopyBatchAsync(runFolder, source with { Items = [source.Items[1]] },
            destination with { Items = [destination.Items[1]] }, CancellationToken.None);

        Assert.False(restarted.NeedsCopyBatchDelivery(source.RunId));
        if (!blockSource)
            Assert.False(File.Exists(sourceIncoming));
        var deliveredSource = await _store.ReadRequestAsync(blockSource ? sourceIncoming : sourceWorking);
        var deliveredDestination = await _store.ReadRequestAsync(Path.Combine(EndpointJobLayout.Incoming(AegisRoot), destinationName));
        Assert.Equal(savedSource.Authorization, deliveredSource.Authorization);
        Assert.Equal(savedDestination.Authorization, deliveredDestination.Authorization);
        Assert.Equal(Now, deliveredDestination.RequestedAt);
        Assert.Null(deliveredSource.RootPath);
        Assert.Null(deliveredDestination.RootPath);
    }

    [Fact]
    public async Task SubmitSourcePushAsync_MissingEndpointRootFailsBeforeWriting()
    {
        var map = EndpointJobRootMap.FromDictionary(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["aegis"] = AegisRoot
            });
        var client = BuildClient(map);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => client.SubmitSourcePushAsync(SourceRequest()));

        Assert.False(Directory.Exists(Path.Combine(FirebirdRoot, "incoming")));
    }

    [Fact]
    public async Task GetExecutionStatusAsync_CompletedResultMapsToSucceededSnapshot()
    {
        var client = BuildClient();
        await client.SubmitSourcePushAsync(SourceRequest());
        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse("op-source"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            Status = EndpointOperationStatus.Succeeded,
            CompletedAt = Now,
            ExpectedChecksum = DigestA,
            ActualChecksum = DigestA,
            FinalSizeBytes = 123
        }, EndpointJobLayout.CompletedEndpointWorkResultPath(FirebirdRoot, "op-source"));

        var status = await client.GetExecutionStatusAsync(EndpointOperationId.Parse("op-source"));

        Assert.NotNull(status);
        Assert.Equal(EndpointExecutionStatus.Succeeded, status.Status);
        Assert.Equal("run-1", status.RunId);
        Assert.Equal("act-0001", status.ActionId);
        Assert.Equal(DigestA, status.ActualChecksum);
        Assert.Equal(123, status.FinalSizeBytes);
    }

    [Fact]
    public async Task GetExecutionStatusAsync_RetriesAfterResultIsTemporarilyUnreadable()
    {
        var client = BuildClient();
        var request = SourceRequest();
        await client.SubmitSourcePushAsync(request);
        var path = EndpointJobLayout.CompletedEndpointWorkResultPath(FirebirdRoot, request.OperationId.Value);
        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = request.OperationId,
            EndpointId = request.SourceEndpointId,
            Status = EndpointOperationStatus.Succeeded,
            CompletedAt = Now
        }, path);

        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Null(await client.GetExecutionStatusAsync(request.OperationId));

        var status = await client.GetExecutionStatusAsync(request.OperationId);
        Assert.NotNull(status);
        Assert.Equal(EndpointExecutionStatus.Succeeded, status.Status);
    }

    [Fact]
    public async Task GetExecutionStatusAsync_SourcePushWithoutPlanChecksumKeepsEffectiveHashAlgorithm()
    {
        var client = BuildClient();
        await client.SubmitSourcePushAsync(SourceRequestWithoutPlanChecksum());
        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse("op-source"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            Status = EndpointOperationStatus.Succeeded,
            CompletedAt = Now,
            ActualChecksum = "actual-hash",
            FinalSizeBytes = 123
        }, EndpointJobLayout.CompletedEndpointWorkResultPath(FirebirdRoot, "op-source"));

        var status = await client.GetExecutionStatusAsync(EndpointOperationId.Parse("op-source"));

        Assert.NotNull(status);
        Assert.Equal("actual-hash", status.ActualChecksum);
        Assert.Equal("SHA-256", status.ChecksumAlgorithm);
    }

    [Fact]
    public async Task MalformedProgressCannotEndAnActiveOperation()
    {
        var client = BuildClient();
        await client.SubmitSourcePushAsync(SourceRequest());
        var path = Path.Combine(EndpointJobLayout.Working(FirebirdRoot),
            EndpointJobLayout.EndpointWorkProgressFileName("op-source"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{}");
        var status = await client.GetExecutionStatusAsync(EndpointOperationId.Parse("op-source"));
        Assert.NotNull(status);
        Assert.False(EndpointExecutionStatusRules.IsTerminal(status.Status));
        Assert.Equal(EndpointFailureKind.InvalidOrUntrustedResponse, status.Failure?.Kind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InconsistentTerminalResultsCannotReleaseAnObservedWriter(bool both)
    {
        var client = BuildClient();
        await client.SubmitSourcePushAsync(SourceRequest());
        var result = new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse("op-source"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            Status = EndpointOperationStatus.Succeeded,
            CompletedAt = Now
        };
        if (both)
            await _store.WriteResultAsync(result, EndpointJobLayout.CompletedEndpointWorkResultPath(FirebirdRoot, "op-source"));
        await _store.WriteResultAsync(both ? result with { Status = EndpointOperationStatus.Failed } : result,
            EndpointJobLayout.FailedEndpointWorkFailurePath(FirebirdRoot, "op-source"));
        var status = await client.GetExecutionStatusAsync(result.OperationId);
        Assert.Equal(EndpointExecutionStatus.ObservationUnavailable, status?.Status);
        Assert.Equal(EndpointFailureKind.InvalidOrUntrustedResponse, status?.Failure?.Kind);
        var cancel = new JobControlIntent("run-1", 1, JobControlMode.Cancel, Now, false);
        Assert.False(await client.DeliverOperatorControlAsync(cancel, result.OperationId, result.EndpointId, CancellationToken.None));
    }

    [Fact]
    public async Task CancellationWaitsForTerminalRequestMove()
    {
        var client = BuildClient();
        var run = Path.Combine(_dir.Root, "local-run");
        var source = SourceBatchRequest() with { OperationId = EndpointCopyBatchOperations.SourceFor("run-1") };
        var destination = DestinationBatchRequest() with { OperationId = EndpointCopyBatchOperations.DestinationFor("run-1") };
        var ct = TestContext.Current.CancellationToken;
        await client.DeliverCopyBatchAsync(run, source, destination, ct);
        var name = EndpointJobLayout.EndpointWorkRequestFileName(source.OperationId.Value);
        var working = Path.Combine(EndpointJobLayout.Working(FirebirdRoot), name);
        Directory.CreateDirectory(EndpointJobLayout.Working(FirebirdRoot));
        File.Move(Path.Combine(EndpointJobLayout.Incoming(FirebirdRoot), name), working);
        var result = new EndpointWorkResult
        {
            OperationId = source.OperationId, EndpointId = ManagedEndpointRoles.Left,
            Status = EndpointOperationStatus.Succeeded, CompletedAt = Now
        };
        await _store.WriteResultAsync(result, EndpointJobLayout.CompletedEndpointWorkResultPath(FirebirdRoot, source.OperationId.Value));
        var cancel = new JobControlIntent("run-1", 1, JobControlMode.Cancel, Now, false);
        var route = new JobEndpointOperation(source.OperationId.Value, "firebird");
        Assert.False(await client.DeliverOperatorControlAsync(cancel, result.OperationId, result.EndpointId, ct));
        Assert.Equal(EndpointDispatchState.Unknown, await client.InspectAsync(run, route, ct));
        File.Move(working, Path.Combine(FirebirdRoot, EndpointJobLayout.CompletedDir, name));
        Assert.True(await client.DeliverOperatorControlAsync(cancel, result.OperationId, result.EndpointId, ct));
        Assert.Equal(EndpointDispatchState.Stopped, await client.InspectAsync(run, route, ct));
    }

    [Fact]
    public async Task GetExecutionStatusAsync_RejectsResultForDifferentOperation()
    {
        var client = BuildClient();
        await client.SubmitSourcePushAsync(SourceRequest());
        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse("other-operation"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            Status = EndpointOperationStatus.Succeeded,
            CompletedAt = Now,
            ExpectedChecksum = DigestA,
            ActualChecksum = DigestA,
            FinalSizeBytes = 123
        }, EndpointJobLayout.CompletedEndpointWorkResultPath(FirebirdRoot, "op-source"));

        var status = await client.GetExecutionStatusAsync(EndpointOperationId.Parse("op-source"));

        Assert.NotNull(status);
        Assert.False(EndpointExecutionStatusRules.IsTerminal(status.Status));
        Assert.Equal(EndpointFailureKind.InvalidOrUntrustedResponse, status.Failure?.Kind);
        Assert.Contains("other-operation", status.Failure?.Message);
    }

    [Fact]
    public async Task GetExecutionStatusAsync_RejectsResultForDifferentEndpoint()
    {
        var client = BuildClient();
        await client.SubmitSourcePushAsync(SourceRequest());
        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse("op-source"),
            EndpointId = EndpointIdentity.Parse("aegis"),
            Status = EndpointOperationStatus.Succeeded,
            CompletedAt = Now,
            ExpectedChecksum = DigestA,
            ActualChecksum = DigestA,
            FinalSizeBytes = 123
        }, EndpointJobLayout.CompletedEndpointWorkResultPath(FirebirdRoot, "op-source"));

        var status = await client.GetExecutionStatusAsync(EndpointOperationId.Parse("op-source"));

        Assert.NotNull(status);
        Assert.False(EndpointExecutionStatusRules.IsTerminal(status.Status));
        Assert.Equal(EndpointFailureKind.InvalidOrUntrustedResponse, status.Failure?.Kind);
        Assert.Contains("aegis", status.Failure?.Message);
    }

    [Fact]
    public async Task GetExecutionStatusAsync_RejectsProgressForDifferentEndpoint()
    {
        var client = BuildClient();
        await client.SubmitSourcePushAsync(SourceRequest());
        var progressPath = Path.Combine(
            EndpointJobLayout.Working(FirebirdRoot),
            EndpointJobLayout.EndpointWorkProgressFileName("op-source"));
        Directory.CreateDirectory(Path.GetDirectoryName(progressPath)!);
        await _store.WriteProgressAsync(new EndpointWorkProgress
        {
            OperationId = EndpointOperationId.Parse("op-source"),
            EndpointId = EndpointIdentity.Parse("aegis"),
            Status = EndpointOperationStatus.Running,
            SequenceNumber = 1,
            UpdatedAt = Now
        }, progressPath);

        var status = await client.GetExecutionStatusAsync(EndpointOperationId.Parse("op-source"));

        Assert.NotNull(status);
        Assert.False(EndpointExecutionStatusRules.IsTerminal(status.Status));
        Assert.Equal(EndpointFailureKind.InvalidOrUntrustedResponse, status.Failure?.Kind);
    }

    [Fact]
    public async Task GetExecutionStatusAsync_RunningSourceProgressMapsHashedBytes()
    {
        var client = BuildClient();
        await client.SubmitSourcePushAsync(SourceRequest());
        var progressPath = Path.Combine(
            EndpointJobLayout.Working(FirebirdRoot),
            EndpointJobLayout.EndpointWorkProgressFileName("op-source"));
        Directory.CreateDirectory(Path.GetDirectoryName(progressPath)!);
        await _store.WriteProgressAsync(new EndpointWorkProgress
        {
            OperationId = EndpointOperationId.Parse("op-source"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            Status = EndpointOperationStatus.Running,
            SequenceNumber = 2,
            BytesProcessed = 45,
            TotalBytesExpected = 123,
            Items =
            [
                new EndpointWorkResultItem
                {
                    ActionId = "act-0001",
                    RelativePath = "file.bin",
                    Status = EndpointOperationStatus.Succeeded,
                    StagedPayloadPath = @"E:\.aegissync\incoming\file.bin",
                    DestinationPath = @"H:\Right\file.bin",
                    ExpectedChecksum = "expected",
                    ActualChecksum = "actual",
                    ChecksumAlgorithm = "SHA-256",
                    FinalSizeBytes = 45
                }
            ],
            Message = "Source payload hashed while staging.",
            UpdatedAt = Now
        }, progressPath);

        var status = await client.GetExecutionStatusAsync(EndpointOperationId.Parse("op-source"));

        Assert.NotNull(status);
        Assert.Equal(EndpointExecutionStatus.SourceProving, status.Status);
        Assert.Equal(45, status.BytesProcessed);
        Assert.Equal(123, status.TotalBytesExpected);
        Assert.NotNull(status.Items);
        var item = Assert.Single(status.Items);
        Assert.Equal("act-0001", item.ActionId);
        Assert.Equal(EndpointExecutionStatus.Succeeded, item.Status);
        Assert.Equal("actual", item.ActualChecksum);
    }

    [Fact]
    public async Task GetExecutionStatusAsync_RunningDestinationProgressMapsVerifiedBytes()
    {
        var client = BuildClient();
        await client.SubmitDestinationVerifyFinalizeAsync(DestinationRequest());
        var progressPath = Path.Combine(
            EndpointJobLayout.Working(AegisRoot),
            EndpointJobLayout.EndpointWorkProgressFileName("op-destination"));
        Directory.CreateDirectory(Path.GetDirectoryName(progressPath)!);
        await _store.WriteProgressAsync(new EndpointWorkProgress
        {
            OperationId = EndpointOperationId.Parse("op-destination"),
            EndpointId = EndpointIdentity.Parse("aegis"),
            Status = EndpointOperationStatus.Running,
            SequenceNumber = 2,
            BytesProcessed = 67,
            TotalBytesExpected = 123,
            Message = "Destination payload verified locally.",
            UpdatedAt = Now
        }, progressPath);

        var status = await client.GetExecutionStatusAsync(EndpointOperationId.Parse("op-destination"));

        Assert.NotNull(status);
        Assert.Equal(EndpointExecutionStatus.DestinationVerifying, status.Status);
        Assert.Equal(67, status.BytesProcessed);
        Assert.Equal(123, status.TotalBytesExpected);
    }

    [Fact]
    public async Task SubmitSourcePushAsync_DoesNotOverwriteExistingTerminalResult()
    {
        var client = BuildClient();
        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse("op-source"),
            EndpointId = EndpointIdentity.Parse("firebird"),
            Status = EndpointOperationStatus.Succeeded,
            CompletedAt = Now,
            ExpectedChecksum = DigestA,
            ActualChecksum = DigestA,
            FinalSizeBytes = 123
        }, EndpointJobLayout.CompletedEndpointWorkResultPath(FirebirdRoot, "op-source"));

        await client.SubmitSourcePushAsync(SourceRequest());

        Assert.False(File.Exists(
            Path.Combine(FirebirdRoot, "incoming", EndpointJobLayout.EndpointWorkRequestFileName("op-source"))));
        var status = await client.GetExecutionStatusAsync(EndpointOperationId.Parse("op-source"));
        Assert.NotNull(status);
        Assert.Equal(EndpointExecutionStatus.Succeeded, status.Status);
    }

    [Fact]
    public async Task GetExecutionStatusAsync_FailedChecksumResultMapsToDestinationVerificationFailed()
    {
        var client = BuildClient();
        await client.SubmitDestinationVerifyFinalizeAsync(DestinationRequest());
        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse("op-destination"),
            EndpointId = EndpointIdentity.Parse("aegis"),
            Status = EndpointOperationStatus.Failed,
            CompletedAt = Now,
            FailureKind = EndpointFailureKind.EndpointReturnedError,
            Message = "Endpoint-local hash did not match expected.",
            ExpectedChecksum = DigestA,
            ActualChecksum = DigestB,
            FinalSizeBytes = 123
        }, EndpointJobLayout.FailedEndpointWorkFailurePath(AegisRoot, "op-destination"));

        var status = await client.GetExecutionStatusAsync(EndpointOperationId.Parse("op-destination"));

        Assert.NotNull(status);
        Assert.Equal(EndpointExecutionStatus.DestinationVerificationFailed, status.Status);
        Assert.Equal("firebird", status.SourceEndpointId.Value);
        Assert.Equal(EndpointFailureKind.EndpointReturnedError, status.Failure?.Kind);
        Assert.Equal(DigestB, status.ActualChecksum);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetExecutionStatusAsync_BatchResultMapsPerItemStatuses(bool recoveredClaim)
    {
        var client = BuildClient();
        var request = DestinationBatchRequest();
        await client.SubmitDestinationVerifyFinalizeBatchAsync(request);
        if (recoveredClaim)
            await _store.WriteRecoveredClaimAsync(new EndpointRecoveredClaim(request.OperationId.Value, "aegis", request.RunId),
                Path.Combine(EndpointJobLayout.Working(AegisRoot), "op-destination-batch.endpoint-recovered-claim.json"),
                CancellationToken.None);
        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse("op-destination-batch"),
            EndpointId = EndpointIdentity.Parse("aegis"),
            Status = EndpointOperationStatus.Failed,
            CompletedAt = Now,
            FailureKind = EndpointFailureKind.EndpointReturnedError,
            Message = "1 batch item failed.",
            TotalBytes = 246,
            Items =
            [
                new EndpointWorkResultItem
                {
                    ActionId = "act-0001",
                    RelativePath = "a.bin",
                    Status = EndpointOperationStatus.Succeeded,
                    AttemptCount = 0,
                    StagedPayloadPath = @"H:\.AegisSyncStaging\a.bin",
                    DestinationPath = @"H:\Right\a.bin",
                    ExpectedChecksum = DigestA,
                    ActualChecksum = DigestA,
                    ChecksumAlgorithm = "SHA-256",
                    FinalSizeBytes = 123
                },
                new EndpointWorkResultItem
                {
                    ActionId = "act-0002",
                    RelativePath = "b.bin",
                    Status = EndpointOperationStatus.Failed,
                    FailureKind = EndpointFailureKind.EndpointReturnedError,
                    Message = "Endpoint-local hash did not match expected.",
                    StagedPayloadPath = @"H:\.AegisSyncStaging\b.bin",
                    DestinationPath = @"H:\Right\b.bin",
                    ExpectedChecksum = DigestA,
                    ActualChecksum = DigestB,
                    ChecksumAlgorithm = "SHA-256",
                    FinalSizeBytes = 123
                }
            ]
        }, EndpointJobLayout.FailedEndpointWorkFailurePath(AegisRoot, "op-destination-batch"));

        var status = await client.GetExecutionStatusAsync(EndpointOperationId.Parse("op-destination-batch"));

        Assert.NotNull(status);
        Assert.Equal(EndpointExecutionStatus.Failed, status.Status);
        Assert.Equal(recoveredClaim, status.RecoveredInterruptedRequest);
        Assert.NotNull(status.Items);
        Assert.Equal(EndpointExecutionStatus.Succeeded, status.Items[0].Status);
        Assert.Equal(EndpointExecutionStatus.DestinationVerificationFailed, status.Items[1].Status);
        Assert.Equal(DigestB, status.Items[1].ActualChecksum);
    }

    [Fact]
    public async Task GetExecutionStatusAsync_FailedBatchWithoutItemResultsRetainsVerifiedItemState()
    {
        var client = BuildClient();
        var request = DestinationBatchRequest();
        await client.SubmitDestinationVerifyFinalizeBatchAsync(request);
        var completed = request.Items[0];
        var waiting = request.Items[1];
        var verifiedState = new EndpointWorkItemState
        {
            OperationId = request.OperationId,
            EndpointId = request.DestinationEndpointId,
            RunId = request.RunId,
            ActionId = completed.ActionId,
            RelativePath = completed.RelativePath.Value,
            SourceSide = completed.SourceSide,
            DestinationSide = completed.DestinationSide,
            Status = EndpointWorkItemStatus.Succeeded,
            StagedPayloadPath = completed.StagedPayloadPath,
            FinalDestinationPath = completed.FinalDestinationPath,
            ExpectedChecksum = completed.ExpectedChecksum,
            ActualChecksum = completed.ExpectedChecksum,
            ChecksumAlgorithm = completed.ExpectedChecksumAlgorithm,
            FinalSizeBytes = completed.ExpectedSizeBytes,
            UpdatedAt = Now
        };
        await _store.WriteItemStateAsync(verifiedState,
            EndpointJobLayout.EndpointWorkItemStatePath(AegisRoot, request.OperationId.Value, completed.ActionId));
        await _store.WriteItemStateAsync(verifiedState with
        {
            ActionId = waiting.ActionId,
            RelativePath = waiting.RelativePath.Value,
            Status = EndpointWorkItemStatus.WaitingForSourceProof,
            StagedPayloadPath = waiting.StagedPayloadPath,
            FinalDestinationPath = waiting.FinalDestinationPath,
            ActualChecksum = null,
            FinalSizeBytes = null
        }, EndpointJobLayout.EndpointWorkItemStatePath(AegisRoot, request.OperationId.Value, waiting.ActionId));
        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = request.OperationId,
            EndpointId = request.DestinationEndpointId,
            Status = EndpointOperationStatus.Failed,
            CompletedAt = Now.AddSeconds(1),
            FailureKind = EndpointFailureKind.EndpointReturnedError,
            Message = "Access to the path is denied."
        }, EndpointJobLayout.FailedEndpointWorkFailurePath(AegisRoot, request.OperationId.Value));

        var status = await client.GetExecutionStatusAsync(request.OperationId);

        Assert.NotNull(status);
        Assert.Equal(EndpointExecutionStatus.Failed, status.Status);
        Assert.Equal("Access to the path is denied.", status.Failure?.Message);
        var verifiedItem = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<EndpointExecutionItemStatus>>(status.Items));
        Assert.Equal(completed.ActionId, verifiedItem.ActionId);
        Assert.Equal(EndpointExecutionStatus.Succeeded, verifiedItem.Status);
        Assert.Equal(completed.ExpectedChecksum, verifiedItem.ActualChecksum);
    }

    [Fact]
    public async Task CancelExecutionAsync_WritesInspectableCancellationRequestForKnownOperation()
    {
        var client = BuildClient();
        await client.SubmitDestinationVerifyFinalizeAsync(DestinationRequest());

        var cancelled = await client.CancelExecutionAsync(EndpointOperationId.Parse("op-destination"));

        Assert.Equal(EndpointExecutionStatus.Cancelled, cancelled.Status);
        var cancelRequest = await _store.ReadRequestAsync(
            Path.Combine(AegisRoot, "incoming", EndpointJobLayout.EndpointWorkRequestFileName("op-destination-cancel")));
        Assert.Equal(EndpointOperationKind.CancelOperation, cancelRequest.OperationKind);
        Assert.True(new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret")
            .Validate(cancelRequest)
            .IsAuthorized);
    }

    private string FirebirdRoot => Path.Combine(_dir.Root, "firebird");
    private string AegisRoot => Path.Combine(_dir.Root, "aegis");

    [Fact]
    public async Task SettledBatchesReleaseRegistrationsWithoutDroppingOtherRuns()
    {
        var client = BuildClient();
        var request = DestinationBatchRequest();
        await client.SubmitDestinationVerifyFinalizeBatchAsync(request);
        client.ReleaseSettledRun("another-run");
        Assert.NotNull(await client.GetExecutionStatusAsync(request.OperationId));
        client.ReleaseSettledRun(request.RunId);
        Assert.Null(await client.GetExecutionStatusAsync(request.OperationId));
    }

    private FileEndpointExecutionWorkClient BuildClient(EndpointJobRootMap? map = null, DateTimeOffset? now = null,
        IClock? clock = null) =>
        new(
            map ?? EndpointJobRootMap.FromDictionary(
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["firebird"] = FirebirdRoot,
                    ["aegis"] = AegisRoot
                }),
            _store,
            new HmacEndpointWorkTrustService("orchestrator", "firebird", "k1", "shared-secret"),
            clock ?? new FakeClock(now ?? Now),
            OrchestratorIdentity.Parse("orchestrator"));

    private static EndpointSourcePushRequest SourceRequest() => new(
        EndpointOperationId.Parse("op-source"),
        EndpointIdentity.Parse("firebird"),
        EndpointIdentity.Parse("aegis"),
        "run-1",
        "act-0001",
        RelativeFilePath.Parse("file.bin"),
        EndpointSide.Left,
        EndpointSide.Right,
        @"C:\Left\file.bin",
        @"H:\.aegissync-staging\file.bin",
        @"H:\Right\file.bin",
        FinalizationMode.CreateNew,
        new EndpointSourcePlanProof(
            123,
            Now.AddMinutes(-1),
            DigestA,
            "SHA-256"),
        new EndpointExecutionDispatchPreconditions(true, true, "proof-1"));

    private static EndpointSourcePushRequest SourceRequestWithoutPlanChecksum() => new(
        EndpointOperationId.Parse("op-source"),
        EndpointIdentity.Parse("firebird"),
        EndpointIdentity.Parse("aegis"),
        "run-1",
        "act-0001",
        RelativeFilePath.Parse("file.bin"),
        EndpointSide.Left,
        EndpointSide.Right,
        @"C:\Left\file.bin",
        @"H:\.aegissync-staging\file.bin",
        @"H:\Right\file.bin",
        FinalizationMode.CreateNew,
        new EndpointSourcePlanProof(
            123,
            Now.AddMinutes(-1),
            null,
            null),
        new EndpointExecutionDispatchPreconditions(true, true, "proof-1"));

    private static EndpointSourceTransferBatchRequest SourceBatchRequest() => new(
        EndpointOperationId.Parse("op-source-batch"),
        EndpointIdentity.Parse("firebird"),
        EndpointIdentity.Parse("aegis"),
        "run-1",
        [
            new EndpointSourceTransferItem(
                "act-0001",
                RelativeFilePath.Parse("a.bin"),
                EndpointSide.Left,
                EndpointSide.Right,
                @"C:\Left\a.bin",
                @"H:\.AegisSyncStaging\a.bin",
                @"H:\Right\a.bin",
                FinalizationMode.CreateNew,
                new EndpointSourcePlanProof(123, Now.AddMinutes(-1), DigestA, "SHA-256")),
            new EndpointSourceTransferItem(
                "act-0002",
                RelativeFilePath.Parse("b.bin"),
                EndpointSide.Left,
                EndpointSide.Right,
                @"C:\Left\b.bin",
                @"H:\.AegisSyncStaging\b.bin",
                @"H:\Right\b.bin",
                FinalizationMode.CreateNew,
                new EndpointSourcePlanProof(456, Now.AddMinutes(-1), DigestB, "SHA-256"))
        ],
        new EndpointExecutionDispatchPreconditions(true, true, "proof-1"));

    private static EndpointDestinationVerifyFinalizeRequest DestinationRequest() => new(
        EndpointOperationId.Parse("op-destination"),
        EndpointIdentity.Parse("firebird"),
        EndpointIdentity.Parse("aegis"),
        "run-1",
        "act-0001",
        RelativeFilePath.Parse("file.bin"),
        EndpointSide.Left,
        EndpointSide.Right,
        @"H:\.aegissync-staging\file.bin",
        @"H:\Right\file.bin",
        123,
        DigestA,
        "SHA-256",
        FinalizationMode.CreateNew,
        ExpectedLastModifiedUtc: Now.AddMinutes(-1));

    public static TheoryData<string, bool, bool, bool> TransferCases
    {
        get
        {
            var cases = new TheoryData<string, bool, bool, bool>();
            foreach (var reverse in new[] { false, true })
            foreach (var fallback in new[] { false, true })
            {
                foreach (var variant in new[] { "valid", "deep", "deep-stage", "missing", "stage", "other-source",
                    "other-operation", "wrong-side", "wrong-stage-view", "wrong-target-view", "short", "wrong-algorithm", "wrong-size" })
                    cases.Add(variant, variant is "valid" or "deep", reverse, fallback);
                if (fallback)
                    cases.Add("wrong-locator", false, reverse, true);
            }
            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(TransferCases))]
    public async Task ReceiverSuccessRequiresBoundProofAcrossPathNamespaces(string variant, bool valid,
        bool reverse, bool fallback)
    {
        var client = BuildClient();
        var request = DestinationBatchRequest();
        if (reverse)
            request = request with { SourceEndpointId = ManagedEndpointRoles.Right, DestinationEndpointId = ManagedEndpointRoles.Left };
        var root = reverse ? FirebirdRoot : AegisRoot;
        var source = EndpointCopyBatchOperations.SourceFor(request.RunId);
        var original = request.Items[0];
        var proofPath = client.GetSourceProofPath(request.SourceEndpointId, source, original.ActionId);
        var deep = variant.StartsWith("deep", StringComparison.Ordinal);
        var sourceView = new EndpointTransferPathView(@"\\server\staging\a.bin", @"\\server\right\a.bin");
        var item = original with
        {
            SourceSide = reverse ? EndpointSide.Right : EndpointSide.Left,
            DestinationSide = reverse ? EndpointSide.Left : EndpointSide.Right,
            ExpectedChecksum = deep ? DigestA : null, SourcePathView = sourceView,
            SourceProofPath = Path.Combine(@"Z:\jobs\working", Path.GetFileName(proofPath))
        };
        request = request with { OperationId = EndpointCopyBatchOperations.DestinationFor(request.RunId), Items = [item] };
        await client.SubmitDestinationVerifyFinalizeBatchAsync(request);
        if (!deep && variant != "missing")
        {
            await _store.WriteSourceProofAsync(new EndpointSourceProof
            {
                OperationId = variant == "other-operation" ? request.OperationId : source,
                RunId = request.RunId, ActionId = item.ActionId, RelativePath = item.RelativePath.Value,
                SourceSide = variant == "wrong-side" ? item.DestinationSide : item.SourceSide,
                DestinationSide = variant == "wrong-side" ? item.SourceSide : item.DestinationSide,
                SourceEndpointId = request.SourceEndpointId, DestinationEndpointId = request.DestinationEndpointId,
                StagedPayloadPath = variant == "wrong-stage-view" ? item.StagedPayloadPath : sourceView.StagedPayloadPath,
                FinalDestinationPath = variant == "wrong-target-view" ? item.FinalDestinationPath : sourceView.DestinationPath,
                FinalSizeBytes = item.ExpectedSizeBytes, ExpectedSourceSizeBytes = item.ExpectedSizeBytes,
                ExpectedSourceLastModifiedUtc = item.ExpectedLastModifiedUtc!.Value, CreatedAt = Now,
                FinalizationMode = item.FinalizationMode, ChecksumAlgorithm = "SHA-256",
                Checksum = variant == "other-source" ? DigestB : DigestA
            }, proofPath);
        }
        var row = new EndpointWorkResultItem
        {
            ActionId = item.ActionId, RelativePath = item.RelativePath.Value,
            Status = EndpointOperationStatus.Succeeded, AttemptCount = 0,
            StagedPayloadPath = variant is "stage" or "deep-stage" ? "unapproved" : item.StagedPayloadPath,
            DestinationPath = item.FinalDestinationPath, FinalSizeBytes = variant == "wrong-size" ? 9 : item.ExpectedSizeBytes,
            ExpectedChecksum = variant == "short" ? "abc" : DigestA, ActualChecksum = variant == "short" ? "abc" : DigestA,
            ChecksumAlgorithm = variant == "wrong-algorithm" ? "MD5" : "SHA-256"
        };
        if (fallback)
            await _store.WriteItemStateAsync(new EndpointWorkItemState
            {
                OperationId = request.OperationId, EndpointId = request.DestinationEndpointId, RunId = request.RunId,
                ActionId = item.ActionId, RelativePath = item.RelativePath.Value,
                SourceSide = item.SourceSide, DestinationSide = item.DestinationSide, Status = EndpointWorkItemStatus.Succeeded,
                StagedPayloadPath = row.StagedPayloadPath, FinalDestinationPath = row.DestinationPath, FinalSizeBytes = row.FinalSizeBytes,
                SourceProofPath = variant == "wrong-locator" ? "unapproved" : item.SourceProofPath,
                ExpectedChecksum = row.ExpectedChecksum, ActualChecksum = row.ActualChecksum,
                ChecksumAlgorithm = row.ChecksumAlgorithm, UpdatedAt = Now
            }, EndpointJobLayout.EndpointWorkItemStatePath(root, request.OperationId.Value, item.ActionId));
        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = request.OperationId, EndpointId = request.DestinationEndpointId,
            Status = EndpointOperationStatus.Succeeded, CompletedAt = Now, Items = fallback ? [] : [row]
        }, EndpointJobLayout.CompletedEndpointWorkResultPath(root, request.OperationId.Value));

        var status = await client.GetExecutionStatusAsync(request.OperationId);
        Assert.NotNull(status);
        Assert.Equal(valid, status.Status == EndpointExecutionStatus.Succeeded);
        Assert.Equal(valid, status.Items?.Single().Status == EndpointExecutionStatus.Succeeded);
    }

    private static EndpointDestinationVerifyFinalizeBatchRequest DestinationBatchRequest() => new(
        EndpointOperationId.Parse("op-destination-batch"),
        EndpointIdentity.Parse("firebird"),
        EndpointIdentity.Parse("aegis"),
        "run-1",
        [
            new EndpointDestinationVerifyFinalizeItem(
                "act-0001",
                RelativeFilePath.Parse("a.bin"),
                EndpointSide.Left,
                EndpointSide.Right,
                @"H:\.AegisSyncStaging\a.bin",
                @"H:\Right\a.bin",
                123,
                DigestA,
                "SHA-256",
                FinalizationMode.CreateNew,
                ExpectedLastModifiedUtc: Now.AddMinutes(-1)),
            new EndpointDestinationVerifyFinalizeItem(
                "act-0002",
                RelativeFilePath.Parse("b.bin"),
                EndpointSide.Left,
                EndpointSide.Right,
                @"H:\.AegisSyncStaging\b.bin",
                @"H:\Right\b.bin",
                123,
                DigestA,
                "SHA-256",
                FinalizationMode.CreateNew,
                ExpectedLastModifiedUtc: Now.AddMinutes(-1))
        ]);

    // Provides a controllable clock so the test can exercise its caller in isolation.
    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}
