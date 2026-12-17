namespace AegisSync.Application.Tests;

// Verifies run preparation director behavior against its callers' expectations.
public sealed class RunPreparationDirectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 4, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PrepareAsync_SubmitsMetadataPerRootAndBuildsPlansInFolderPairOrder()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        worker.SetEntries("photos", EndpointSide.Right, Entry("photos.txt", 10, Now, "right-hash"));
        var importer = new DeterministicManifestImporter();
        var planWriter = new RecordingPlanWriter();
        var service = CreateDirector(worker, importer, planWriter);

        var result = await service.PrepareAsync(
            Request(),
            Workspace());

        Assert.Equal(6, worker.Requests.Count);
        var metadataRequests = worker.Requests
            .Where(request => request.Roots.All(root => root.HashRelativePaths is null))
            .ToArray();
        Assert.Equal(4, metadataRequests.Length);
        Assert.All(metadataRequests, request =>
        {
            var root = Assert.Single(request.Roots);
            Assert.False(request.Hash);
            Assert.Contains("metadata", request.OperationId.Value, StringComparison.Ordinal);
            Assert.Contains(request.EndpointId.Value, request.OperationId.Value, StringComparison.Ordinal);
            Assert.Contains(request.Side.ToString().ToLowerInvariant(), request.OperationId.Value, StringComparison.Ordinal);
            Assert.Contains(root.FolderPairId, request.OperationId.Value, StringComparison.Ordinal);
        });
        Assert.Contains(metadataRequests, r => r.Side == EndpointSide.Left && Assert.Single(r.Roots).RootPath == @"D:\Photos");
        Assert.Contains(metadataRequests, r => r.Side == EndpointSide.Left && Assert.Single(r.Roots).RootPath == @"D:\Docs");
        Assert.Contains(metadataRequests, r => r.Side == EndpointSide.Right && Assert.Single(r.Roots).RootPath == @"H:\Photos");
        Assert.Contains(metadataRequests, r => r.Side == EndpointSide.Right && Assert.Single(r.Roots).RootPath == @"H:\Docs");

        var checksumHashes = worker.Requests
            .Where(r => r.Roots.Any(root => root.HashRelativePaths is not null))
            .ToArray();
        Assert.Equal(2, checksumHashes.Length);
        Assert.Contains(checksumHashes, request =>
            request.Side == EndpointSide.Left &&
            Assert.Single(request.Roots).HashRelativePaths!.SequenceEqual(["photos.txt"]));
        Assert.Contains(checksumHashes, request =>
            request.Side == EndpointSide.Right &&
            Assert.Single(request.Roots).HashRelativePaths!.SequenceEqual(["photos.txt"]));
        Assert.Equal(
            worker.Requests.Count,
            worker.Requests.Select(request => request.OperationId.Value).Distinct(StringComparer.Ordinal).Count());

        Assert.Equal(2, result.Plans.Count);
        Assert.Equal([@"D:\Photos", @"D:\Docs"], result.Plans.Select(p => p.LeftRoot).ToArray());
        Assert.Equal([@"H:\Photos", @"H:\Docs"], result.Plans.Select(p => p.RightRoot).ToArray());
        Assert.Equal(["Checksum", "Fast"], result.Plans.Select(p => p.CompareMode).ToArray());
        Assert.Equal(2, planWriter.Writes.Count);
        Assert.Equal("Succeeded", result.Snapshot.Status);
        Assert.Equal(2, result.Snapshot.Endpoints.Count);
    }

    [Fact]
    public async Task PrepareAsync_FastMetadataRootCanCompleteWhileSameEndpointRootIsStillRunning()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now)
        {
            BlockFolderPairId = "docs",
            BlockSide = EndpointSide.Right
        };
        worker.SetEntries("photos", EndpointSide.Right, Entry("photos.txt", 10, Now, "abc"));
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());
        var snapshots = new List<RunPreparationSnapshotDto>();
        using var cts = new CancellationTokenSource();

        var running = service.PrepareAsync(
            Request(),
            Workspace(),
            cts.Token,
            new CaptureProgress<RunPreparationSnapshotDto>(snapshots.Add));

        await worker.BlockedRootRunning.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(
            () => snapshots.Any(snapshot => snapshot.Endpoints.Any(endpoint =>
                endpoint.EndpointId == "aegis" &&
                endpoint.Side == "Right" &&
                endpoint.Status == "Running" &&
                endpoint.RootCount == 2 &&
                endpoint.ManifestCount == 1)),
            cts.Token);

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public async Task PrepareAsync_FastPairPlanCanBeBuiltBeforeUnrelatedMetadataCompletes()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now)
        {
            BlockFolderPairId = "docs",
            BlockSide = EndpointSide.Right
        };
        var planWriter = new RecordingPlanWriter();
        var service = CreateDirector(worker, new DeterministicManifestImporter(), planWriter);
        using var cts = new CancellationTokenSource();

        var running = service.PrepareAsync(
            Request(compareMode: "Fast"),
            Workspace(),
            cts.Token);

        await worker.BlockedRootRunning.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(
            () => planWriter.SnapshotWrites().Any(write => write.Plan.LeftRoot == @"D:\Photos"),
            cts.Token);
        Assert.DoesNotContain(
            planWriter.SnapshotWrites(),
            write => write.Plan.LeftRoot == @"D:\Docs");

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public async Task PrepareAsync_FastPlanBuildDoesNotDelayReadyChecksumHashSubmission()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        worker.SetEntries("fast", EndpointSide.Left, Entry("small.jpg", 1, Now, "fast-hash"));
        worker.SetEntries("checksum", EndpointSide.Left, Entry("large.mkv", 100, Now, "large-hash"));
        worker.SetEntries("checksum", EndpointSide.Right, Entry("large.mkv", 100, Now, "large-hash"));
        var planWriter = new RecordingPlanWriter
        {
            BlockWrites = true
        };
        var service = CreateDirector(worker, new DeterministicManifestImporter(), planWriter);
        using var cts = new CancellationTokenSource();

        var running = service.PrepareAsync(
            FastThenChecksumRequest(),
            Workspace(),
            cts.Token);

        try
        {
            await planWriter.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await WaitForAsync(
                () => worker.SnapshotRequests().Any(request =>
                    request.Roots.Any(root =>
                        root.FolderPairId == "checksum" &&
                        root.HashRelativePaths?.SequenceEqual(["large.mkv"]) == true)),
                cts.Token);
        }
        finally
        {
            planWriter.ReleaseWrites.TrySetResult();
            await running;
        }
    }

    [Fact]
    public async Task PrepareAsync_ChecksumPairHashRequestIsSubmittedBeforeUnrelatedMetadataCompletes()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now)
        {
            BlockFolderPairId = "docs",
            BlockSide = EndpointSide.Right
        };
        worker.SetEntries("photos", EndpointSide.Right, Entry("photos.txt", 10, Now, "abc"));
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());
        using var cts = new CancellationTokenSource();

        var running = service.PrepareAsync(
            Request(),
            Workspace(),
            cts.Token);

        await worker.BlockedRootRunning.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(
            () => worker.SnapshotRequests().Any(request =>
                request.Roots.Any(root =>
                    root.FolderPairId == "photos" &&
                    root.HashRelativePaths?.SequenceEqual(["photos.txt"]) == true)),
            cts.Token);

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public async Task PrepareAsync_ChecksumProgressDoesNotPublishFirstReadyPairAsFinalHashTotal()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now)
        {
            BlockFolderPairId = "docs",
            BlockSide = EndpointSide.Right
        };
        worker.SetEntries("photos", EndpointSide.Left, Entry("photos.txt", 10, Now, "photos-hash"));
        worker.SetEntries("photos", EndpointSide.Right, Entry("photos.txt", 10, Now, "photos-hash"));
        worker.SetEntries("docs", EndpointSide.Left, Entry("docs.bin", 100, Now, "docs-hash"));
        worker.SetEntries("docs", EndpointSide.Right, Entry("docs.bin", 100, Now, "docs-hash"));
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());
        var snapshots = new List<RunPreparationSnapshotDto>();
        using var cts = new CancellationTokenSource();

        var running = service.PrepareAsync(
            Request(compareMode: "Checksum"),
            Workspace(),
            cts.Token,
            new CaptureProgress<RunPreparationSnapshotDto>(snapshots.Add));

        await worker.BlockedRootRunning.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(
            () => snapshots.Any(snapshot => snapshot.ContentBytesHashed > 0),
            cts.Token);

        var hashSnapshot = snapshots.Last(snapshot => snapshot.ContentBytesHashed > 0);
        Assert.Equal(120, hashSnapshot.MetadataBytesScanned);
        Assert.Null(hashSnapshot.ContentBytesExpected);
        Assert.Equal(20, hashSnapshot.Endpoints.Sum(endpoint => endpoint.ContentBytesExpected));

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public async Task PrepareAsync_PartialMetadataProgressWithoutExpectedTotalsDoesNotInferCompletionTotals()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now)
        {
            BlockFolderPairId = "docs",
            BlockSide = EndpointSide.Left,
            PartialProgressBeforeBlockFolderPairId = "docs",
            PartialProgressBeforeBlockSide = EndpointSide.Left,
            PartialFilesDiscovered = 35,
            PartialBytesProcessed = 206_700_000
        };
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());
        var snapshots = new List<RunPreparationSnapshotDto>();
        using var cts = new CancellationTokenSource();

        var running = service.PrepareAsync(
            Request(singlePairId: "docs", compareMode: "Fast"),
            Workspace(),
            cts.Token,
            new CaptureProgress<RunPreparationSnapshotDto>(snapshots.Add));

        await worker.BlockedRootRunning.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(
            () => snapshots.Any(snapshot => snapshot.Endpoints.Any(endpoint =>
                endpoint.EndpointId == "firebird" &&
                endpoint.MetadataFilesScanned == 35 &&
                endpoint.MetadataBytesScanned == 206_700_000)),
            cts.Token);

        var left = snapshots
            .SelectMany(snapshot => snapshot.Endpoints)
            .Last(endpoint => endpoint.EndpointId == "firebird");
        Assert.Equal(35, left.MetadataFilesScanned);
        Assert.Equal(206_700_000, left.MetadataBytesScanned);
        Assert.Null(left.MetadataFilesExpected);
        Assert.Null(left.MetadataBytesExpected);

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public async Task PrepareAsync_ReturnsPlansInFolderPairOrderWhenPairsCompleteOutOfOrder()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now)
        {
            HoldFolderPairId = "photos",
            HoldSide = EndpointSide.Right
        };
        var planWriter = new RecordingPlanWriter();
        var service = CreateDirector(worker, new DeterministicManifestImporter(), planWriter);

        var running = service.PrepareAsync(
            Request(),
            Workspace());

        await worker.HeldRootRunning.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(
            () => planWriter.SnapshotWrites().Any(write => write.Plan.LeftRoot == @"D:\Docs"),
            CancellationToken.None);
        Assert.DoesNotContain(
            planWriter.SnapshotWrites(),
            write => write.Plan.LeftRoot == @"D:\Photos");

        worker.ReleaseHeldRoot.TrySetResult();
        var result = await running.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal([@"D:\Photos", @"D:\Docs"], result.Plans.Select(plan => plan.LeftRoot).ToArray());
        Assert.Equal([@"H:\Photos", @"H:\Docs"], result.Plans.Select(plan => plan.RightRoot).ToArray());
    }

    [Fact]
    public async Task PrepareAsync_FastCompareScansMetadataOnly()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());

        await service.PrepareAsync(
            Request(compareMode: "Fast"),
            Workspace());

        Assert.Equal(4, worker.Requests.Count);
        Assert.All(worker.Requests, request =>
        {
            Assert.False(request.Hash);
            Assert.Single(request.Roots);
            Assert.All(request.Roots, root => Assert.Null(root.HashRelativePaths));
        });
    }

    [Fact]
    public async Task PrepareAsync_FastCompareReportsMetadataScanWithoutHashingContent()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());

        var result = await service.PrepareAsync(
            Request(singlePairId: "docs", compareMode: "Fast"),
            Workspace());

        Assert.Equal(1, result.Snapshot.MetadataFilesScanned);
        Assert.Equal(10, result.Snapshot.MetadataBytesScanned);
        Assert.Equal(1, result.Snapshot.MetadataFilesExpected);
        Assert.Equal(10, result.Snapshot.MetadataBytesExpected);
        Assert.Equal(0, result.Snapshot.ContentFilesHashed);
        Assert.Equal(0, result.Snapshot.ContentBytesHashed);
        Assert.Null(result.Snapshot.ContentBytesExpected);

        var left = Assert.Single(result.Snapshot.Endpoints, endpoint => endpoint.EndpointId == "firebird");
        Assert.Equal(1, left.MetadataFilesScanned);
        Assert.Equal(10, left.MetadataBytesScanned);
        Assert.Equal(0, left.ContentFilesHashed);
        Assert.Equal(0, left.ContentBytesHashed);
    }

    [Fact]
    public async Task PrepareAsync_MixedFastAndChecksumProgressSeparatesMetadataAndHashMetrics()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        worker.SetEntries("photos", EndpointSide.Right, Entry("photos.txt", 10, Now, "abc"));
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());

        var result = await service.PrepareAsync(
            Request(),
            Workspace());

        Assert.Equal(3, result.Snapshot.MetadataFilesScanned);
        Assert.Equal(30, result.Snapshot.MetadataBytesScanned);
        Assert.Equal(2, result.Snapshot.ContentFilesHashed);
        Assert.Equal(20, result.Snapshot.ContentBytesHashed);
        Assert.Equal(20, result.Snapshot.ContentBytesExpected);
        Assert.Equal(2, result.Snapshot.FilesHashed);
        Assert.Equal(20, result.Snapshot.BytesHashed);
    }

    [Fact]
    public async Task PrepareAsync_ChecksumCompareHashesBothSidesWhenMetadataMatches()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        worker.SetEntries("photos", EndpointSide.Left, Entry("same.txt", 10, Now, "left-hash"));
        worker.SetEntries("photos", EndpointSide.Right, Entry("same.txt", 10, Now, "right-hash"));
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());

        await service.PrepareAsync(
            Request(singlePairId: "photos", compareMode: "Checksum"),
            Workspace());

        var hashRequests = worker.Requests
            .Where(request => request.Hash || request.Roots.Any(root => root.HashRelativePaths is not null))
            .ToArray();
        Assert.Equal(2, hashRequests.Length);
        Assert.Contains(hashRequests, request =>
            request.Side == EndpointSide.Left &&
            Assert.Single(request.Roots).HashRelativePaths!.SequenceEqual(["same.txt"]));
        Assert.Contains(hashRequests, request =>
            request.Side == EndpointSide.Right &&
            Assert.Single(request.Roots).HashRelativePaths!.SequenceEqual(["same.txt"]));
    }

    [Fact]
    public async Task PrepareAsync_ChecksumCompareSkipsPreflightHashWhenSizeDiffers()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        worker.SetEntries("photos", EndpointSide.Left, Entry("changed.txt", 10, Now.AddMinutes(1), "left-hash"));
        worker.SetEntries("photos", EndpointSide.Right, Entry("changed.txt", 20, Now, "right-hash"));
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());

        await service.PrepareAsync(
            Request(singlePairId: "photos", compareMode: "Checksum"),
            Workspace());

        var hashRequests = worker.Requests
            .Where(request => request.Hash || request.Roots.Any(root => root.HashRelativePaths is not null))
            .ToArray();
        Assert.Empty(hashRequests);
    }

    [Theory]
    [InlineData("OneWayLeftToRight", "Ignore")]
    [InlineData("OneWayRightToLeft", "Delete")]
    public async Task PrepareAsync_ChecksumCompareHashesBothSidesAndOmitsIdenticalContentWithDifferentModifiedTimes(
        string mode, string deletePolicy)
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        worker.SetEntries("photos", EndpointSide.Left, Entry("changed.txt", 10, Now.AddMinutes(1), "left-hash"));
        worker.SetEntries("photos", EndpointSide.Right, Entry("changed.txt", 10, Now, "left-hash"));
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());

        var request = Request(singlePairId: "photos", compareMode: "Checksum");
        var pair = Assert.Single(request.FolderPairs) with { SyncMode = mode, DeletePolicy = deletePolicy };
        var result = await service.PrepareAsync(request with
        {
            FolderPairs = [pair],
            JobDefinitionId = "saved-backup"
        }, Workspace());

        var hashRequests = worker.Requests
            .Where(request => request.Hash || request.Roots.Any(root => root.HashRelativePaths is not null))
            .ToArray();
        Assert.Equal(2, hashRequests.Length);
        Assert.Contains(hashRequests, request =>
            request.Side == EndpointSide.Left &&
            Assert.Single(request.Roots).HashRelativePaths!.SequenceEqual(["changed.txt"]));
        Assert.Contains(hashRequests, request =>
            request.Side == EndpointSide.Right &&
            Assert.Single(request.Roots).HashRelativePaths!.SequenceEqual(["changed.txt"]));
        var prepared = Assert.Single(result.PairResults);
        Assert.True(prepared.Plan is not null, prepared.FailureMessage);
        Assert.Empty(prepared.Plan.Actions);
    }

    [Fact]
    public async Task PrepareAsync_ChecksumCompareSkipsPreflightHashWhenCounterpartIsMissing()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        worker.SetEntries("photos", EndpointSide.Left, Entry("new.txt", 10, Now, "left-hash"));
        worker.SetEntries("photos", EndpointSide.Right);
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());

        await service.PrepareAsync(
            Request(singlePairId: "photos", compareMode: "Checksum"),
            Workspace());

        var hashRequests = worker.Requests
            .Where(request => request.Hash || request.Roots.Any(root => root.HashRelativePaths is not null))
            .ToArray();
        Assert.Empty(hashRequests);
    }

    [Fact]
    public async Task PrepareAsync_SlowEndpointIsReportedRunningNotUnavailable()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now)
        {
            BlockRightEndpoint = true
        };
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());
        var snapshots = new List<RunPreparationSnapshotDto>();
        using var cts = new CancellationTokenSource();

        var running = service.PrepareAsync(
            Request(),
            Workspace(),
            cts.Token,
            new CaptureProgress<RunPreparationSnapshotDto>(snapshots.Add));

        await worker.RightEndpointRunning.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var rightSnapshot = snapshots
            .SelectMany(snapshot => snapshot.Endpoints)
            .Last(endpoint => endpoint.EndpointId == "aegis");
        Assert.Equal("Running", rightSnapshot.Status);
        Assert.Null(rightSnapshot.FailureKind);

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public async Task PrepareAsync_ExplicitEndpointFailureSkipsFailedPairAndReturnsSuccessfulPlans()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now)
        {
            Failure = request => request.Side == EndpointSide.Left &&
                                 Assert.Single(request.Roots).FolderPairId == "docs"
                ? new EndpointFailureClassification(
                    EndpointFailureKind.EndpointReturnedError,
                    "hash worker failed")
                : null
        };
        var planWriter = new RecordingPlanWriter();
        var service = CreateDirector(worker, new DeterministicManifestImporter(), planWriter);

        var result = await service.PrepareAsync(Request(compareMode: "Fast"), Workspace());

        Assert.Equal("SucceededWithSkippedPairs", result.Snapshot.Status);
        var plan = Assert.Single(result.Plans);
        Assert.Equal(@"D:\Photos", plan.LeftRoot);
        var planned = Assert.Single(result.PairResults, pair => pair.FolderPairId == "photos");
        Assert.Equal("Planned", planned.Status);
        Assert.Same(plan, planned.Plan);
        var failed = Assert.Single(result.PairResults, pair => pair.FolderPairId == "docs");
        Assert.Equal("SkippedFailed", failed.Status);
        Assert.Equal("Docs", failed.DisplayName);
        Assert.Equal(@"D:\Docs", failed.LeftRoot);
        Assert.Equal(@"H:\Docs", failed.RightRoot);
        Assert.Equal(EndpointFailureKind.EndpointReturnedError.ToString(), failed.FailureKind);
        Assert.Contains("hash worker failed", failed.FailureMessage);
        Assert.Null(failed.Plan);
        Assert.Equal([@"D:\Photos"], planWriter.Writes.Select(write => write.Plan.LeftRoot).ToArray());
    }

    [Fact]
    public async Task PrepareAsync_InvalidEndpointManifestSkipsFailedPairAndReturnsSuccessfulPlans()
    {
        var planWriter = new RecordingPlanWriter();
        var importer = new DeterministicManifestImporter
        {
            InvalidFolderPairId = "docs"
        };
        var service = CreateDirector(
            new RecordingEndpointRunPreparationWorker(Now),
            importer,
            planWriter);

        var result = await service.PrepareAsync(Request(compareMode: "Fast"), Workspace());

        Assert.Equal("SucceededWithSkippedPairs", result.Snapshot.Status);
        Assert.Equal([@"D:\Photos"], result.Plans.Select(plan => plan.LeftRoot).ToArray());
        var failed = Assert.Single(result.PairResults, pair => pair.FolderPairId == "docs");
        Assert.Equal("SkippedFailed", failed.Status);
        Assert.Equal(EndpointFailureKind.InvalidOrUntrustedResponse.ToString(), failed.FailureKind);
        Assert.Contains("bad manifest", failed.FailureMessage);
        Assert.Null(failed.Plan);
        Assert.Equal([@"D:\Photos"], planWriter.Writes.Select(write => write.Plan.LeftRoot).ToArray());
    }

    private static RunPreparationDirector CreateDirector(
        IEndpointRunPreparationWorker worker,
        IEndpointManifestImporter importer,
        ISyncPlanWriter planWriter)
    {
        var fs = new FakeFileSystem();
        foreach (var path in new[]
        {
            @"D:\Photos",
            @"D:\Docs",
            @"H:\Photos",
            @"H:\Docs",
            @"C:\Jobs",
            @"C:\Scratch",
            @"C:\FirebirdEndpointJobs",
            @"C:\AegisEndpointJobs"
        })
            fs.AddDirectory(path);

        var manifestReader = worker is RecordingEndpointRunPreparationWorker recordingWorker
            ? (IManifestReader)new WorkerManifestReader(recordingWorker)
            : new GeneratedManifestReader();
        if (importer is DeterministicManifestImporter deterministicImporter)
            deterministicImporter.Reader = manifestReader;
        var clock = new FakeClock(Now);
        var wizardEngine = new WizardEngineService(
            manifestReader,
            planWriter,
            new StubProfileRepository(),
            new StubPlanReader(),
            new PreflightService(fs),
            fs,
            clock);

        return new RunPreparationDirector(
            worker,
            importer,
            manifestReader,
            wizardEngine,
            new PreflightService(fs),
            fs,
            clock);
    }

    private static RunPreparationRequestDto Request(
        string? singlePairId = null,
        string? compareMode = null) => new(
        JobName: "Backup",
        FolderPairs: BuildFolderPairRequests(singlePairId, compareMode),
        JobDefinitionName: "backup");

    private static RunPreparationRequestDto FastThenChecksumRequest() => new(
        JobName: "Backup",
        FolderPairs:
        [
            new RunPreparationFolderPairDto(
                "fast",
                "Fast",
                IsEnabled: true,
                @"D:\Photos",
                @"H:\Photos",
                LeftEndpointId: null,
                RightEndpointId: null,
                "OneWayLeftToRight",
                "Fast"),
            new RunPreparationFolderPairDto(
                "checksum",
                "Checksum",
                IsEnabled: true,
                @"D:\Docs",
                @"H:\Docs",
                LeftEndpointId: null,
                RightEndpointId: null,
                "OneWayLeftToRight",
                "Checksum")
        ],
        JobDefinitionName: "backup");

    private static IReadOnlyList<RunPreparationFolderPairDto> BuildFolderPairRequests(
        string? singlePairId,
        string? compareMode)
    {
        var photos = new RunPreparationFolderPairDto(
            "photos",
            "Photos",
            IsEnabled: true,
            @"D:\Photos",
            @"H:\Photos",
            LeftEndpointId: null,
            RightEndpointId: null,
            "OneWayLeftToRight",
            compareMode ?? "Checksum");
        var docs = new RunPreparationFolderPairDto(
            "docs",
            "Docs",
            IsEnabled: true,
            @"D:\Docs",
            @"H:\Docs",
            LeftEndpointId: null,
            RightEndpointId: null,
            "OneWayLeftToRight",
            compareMode ?? "Fast");

        return singlePairId switch
        {
            "photos" => [photos],
            "docs" => [docs],
            _ => [photos, docs]
        };
    }

    private static WizardWorkspaceOptions Workspace() =>
        new(
            @"C:\Jobs",
            @"C:\Scratch",
            EndpointJobRootMap.FromDictionary(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["firebird"] = @"C:\FirebirdEndpointJobs",
                ["aegis"] = @"C:\AegisEndpointJobs"
            }));

    // Records endpoint run preparation worker interactions so the test can assert what was sent.
    private sealed class RecordingEndpointRunPreparationWorker(DateTimeOffset now) : IEndpointRunPreparationWorker
    {
        private readonly object _gate = new();
        private readonly Dictionary<(string FolderPairId, EndpointSide Side), IReadOnlyList<ManifestFileEntry>> _entries =
            new();

        public List<EndpointRunPreparationRequest> Requests { get; } = [];
        public Dictionary<string, ManifestDocument> ManifestsByPath { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Func<EndpointRunPreparationRequest, EndpointFailureClassification?>? Failure { get; set; }
        public bool BlockRightEndpoint { get; set; }
        public string? BlockFolderPairId { get; set; }
        public EndpointSide? BlockSide { get; set; }
        public string? HoldFolderPairId { get; set; }
        public EndpointSide? HoldSide { get; set; }
        public string? PartialProgressBeforeBlockFolderPairId { get; set; }
        public EndpointSide? PartialProgressBeforeBlockSide { get; set; }
        public long PartialFilesDiscovered { get; set; }
        public long PartialBytesProcessed { get; set; }
        public long? PartialBytesExpected { get; set; }
        public TaskCompletionSource RightEndpointRunning { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource BlockedRootRunning { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource HeldRootRunning { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseHeldRoot { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void SetEntries(
            string folderPairId,
            EndpointSide side,
            params ManifestFileEntry[] entries) =>
            _entries[(folderPairId, side)] = entries;

        public IReadOnlyList<EndpointRunPreparationRequest> SnapshotRequests()
        {
            lock (_gate)
            {
                return Requests.ToArray();
            }
        }

        public ManifestDocument ReadManifest(string sourcePath)
        {
            lock (_gate)
            {
                return ManifestsByPath[sourcePath];
            }
        }

        public async Task<EndpointPreparationResult> PrepareAsync(
            EndpointRunPreparationRequest request,
            IProgress<EndpointPreparationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                Requests.Add(request);
            }

            progress?.Report(new EndpointPreparationProgress(
                request.OperationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Running,
                request.Roots.Count,
                0,
                0,
                now,
                now));

            if (request.Side == EndpointSide.Right && BlockRightEndpoint)
            {
                RightEndpointRunning.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            if (request.Side == BlockSide &&
                request.Roots.Any(root => string.Equals(root.FolderPairId, BlockFolderPairId, StringComparison.Ordinal)))
            {
                if (request.Side == PartialProgressBeforeBlockSide &&
                    request.Roots.Any(root => string.Equals(root.FolderPairId, PartialProgressBeforeBlockFolderPairId, StringComparison.Ordinal)))
                {
                    progress?.Report(new EndpointPreparationProgress(
                        request.OperationId,
                        request.EndpointId,
                        request.Side,
                        EndpointOperationStatus.Running,
                        PartialFilesDiscovered,
                        0,
                        PartialBytesProcessed,
                        now,
                        now,
                        BytesDiscovered: PartialBytesExpected));
                }

                BlockedRootRunning.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            if (request.Side == HoldSide &&
                request.Roots.Any(root => string.Equals(root.FolderPairId, HoldFolderPairId, StringComparison.Ordinal)))
            {
                HeldRootRunning.TrySetResult();
                await ReleaseHeldRoot.Task.WaitAsync(cancellationToken);
            }

            if (Failure?.Invoke(request) is { } failure)
            {
                return new EndpointPreparationResult(
                    request.OperationId,
                    request.EndpointId,
                    request.Side,
                    EndpointOperationStatus.Failed,
                    [],
                    failure);
            }

            var manifests = request.Roots.Select(root =>
            {
                var manifest = BuildManifest(request, root);
                lock (_gate)
                {
                    ManifestsByPath[root.ManifestPath] = manifest;
                }

                return new EndpointManifestResult(
                    request.OperationId,
                    request.EndpointId,
                    request.Side,
                    root.FolderPairId,
                    root.RootPath,
                    root.ManifestPath,
                    FileCount: manifest.Entries.Count,
                    ErrorCount: 0,
                    TotalBytes: manifest.Entries.Sum(e => e.SizeBytes),
                    CompletedAt: now);
            }).ToArray();

            progress?.Report(new EndpointPreparationProgress(
                request.OperationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Succeeded,
                manifests.Length,
                manifests.Length,
                manifests.Sum(m => m.TotalBytes),
                now,
                now));

            return new EndpointPreparationResult(
                request.OperationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Succeeded,
                manifests);
        }

        private ManifestDocument BuildManifest(
            EndpointRunPreparationRequest request,
            EndpointPreparationRoot root)
        {
            var entries = _entries.TryGetValue((root.FolderPairId, request.Side), out var configured)
                ? configured
                : DefaultEntries(root.FolderPairId, request.Side);
            var hashPaths = root.HashRelativePaths is null
                ? null
                : new HashSet<string>(root.HashRelativePaths, StringComparer.OrdinalIgnoreCase);

            var written = entries
                .Select(entry =>
                {
                    var shouldHash = request.Hash || hashPaths?.Contains(entry.RelativePath.Value) == true;
                    return shouldHash
                        ? entry
                        : entry with { Checksum = null, ChecksumAlgorithm = null };
                })
                .ToArray();

            return new ManifestDocument(
                new ManifestHeader
                {
                    RunId = request.OperationId.Value,
                    FolderPairId = root.FolderPairId,
                    RootPath = root.RootPath,
                    ScannedAt = now
                },
                written,
                [],
                new ManifestFooter
                {
                    TotalFiles = written.Length,
                    TotalDirectories = root.IncludeDirectories ? 0 : null,
                    TotalErrors = 0,
                    CompletedAt = now
                });
        }

        private static IReadOnlyList<ManifestFileEntry> DefaultEntries(
            string folderPairId,
            EndpointSide side) =>
            side == EndpointSide.Left
                ? [Entry(folderPairId + ".txt", 10, Now, "abc")]
                : [];
    }

    private static ManifestFileEntry Entry(
        string relativePath,
        long sizeBytes,
        DateTimeOffset lastModifiedUtc,
        string checksum) =>
        new()
        {
            RelativePath = RelativeFilePath.Parse(relativePath),
            SizeBytes = sizeBytes,
            LastModifiedUtc = lastModifiedUtc,
            Checksum = checksum,
            ChecksumAlgorithm = "SHA-256"
        };

    // Supplies deterministic manifest importer state for run preparation director.
    private sealed class DeterministicManifestImporter : IEndpointManifestImporter
    {
        public string? InvalidFolderPairId { get; set; }
        public IManifestReader Reader { get; set; } = null!;

        public async Task<EndpointManifestImportResult> ImportManifestAsync(
            EndpointManifestResult manifest,
            CancellationToken cancellationToken = default)
        {
            if (string.Equals(manifest.FolderPairId, InvalidFolderPairId, StringComparison.Ordinal))
                throw new InvalidDataException("bad manifest");

            var document = await Reader.ReadAsync(manifest.ManifestPath, cancellationToken);
            var proved = document.Entries.Where(entry => entry.Checksum is not null).ToArray();
            return new EndpointManifestImportResult(
                manifest.OperationId,
                manifest.EndpointId,
                manifest.Side,
                manifest.FolderPairId,
                manifest.ManifestPath,
                manifest.ManifestPath,
                manifest.FileCount,
                manifest.ErrorCount,
                manifest.TotalBytes)
            {
                ProvenFiles = proved.Length,
                ProvenBytes = proved.Sum(entry => entry.SizeBytes)
            };
        }
    }

    // Supplies repeatable worker manifest input without opening production data.
    private sealed class WorkerManifestReader(RecordingEndpointRunPreparationWorker worker) : IManifestReader
    {
        public Task<ManifestDocument> ReadAsync(
            string sourcePath,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(worker.ReadManifest(sourcePath));
    }

    // Supplies repeatable generated manifest input without opening production data.
    private sealed class GeneratedManifestReader : IManifestReader
    {
        public Task<ManifestDocument> ReadAsync(
            string sourcePath,
            CancellationToken cancellationToken = default)
        {
            var file = Path.GetFileName(sourcePath);
            var parts = file.Split('-', 2);
            var pairId = parts[0];
            var side = parts[1].StartsWith("Left", StringComparison.Ordinal) ? EndpointSide.Left : EndpointSide.Right;
            var root = (pairId, side) switch
            {
                ("photos", EndpointSide.Left) => @"D:\Photos",
                ("photos", EndpointSide.Right) => @"H:\Photos",
                ("docs", EndpointSide.Left) => @"D:\Docs",
                ("docs", EndpointSide.Right) => @"H:\Docs",
                _ => throw new InvalidDataException(sourcePath)
            };
            var entries = side == EndpointSide.Left
                ? new[]
                {
                    new ManifestFileEntry
                    {
                        RelativePath = RelativeFilePath.Parse(pairId + ".txt"),
                        SizeBytes = 10,
                        LastModifiedUtc = Now,
                        Checksum = "abc",
                        ChecksumAlgorithm = "SHA-256"
                    }
                }
                : [];

            return Task.FromResult(new ManifestDocument(
                new ManifestHeader
                {
                    RunId = Guid.NewGuid().ToString("N"),
                    FolderPairId = pairId,
                    RootPath = root,
                    ScannedAt = Now
                },
                entries,
                [],
                new ManifestFooter
                {
                    TotalFiles = entries.Length,
                    TotalErrors = 0,
                    CompletedAt = Now
                }));
        }
    }

    // Records plan writer interactions so the test can assert what was sent.
    private sealed class RecordingPlanWriter : ISyncPlanWriter
    {
        private readonly object _gate = new();

        public List<(SyncPlan Plan, string OutputPath)> Writes { get; } = [];
        public bool BlockWrites { get; init; }
        public TaskCompletionSource WriteStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseWrites { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<(SyncPlan Plan, string OutputPath)> SnapshotWrites()
        {
            lock (_gate)
            {
                return Writes.ToArray();
            }
        }

        public async Task WriteAsync(
            SyncPlan plan,
            string outputPath,
            CancellationToken cancellationToken = default)
        {
            WriteStarted.TrySetResult();
            if (BlockWrites)
                await ReleaseWrites.Task.WaitAsync(cancellationToken);

            lock (_gate)
            {
                Writes.Add((plan, outputPath));
            }
        }
    }

    // Provides a controllable plan reader so the test can exercise its caller in isolation.
    private sealed class StubPlanReader : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    // Provides a controllable profile repository so the test can exercise its caller in isolation.
    private sealed class StubProfileRepository : IProfileRepository
    {
        public Task<SyncProfile> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task WriteAsync(
            SyncProfile profile,
            string outputPath,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    // Supplies capture progress state for run preparation director.
    private sealed class CaptureProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private static async Task WaitForAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        while (!condition())
        {
            linked.Token.ThrowIfCancellationRequested();
            await Task.Delay(10, linked.Token);
        }
    }
}
