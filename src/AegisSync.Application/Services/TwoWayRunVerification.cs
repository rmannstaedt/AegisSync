namespace AegisSync.Application;

// Proves both endpoint roots before dispatch and compares the verified result with the approved effects.
public sealed class TwoWayRunVerification(
    ITwoWayBaselineStore store, IEndpointRunPreparationWorker worker, IEndpointManifestImporter importer,
    WizardWorkspaceOptions workspace, IFileSystem fileSystem, CreatedRootEvidence? creations = null)
{
    public async Task<TwoWaySnapshot> ConfirmRootsAsync(JobHandle job, CancellationToken ct)
    {
        var snapshot = await store.ReadReviewAsync(job.Plan.TwoWayReview!.SnapshotId, ct);
        CheckArtifactRootOverlap(job.Plan);
        var observations = await ObserveBothAsync(job, snapshot, settling: false, ct);
        if (observations[0].Header.ObservedRoot != snapshot.Left.Header.ObservedRoot ||
            observations[1].Header.ObservedRoot != snapshot.Right.Header.ObservedRoot)
            throw new InvalidDataException("One of the two-way roots changed after Review. Select Refresh in Review before running.");
        return snapshot;
    }

    internal async Task<TwoWaySnapshot> BindCreatedRootsAsync(JobHandle job, TwoWaySnapshot snapshot, CancellationToken ct)
    {
        foreach (var action in job.Plan.Actions.Where(a => PlanExecutionAdmission.IsApprovedWrite(a) &&
                     a.Type == SyncActionType.CreateDirectory &&
                     a.RelativePath == RelativeFilePath.ConfiguredRoot))
        {
            var left = TwoWayOperations.SourceFor(job.Plan, action) == EndpointSide.Right;
            var document = left ? snapshot.Left : snapshot.Right;
            var evidence = creations ?? throw new InvalidDataException("Root creation evidence is unavailable.");
            var created = await evidence.ReadAsync(job, action, document.Header.ObservedRoot!, ct);
            document = document with { Header = document.Header with { ObservedRoot = created } };
            snapshot = left ? snapshot with { Left = document } : snapshot with { Right = document };
        }
        return snapshot;
    }

    public async Task<string> StageVerifiedSettlementAsync(JobHandle job, CancellationToken ct)
    {
        var generation = PlanRevision.GroupChildRunId(job.RunId, index: 0);
        var captured = await store.ReadReviewAsync(job.Plan.TwoWayReview!.SnapshotId, ct);
        var current = await store.ReadCurrentAsync(captured.Metadata.Binding, ct);
        if (current?.Metadata.Id != captured.Metadata.PreviousGeneration)
            throw new InvalidDataException("The baseline changed before verified settlement. Select Refresh in Review.");
        if (await store.FindSettlementAsync(generation, ct) is { } saved)
        {
            CheckSettlementIdentity(job, generation, captured, saved);
            return generation;
        }

        captured = await BindCreatedRootsAsync(job, captured, ct);
        var observed = await ObserveBothAsync(job, captured, settling: true, ct);
        CheckExpectedResult(job.Plan, EndpointSide.Left, captured.Left, observed[0]);
        CheckExpectedResult(job.Plan, EndpointSide.Right, captured.Right, observed[1]);
        var metadata = captured.Metadata with
        {
            Id = generation, SettlementRunId = job.RunId,
            CapturedAt = observed.Max(document => document.Footer.CompletedAt)
        };
        await store.SaveSettlementAsync(new(metadata, observed[0], observed[1]), ct);
        return generation;
    }

    public async Task PublishSettlementAsync(JobHandle job, string generation, CancellationToken ct)
    {
        var captured = await store.ReadReviewAsync(job.Plan.TwoWayReview!.SnapshotId, ct);
        var settled = await store.FindSettlementAsync(generation, ct)
            ?? throw new InvalidDataException("The verified settlement evidence is missing.");
        CheckSettlementIdentity(job, generation, captured, settled);
        await store.PublishAsync(settled, ct);
    }

    private static void CheckSettlementIdentity(JobHandle job, string id, TwoWaySnapshot captured, TwoWaySnapshot settled)
    {
        if (settled.Metadata.Id != id || settled.Metadata.SettlementRunId != job.RunId ||
            settled.Metadata.Binding != captured.Metadata.Binding ||
            settled.Metadata.PreviousGeneration != captured.Metadata.PreviousGeneration ||
            settled.Metadata.CompareMode != captured.Metadata.CompareMode ||
            settled.Metadata.Defaults != captured.Metadata.Defaults)
            throw new InvalidDataException("Stored settlement evidence does not belong to the approved run.");
    }

    private Task<ManifestDocument[]> ObserveBothAsync(JobHandle job, TwoWaySnapshot snapshot, bool settling, CancellationToken ct) =>
        Task.WhenAll(ObserveSideAsync(job, snapshot, EndpointSide.Left, settling, ct),
            ObserveSideAsync(job, snapshot, EndpointSide.Right, settling, ct));

    private async Task<ManifestDocument> ObserveSideAsync(
        JobHandle job, TwoWaySnapshot snapshot, EndpointSide side, bool settling, CancellationToken ct)
    {
        var operation = TwoWayOperations.Scan(job.RunId, side, settling);
        var endpoint = ManagedEndpointRoles.ForSide(side);
        var root = TwoWayOperations.RootFor(job.Plan, side);
        var expectedOperation = PreparationRootOperation.For(operation, 0);
        var allHashes = settling && job.Plan.CompareMode == CompareMode.Checksum;
        var copyPaths = settling && !allHashes ? job.Plan.Actions.Where(action =>
                PlanExecutionAdmission.IsApprovedWrite(action) &&
                action.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite &&
                TwoWayOperations.SourceFor(job.Plan, action).Opposite() == side)
            .Select(action => action.RelativePath.Value).ToArray() : null;
        var request = new EndpointRunPreparationRequest(operation, endpoint, side,
            [new(snapshot.Metadata.Binding.FolderPairId, root,
                Path.Combine(workspace.ResolveScratchFolder(), $"{operation.Value}.manifest.jsonl"), true,
                HashRelativePaths: copyPaths, IncludeDirectories: true, TrackSyncRoot: true, ObserveRootOnly: !settling)], allHashes)
        {
            ExecutionRunId = job.RunId
        };
        var result = await worker.PrepareAsync(request, cancellationToken: ct);
        if (result.Status != EndpointOperationStatus.Succeeded)
        {
            var message = result.Failure?.Message ?? $"Could not verify the {side} two-way root.";
            if (result.Failure?.Kind == EndpointFailureKind.EndpointUnavailable)
                throw new EndpointWorkStillRunningException(message);
            throw new InvalidDataException(message);
        }
        if (result.OperationId != operation || result.EndpointId != endpoint || result.Side != side ||
            result.Manifests.Count != 1 || result.Manifests[0].OperationId != expectedOperation ||
            result.Manifests[0].FolderPairId != snapshot.Metadata.Binding.FolderPairId ||
            result.Manifests[0].EndpointId != endpoint || result.Manifests[0].Side != side)
            throw new InvalidDataException("Endpoint verification returned evidence for a different operation or pair.");

        var document = await importer.ReadVerifiedAsync(result.Manifests[0], ct);
        document = document with { Header = document.Header with { RootPath = result.Manifests[0].ReviewedRootPath ?? document.Header.RootPath } };
        if (document.Header.ObservedRoot is null || document.Header.RootPath != root || document.Errors.Count != 0 ||
            document.Footer.TotalDirectories is null || document.Header.RootObservationOnly == settling)
            throw new InvalidDataException($"The {side} endpoint could not verify the complete root and its storage.");
        return document;
    }

    private static void CheckExpectedResult(SyncPlan plan, EndpointSide side, ManifestDocument before, ManifestDocument after)
    {
        var expected = new TwoWayInventory(before, plan.CompareMode);
        var actual = new TwoWayInventory(after, plan.CompareMode);
        if (!EndpointSyncRoot.SameStorage(expected.Root, actual.Root) ||
            (expected.Root.Present && actual.Root.Present && expected.Root.DirectoryIdentity != actual.Root.DirectoryIdentity))
            throw new InvalidDataException($"The {side} root changed during the run. The verified baseline was retained.");

        var copies = new HashSet<RelativeFilePath>();
        foreach (var action in plan.Actions.Where(action => PlanExecutionAdmission.IsApprovedWrite(action) &&
                     TwoWayOperations.SourceFor(plan, action).Opposite() == side))
        {
            switch (action.Type)
            {
                case SyncActionType.Delete:
                    expected.Files.Remove(action.RelativePath);
                    break;
                case SyncActionType.CreateDirectory:
                    expected.Directories.Add(action.RelativePath);
                    break;
                case SyncActionType.RemoveEmptyDirectory:
                    expected.Directories.Remove(action.RelativePath);
                    break;
                case SyncActionType.CopyNew:
                case SyncActionType.CopyOverwrite:
                    copies.Add(action.RelativePath);
                    expected.Files[action.RelativePath] = new ManifestFileEntry
                    {
                        RelativePath = action.RelativePath, SizeBytes = action.ExpectedSizeBytes!.Value,
                        LastModifiedUtc = action.ExpectedLastModifiedUtc!.Value, Checksum = action.ExpectedChecksum,
                        ChecksumAlgorithm = action.ExpectedChecksumAlgorithm
                    };
                    break;
            }
        }

        TwoWayInventory.CheckCompatible(expected, actual);
        if (!expected.Directories.SetEquals(actual.Directories) || expected.Files.Count != actual.Files.Count ||
            expected.Files.Any(entry => !actual.Files.TryGetValue(entry.Key, out var file) ||
                !TwoWayInventory.Matches(entry.Value, file, CompareMode.Fast) ||
                ((copies.Contains(entry.Key) || plan.CompareMode == CompareMode.Checksum) &&
                 !TwoWayInventory.Matches(entry.Value, file, CompareMode.Checksum))))
            throw new InvalidDataException($"The verified {side} inventory differs from the approved result. Select Refresh in Review.");
    }

    private void CheckArtifactRootOverlap(SyncPlan plan)
    {
        var artifactRoots = workspace.EndpointJobRoots.RootsByEndpointId.Values
            .Append(workspace.JobsRoot).Append(workspace.ResolveScratchFolder())
            .Select(path => PathAllowlist.Normalize(fileSystem.ResolveStorageLocation(path).CanonicalPath)).ToArray();
        foreach (var root in new[] { plan.LeftRoot, plan.RightRoot })
        {
            var resolved = PathAllowlist.Normalize(fileSystem.ResolveStorageLocation(root).CanonicalPath);
            if (artifactRoots.Any(artifact => PathAllowlist.Contains(artifact, resolved) || PathAllowlist.Contains(resolved, artifact)))
                throw new InvalidDataException("A two-way root overlaps Orchestrator or endpoint work artifacts.");
        }
    }
}
