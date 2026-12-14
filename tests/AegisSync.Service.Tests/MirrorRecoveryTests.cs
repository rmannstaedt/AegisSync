namespace AegisSync.Service.Tests;

// Exercises interrupted Mirror operations against retained endpoint artifacts.
public sealed class MirrorRecoveryTests
{
    [Theory]
    [InlineData(EndpointSide.Right, false)]
    [InlineData(EndpointSide.Right, true)]
    [InlineData(EndpointSide.Left, false)]
    [InlineData(EndpointSide.Left, true)]
    public async Task RecoveredMirrorRequest_SettlesHeldFileWithoutRemovingAReplacement(
        EndpointSide destinationSide, bool replacementAppeared)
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
        var hashCalculator = new StreamingSha256HashCalculator();
        var store = new JsonEndpointWorkArtifactStore();
        var trust = new HmacEndpointWorkTrustService("mirror-test", destination.Value, "test",
            Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(original, "approved mirror removal", ct);
        var proof = new VerifiedFile(Assert.IsType<FileObjectIdentity>(fs.TryGetFileIdentity(original)),
            Assert.IsType<FileMetadataSnapshot>(fs.TryGetMetadata(original)));
        var hash = await hashCalculator.ComputeAsync(original, ct);
        var item = new EndpointWorkItem
        {
            ActionId = "act-0001", RelativePath = relativePath, MirrorAction = SyncActionType.Delete,
            SourceSide = destinationSide.Opposite(), DestinationSide = destinationSide,
            ExpectedDestinationSizeBytes = proof.Metadata.SizeBytes,
            ExpectedDestinationLastModifiedUtc = proof.Metadata.LastModifiedUtc,
            ExpectedChecksum = hash.Hash, ExpectedChecksumAlgorithm = hash.AlgorithmName
        };
        var request = trust.Sign(new EndpointWorkRequest
        {
            RunId = runId, OperationId = operation, EndpointId = destination,
            OrchestratorId = OrchestratorIdentity.Parse("mirror-test"),
            SourceEndpointId = source, DestinationEndpointId = destination,
            OperationKind = EndpointOperationKind.MirrorDestinationApply,
            RootPath = destinationRoot, Items = [item], RequestedAt = clock.UtcNow
        });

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
            Assert.Equal(hash.Hash, Assert.Single(result.Items!).ActualChecksum);
        }
    }
}
