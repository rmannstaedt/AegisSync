namespace AegisSync.Service.Tests;

// Exercises interrupted Mirror operations against retained endpoint artifacts.
public sealed class MirrorRecoveryTests
{
    private sealed class MirrorClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }

    [Fact]
    public async Task ExpiredRemovalDoesNotTouchAnUnlockedFileAfterEndpointRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        var root = Directory.CreateDirectory(Path.Combine(temp.Root, "destination")).FullName;
        var jobs = Path.Combine(temp.Root, "endpoint-jobs");
        var file = Path.Combine(root, "delete.txt");
        await File.WriteAllTextAsync(file, "keep after timeout", ct);
        var clock = new MirrorClock();
        var fs = new SystemFileSystem();
        var hashes = new PreparationScanRecorder();
        var store = new JsonEndpointWorkArtifactStore();
        var destination = ManagedEndpointRoles.ForSide(EndpointSide.Left);
        var trust = new HmacEndpointWorkTrustService("mirror-test", destination.Value, "test",
            Guid.NewGuid().ToString("N"));
        var run = Guid.NewGuid().ToString("N");
        var operation = EndpointMirrorOperations.DestinationFor(run);
        var metadata = fs.TryGetMetadata(file)!;
        var item = new EndpointWorkItem
        {
            ActionId = "act-0001", RelativePath = "delete.txt", MirrorAction = SyncActionType.Delete,
            SourceSide = EndpointSide.Right, DestinationSide = EndpointSide.Left, MetadataOnlyRemoval = true,
            ExpectedDestinationSizeBytes = metadata.SizeBytes,
            ExpectedDestinationLastModifiedUtc = metadata.LastModifiedUtc
        };
        var request = trust.Sign(new EndpointWorkRequest
        {
            RunId = run, OperationId = operation, EndpointId = destination,
            OrchestratorId = OrchestratorIdentity.Parse("mirror-test"),
            SourceEndpointId = ManagedEndpointRoles.ForSide(EndpointSide.Right), DestinationEndpointId = destination,
            OperationKind = EndpointOperationKind.MirrorDestinationApply,
            RootPath = root, Items = [item], RequestedAt = clock.UtcNow
        });
        await store.WriteRequestAsync(request,
            Path.Combine(EndpointJobLayout.Incoming(jobs), EndpointJobLayout.EndpointWorkRequestFileName(operation.Value)), ct);
        EndpointWorkService Worker() => new(fs, hashes,
            new ScanService(new FileSystemReader(), hashes, new JsonlManifestWriter(), clock), store, trust, clock,
            new EndpointWorkServiceOptions { StagingRoots = new DestinationStagingRoots(Path.Combine(temp.Root, "stage")) });
        var policy = UnrestrictedEndpointPathPolicy.Instance;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var waiting = await Worker().ProcessOneAsync(jobs, destination, policy, ct);
            Assert.Equal(EndpointOperationStatus.Running, waiting?.Status);
        }
        clock.UtcNow = clock.UtcNow.AddMonths(6);
        var restarted = Worker();
        var outcome = await restarted.ProcessOneAsync(jobs, destination, policy, ct);
        Assert.Equal(EndpointOperationStatus.Failed, outcome?.Status);
        Assert.Null(await restarted.ProcessOneAsync(jobs, destination, policy, ct));
        var saved = await store.TryReadItemStateAsync(
            EndpointJobLayout.EndpointWorkItemStatePath(jobs, operation.Value, item.ActionId), ct);
        Assert.Equal(EndpointFailureKind.FileLocked, saved?.LastFailureKind);
        Assert.Equal("keep after timeout", await File.ReadAllTextAsync(file, ct));
    }

    [Theory]
    [InlineData(EndpointSide.Right, false, false)]
    [InlineData(EndpointSide.Right, true, false)]
    [InlineData(EndpointSide.Left, false, false)]
    [InlineData(EndpointSide.Left, true, false)]
    [InlineData(EndpointSide.Right, false, true)]
    [InlineData(EndpointSide.Left, true, true)]
    public async Task RecoveredMirrorRequest_SettlesHeldFileWithoutRemovingAReplacement(
        EndpointSide destinationSide, bool replacementAppeared, bool metadataOnly)
    {
        var ct = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        var destinationRoot = Directory.CreateDirectory(Path.Combine(temp.Root, "destination")).FullName;
        var destination = ManagedEndpointRoles.ForSide(destinationSide);
        var source = ManagedEndpointRoles.ForSide(destinationSide.Opposite());
        var jobs = Path.Combine(temp.Root, "endpoint-jobs");
        var stage = Path.Combine(temp.Root, "stage");
        var slot = Guid.NewGuid().ToString("N");
        var runId = Guid.NewGuid().ToString("N");
        var relativePath = $"AegisSync-Mirror-Recovery-Test-{slot}.txt";
        var original = Path.Combine(destinationRoot, relativePath);
        var held = Path.Combine(stage, "mirror-removals", runId, slot, relativePath);
        var operation = EndpointMirrorOperations.DestinationFor(runId);
        var clock = new SystemClock();
        var fs = new SystemFileSystem();
        var hashCalculator = new PreparationScanRecorder();
        var store = new JsonEndpointWorkArtifactStore();
        var trust = new HmacEndpointWorkTrustService("mirror-test", destination.Value, "test",
            Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(original, "approved mirror removal", ct);
        var proof = new VerifiedFile(Assert.IsType<FileObjectIdentity>(fs.TryGetFileIdentity(original)),
            Assert.IsType<FileMetadataSnapshot>(fs.TryGetMetadata(original)));
        var hash = metadataOnly ? null : (await hashCalculator.ComputeAsync(original, ct)).Hash;
        var checkpoint = hashCalculator.Checkpoint();
        var item = new EndpointWorkItem
        {
            ActionId = "act-0001", RelativePath = relativePath, MirrorAction = SyncActionType.Delete,
            SourceSide = destinationSide.Opposite(), DestinationSide = destinationSide,
            ExpectedDestinationSizeBytes = proof.Metadata.SizeBytes,
            ExpectedDestinationLastModifiedUtc = proof.Metadata.LastModifiedUtc,
            ExpectedChecksum = hash, MetadataOnlyRemoval = metadataOnly
        };
        var request = trust.Sign(new EndpointWorkRequest
        {
            RunId = runId, OperationId = operation, EndpointId = destination,
            OrchestratorId = OrchestratorIdentity.Parse("mirror-test"),
            SourceEndpointId = source, DestinationEndpointId = destination,
            OperationKind = EndpointOperationKind.MirrorDestinationApply,
            RootPath = destinationRoot, Items = [item], RequestedAt = clock.UtcNow
        });

        Assert.False(trust.Validate(request with { Items = [item with { MetadataOnlyRemoval = !metadataOnly }] }).IsAuthorized);
        // Emulate a process stop after the rename and before the worker records the holding phase.
        await store.WriteRequestAsync(request,
            Path.Combine(EndpointJobLayout.Working(jobs), EndpointJobLayout.EndpointWorkRequestFileName(operation.Value)), ct);
        await store.WriteMirrorIntentAsync(
            new EndpointMirrorIntent(request.Authorization!.Signature, item.ActionId, original, proof.Identity, slot, held),
            EndpointJobLayout.EndpointWorkItemStatePath(jobs, operation.Value, item.ActionId) + ".mirror-intent", ct);
        fs.EnsureEndpointPayloadDirectory(held);
        fs.MoveVerifiedMirrorFile(original, held, proof);
        if (replacementAppeared)
            await File.WriteAllTextAsync(original, "replacement file", ct);

        var recovery = new EndpointWorkRecoveryService(fs, store, clock);
        await recovery.RecoverAsync(jobs, destination, ct);
        var worker = new EndpointWorkService(fs, hashCalculator,
            new ScanService(new FileSystemReader(), hashCalculator, new JsonlManifestWriter(), clock),
            store, trust, clock, new EndpointWorkServiceOptions { StagingRoots = new DestinationStagingRoots(stage) });
        var outcome = await worker.ProcessOneAsync(jobs, destination, UnrestrictedEndpointPathPolicy.Instance, ct);
        Assert.NotNull(outcome);
        Assert.Equal(metadataOnly ? 0 : 1, hashCalculator.Since(checkpoint).Length);
        if (replacementAppeared)
        {
            Assert.Equal(EndpointOperationStatus.Rejected, outcome.Status);
            Assert.Equal("replacement file", await File.ReadAllTextAsync(original, ct));
            Assert.Equal("approved mirror removal", await File.ReadAllTextAsync(held, ct));
        }
        else
        {
            Assert.Equal(EndpointOperationStatus.Succeeded, outcome.Status);
            Assert.False(File.Exists(original));
            Assert.False(File.Exists(held));
            var result = await store.ReadResultAsync(EndpointJobLayout.CompletedEndpointWorkResultPath(jobs, operation.Value), ct);
            Assert.Equal(hash, Assert.Single(result.Items!).ActualChecksum);
        }
    }
}
