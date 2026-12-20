namespace AegisSync.Application;

// Verifies root identities and coordinates durable publication of the two-way baseline.
public sealed class TwoWayRunVerification(
    ITwoWayBaselineStore store, IEndpointRunPreparationWorker worker, IEndpointManifestImporter importer,
    WizardWorkspaceOptions workspace, IFileSystem fileSystem, CreatedRootEvidence? creations = null)
{
    public async Task<TwoWaySnapshot> ConfirmRootsAsync(JobHandle job, CancellationToken ct, EndpointPublicationGuard publication)
    {
        var snapshot = await store.ReadReviewAsync(job.Plan.TwoWayReview!.SnapshotId, ct);
        CheckArtifactRootOverlap(job.Plan);
        var observations = await ObserveRootsAsync(job, snapshot, settling: false, publication, ct);
        if (observations[0] != snapshot.Left.Header.ObservedRoot ||
            observations[1] != snapshot.Right.Header.ObservedRoot)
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

    public async Task<string> StageVerifiedSettlementAsync(JobHandle job, RunReport report, CancellationToken ct,
        EndpointPublicationGuard? publication = null) =>
        await StageVerifiedSettlementAsync(job, report, CompletionEvidence.Snapshot(job, report, ct), ct, publication);

    internal async Task<string> StageVerifiedSettlementAsync(JobHandle job, RunReport report, string evidence,
        CancellationToken ct, EndpointPublicationGuard? publication)
    {
        TwoWayBaselineBuilder.RequireVerifiedResults(job, report, ct);
        var generation = PlanRevision.GroupChildRunId(job.RunId, index: 0);
        var captured = await store.ReadReviewAsync(job.Plan.TwoWayReview!.SnapshotId, ct);
        var current = await store.ReadCurrentAsync(captured.Metadata.Binding, ct);
        if (current?.Metadata.Id != captured.Metadata.PreviousGeneration)
            throw new InvalidDataException("The baseline changed before verified settlement. Select Refresh in Review.");
        if (await store.FindSettlementAsync(generation, ct) is { } saved)
        {
            CheckSettlementIdentity(job, generation, captured, saved, evidence);
            return generation;
        }

        if (publication?.Expired == true)
            throw new InvalidDataException("Recovery expired before a verified settlement was saved. The previous baseline is retained.");
        captured = await BindCreatedRootsAsync(job, captured, ct);
        var roots = await ObserveRootsAsync(job, captured, settling: true, publication, ct);
        var settled = TwoWayBaselineBuilder.Build(captured, job.Plan, report, generation, roots[0], roots[1], ct);
        settled = settled with { Metadata = settled.Metadata with { SnapshotRevision = evidence, RequiresFreshChoices = false } };
        await store.SaveSettlementAsync(settled, ct);
        return generation;
    }

    internal async Task PublishSettlementAsync(JobHandle job, JobCompletion intent, CancellationToken ct)
    {
        if (intent.Status != JobStatus.Completed || intent.BaselineGeneration is not { } generation ||
            intent.SnapshotRevision is not { } evidence || intent.Summary is null || intent.EvidenceRevision is null ||
            job.Plan.TwoWayReview is null)
            throw new InvalidDataException("A verified settlement requires the original completion evidence.");
        var captured = await store.ReadReviewAsync(job.Plan.TwoWayReview!.SnapshotId, ct);
        var settled = await store.FindSettlementAsync(generation, ct)
            ?? throw new InvalidDataException("The verified settlement evidence is missing.");
        CheckSettlementIdentity(job, generation, captured, settled, evidence);
        var published = settled.Metadata with
        {
            CompletionRevision = intent.Revision, CompletionSummary = intent.Summary,
            SettlementEvidence = intent.EvidenceRevision
        };
        await store.PublishAsync(settled with { Metadata = published }, ct);
    }

    private static void CheckSettlementIdentity(JobHandle job, string id, TwoWaySnapshot captured,
        TwoWaySnapshot settled, string evidence)
    {
        if (id != PlanRevision.GroupChildRunId(job.RunId, 0) || settled.Metadata.SnapshotRevision != evidence ||
            settled.Metadata.Id != id || settled.Metadata.SettlementRunId != job.RunId ||
            settled.Metadata.Binding != captured.Metadata.Binding ||
            settled.Metadata.PreviousGeneration != captured.Metadata.PreviousGeneration ||
            settled.Metadata.CompareMode != captured.Metadata.CompareMode ||
            settled.Metadata.ComparisonRules != captured.Metadata.ComparisonRules ||
            settled.Metadata.SelectiveComparison != captured.Metadata.SelectiveComparison ||
            settled.Metadata.Defaults != captured.Metadata.Defaults ||
            settled.Metadata.SelectionStartedAt != captured.Metadata.SelectionStartedAt)
            throw new InvalidDataException("Stored settlement evidence does not belong to the approved run.");
    }

    private Task<ObservedSyncRoot[]> ObserveRootsAsync(JobHandle job, TwoWaySnapshot snapshot, bool settling,
        EndpointPublicationGuard? publication, CancellationToken ct) =>
        Task.WhenAll(ObserveRootAsync(job, snapshot, EndpointSide.Left, settling, publication, ct),
            ObserveRootAsync(job, snapshot, EndpointSide.Right, settling, publication, ct));

    private async Task<ObservedSyncRoot> ObserveRootAsync(
        JobHandle job, TwoWaySnapshot snapshot, EndpointSide side, bool settling,
        EndpointPublicationGuard? publication, CancellationToken ct)
    {
        var operation = TwoWayOperations.Scan(job.RunId, side, settling);
        var endpoint = ManagedEndpointRoles.ForSide(side);
        var root = TwoWayOperations.RootFor(job.Plan, side);
        var expectedOperation = PreparationRootOperation.For(operation, 0);
        // Check the configured directory and volume only. Neither probe should enumerate or hash the tree.
        var request = new EndpointRunPreparationRequest(operation, endpoint, side,
            [new(snapshot.Metadata.Binding.FolderPairId, root,
                Path.Combine(workspace.ResolveScratchFolder(), $"{operation.Value}.manifest.jsonl"), true,
                IncludeDirectories: true, TrackSyncRoot: true, ObserveRootOnly: true)], Hash: false)
        {
            ExecutionRunId = job.RunId,
            Publication = publication
        };
        publication?.RequireOpen();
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
        if (document.Header.ObservedRoot is not { } observed || !document.Header.RootObservationOnly ||
            (result.Manifests[0].ReviewedRootPath ?? document.Header.RootPath) != root ||
            document.Errors.Count != 0 || document.Entries.Count != 0 || document.Directories.Count != 0 ||
            document.Footer.TotalFiles != 0 || document.Footer.TotalErrors != 0 || document.Footer.TotalDirectories != 0)
            throw new InvalidDataException($"The {side} endpoint could not verify the configured root and its storage.");
        return observed;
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
