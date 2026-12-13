namespace AegisSync.Service.Tests;

public sealed class MirrorRecoveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveredMirrorRequest_SettlesHeldFileWithoutRemovingAReplacement(bool replacementAppeared)
    {
        var ct = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        var right = Directory.CreateDirectory(Path.Combine(temp.Root, "right")).FullName;
        var jobs = Path.Combine(temp.Root, "endpoint-jobs");
        var stage = Path.Combine(temp.Root, "stage");
        var slot = Guid.NewGuid().ToString("N");
        var runId = Guid.NewGuid().ToString("N");
        var relativePath = $"AegisSync-Mirror-Recovery-Test-{slot}.txt";
        var original = Path.Combine(right, relativePath);
        var held = Path.Combine(stage, "mirror-removals", runId, slot, relativePath);
        var operation = EndpointMirrorOperations.DestinationFor(runId);
        var clock = new SystemClock();
        var fs = new SystemFileSystem();
        var hashCalculator = new StreamingSha256HashCalculator();
        var store = new JsonEndpointWorkArtifactStore();
        var trust = new HmacEndpointWorkTrustService("mirror-test", ManagedEndpointRoles.DestinationId, "test",
            Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(original, "approved mirror removal", ct);
        var proof = new VerifiedFile(Assert.IsType<FileObjectIdentity>(fs.TryGetFileIdentity(original)),
            Assert.IsType<FileMetadataSnapshot>(fs.TryGetMetadata(original)));
        var hash = await hashCalculator.ComputeAsync(original, ct);
        var item = new EndpointWorkItem
        {
            ActionId = "act-0001", RelativePath = relativePath, MirrorAction = SyncActionType.Delete,
            SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right,
            ExpectedDestinationSizeBytes = proof.Metadata.SizeBytes,
            ExpectedDestinationLastModifiedUtc = proof.Metadata.LastModifiedUtc,
            ExpectedChecksum = hash.Hash, ExpectedChecksumAlgorithm = hash.AlgorithmName
        };
        var request = trust.Sign(new EndpointWorkRequest
        {
            RunId = runId, OperationId = operation, EndpointId = ManagedEndpointRoles.Destination,
            OrchestratorId = OrchestratorIdentity.Parse("mirror-test"),
            SourceEndpointId = ManagedEndpointRoles.Source, DestinationEndpointId = ManagedEndpointRoles.Destination,
            OperationKind = EndpointOperationKind.MirrorDestinationApply,
            RootPath = right, Items = [item], RequestedAt = clock.UtcNow
        });

        // Emulate a process stop after the rename and before AEGIS records the holding phase.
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
        await recovery.RecoverAsync(jobs, ManagedEndpointRoles.Destination, ct);
        var worker = new EndpointWorkService(fs, hashCalculator,
            new ScanService(new FileSystemReader(), hashCalculator, new JsonlManifestWriter(), clock),
            store, trust, clock, new EndpointWorkServiceOptions { DestinationStagingRoot = stage });
        var outcome = await worker.ProcessOneAsync(jobs, ManagedEndpointRoles.Destination, UnrestrictedEndpointPathPolicy.Instance, ct);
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
