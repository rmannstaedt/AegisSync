namespace AegisSync.Application;

// Finds the latest verified shared versions of files that differ in Review.
public sealed class OneWayReviewHistory(IReviewHistoryStore jobs, IFileSystem fileSystem)
{
    // A generation can become visible just before the run publishes its reports.
    // A later discrepancy revokes its use as deletion evidence without rolling it back.
    internal async Task<JobMetadata?> ReadVerifiedSettlementAsync(TwoWaySnapshot head, CancellationToken ct)
    {
        if (head.Metadata.SettlementRunId is not { } run)
            return null;
        try
        {
            var job = await jobs.LoadJobAsync(run, ct);
            var metadata = job.Metadata;
            if (metadata.Status != JobStatus.Completed || metadata.RunId != run ||
                metadata.Owner != JobOwner.Orchestrator || metadata.PendingCompletion is not null ||
                metadata.SettlementEvidence != head.Metadata.SettlementEvidence ||
                job.Plan.SyncMode != SyncMode.TwoWay || job.Plan.TwoWayReview is null ||
                job.Plan.RunIdCandidate != run || !MatchesPair(job, head.Metadata.Binding) ||
                job.Plan.GeneratedAt > metadata.CreatedAt || metadata.ExecutionDispatchProof is not { } dispatch ||
                dispatch.CreatedAt > metadata.CreatedAt || PlanExecutionAdmission.CheckRevision(job.Plan, dispatch.PlanRevision) is not null)
                return null;

            // Both bounds in job.json can shift together. Trust the interval only
            // when the publication and the actual finalizations place it in time.
            var report = await jobs.ReadPublishedReportAsync(job, ct);
            if (report is not { Actions: not null, Summary: not null, CompletionRevision: not null } ||
                report.BaselineGeneration != head.Metadata.Id || report.SyncMode != SyncMode.TwoWay ||
                report.CompareMode != job.Plan.CompareMode || report.LeftRoot != job.Plan.LeftRoot ||
                report.RightRoot != job.Plan.RightRoot || !HistoricalWriteOrder.Corroborates(metadata, report, ct))
                return null;

            TwoWayBaselineBuilder.RequireVerifiedResults(job, report, ct);
            return CompletionEvidence.MatchesSettlement(head.Metadata, job, report, ct) ? metadata : null;
        }
        catch (Exception ex) when (IsUnavailable(ex) || ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal async Task<TwoWaySnapshot> WithEvidenceAsync(
        TwoWaySnapshot snapshot, JobMetadata? settlement, EndpointPathNamespaces endpointPaths, CancellationToken ct)
    {
        var binding = snapshot.Metadata.Binding;
        var comparison = new TwoWayComparison(snapshot.Metadata);
        var leftFiles = snapshot.Left.Entries.ToDictionary(file => file.RelativePath);
        var rightFiles = snapshot.Right.Entries.ToDictionary(file => file.RelativePath);
        var leftRoot = snapshot.Left.Header.ObservedRoot;
        var rightRoot = snapshot.Right.Header.ObservedRoot;
        var remaining = leftFiles.Keys.Union(rightFiles.Keys).Where(path =>
        {
            var left = leftFiles.GetValueOrDefault(path);
            var right = rightFiles.GetValueOrDefault(path);
            if (left is not null && right is not null)
                return !comparison.Matches(left, right);
            var present = (left ?? right)!;
            return present.Status == FileStatus.Ok;
        }).ToHashSet();
        if (remaining.Count == 0)
            return snapshot;

        var roots = new Lazy<(string Left, string Right)>(() =>
            (fileSystem.ResolveStorageLocation(binding.LeftPath).CanonicalPath,
             fileSystem.ResolveStorageLocation(binding.RightPath).CanonicalPath));
        var gaps = new HashSet<RelativeFilePath>();
        var proofs = new List<OneWayCopyProof>();
        try
        {
            var history = await jobs.ReadReviewHistoryAsync(new(binding, endpointPaths, remaining), ct);
            gaps.UnionWith(history.Gaps);
            remaining.ExceptWith(gaps);
            foreach (var group in HistoricalWriteOrder.NewestFirst(history.Runs, settlement, ct))
            {
                if (remaining.Count == 0) break;
                var candidates = new Dictionary<RelativeFilePath, OneWayCopyProof?>();
                foreach (var (summary, otherWrites) in group)
                {
                    ct.ThrowIfCancellationRequested();
                    if (otherWrites is not null)
                    {
                        foreach (var path in otherWrites)
                            if (remaining.Contains(path)) candidates[path] = null;
                        continue;
                    }
                    var job = await ReadBoundJobAsync(summary, binding, ct);
                    if (job is null) continue;
                    var writes = HistoricalWritePaths.ForDifferences(job.Plan, endpointPaths,
                        WriteScope.ConfirmedPaths, remaining, ct).ToArray();
                    if (writes.Length == 0) continue;

                    var overlapsSettlement = settlement is not null && summary.CreatedAt <= settlement.LastUpdatedAt;
                    var byId = overlapsSettlement ? null : await ReadProofsAsync(job, roots, ct);
                    foreach (var (action, path, canProve) in writes)
                    {
                        ct.ThrowIfCancellationRequested();
                        // A second potential writer makes just this path uncertain.
                        var proof = !canProve || byId is null || candidates.ContainsKey(path) ? null :
                            TryGetProof(job, action, byId[action.ActionId], leftRoot, rightRoot);
                        candidates[path] = proof;
                    }
                }

                foreach (var (path, proof) in candidates)
                {
                    remaining.Remove(path);
                    if (proof is not null && (proof.SameFolders || leftFiles.ContainsKey(path) && rightFiles.ContainsKey(path)))
                        proofs.Add(proof);
                    else
                        gaps.Add(path);
                }
            }
        }
        catch (Exception ex) when (IsUnavailable(ex))
        {
            gaps.UnionWith(remaining);
        }

        return snapshot with
        {
            PriorOneWayCopies = proofs.Count == 0 ? null : proofs.OrderBy(proof => proof.Path, StringComparer.OrdinalIgnoreCase).ToArray(),
            IncompleteHistoryPaths = gaps.Count == 0 ? null : gaps.Order().Select(path => path.Value).ToArray()
        };
    }

    private async Task<JobHandle?> ReadBoundJobAsync(JobSummary summary, TwoWayPairBinding binding, CancellationToken ct)
    {
        var metadata = await jobs.ReadMetadataAsync(summary.RunId, ct);
        if (metadata.RunId != summary.RunId || metadata.Owner != summary.Owner ||
            metadata.JobDefinitionId != summary.JobDefinitionId || metadata.FolderPairId != summary.FolderPairId ||
            metadata.CreatedAt != summary.CreatedAt || metadata.LastUpdatedAt != summary.LastUpdatedAt)
            throw new InvalidDataException("A historical job changed during Review.");

        var job = await jobs.LoadJobAsync(summary.RunId, ct);
        if (!MatchesPair(job, binding) || job.Plan.RunIdCandidate != summary.RunId ||
            job.Metadata.RunId != summary.RunId || job.Metadata.Owner != summary.Owner ||
            job.Metadata.CreatedAt != summary.CreatedAt || job.Metadata.LastUpdatedAt != summary.LastUpdatedAt)
            throw new InvalidDataException("A historical plan no longer matches its job.");

        if (metadata.RejectedBeforeDispatch && job.Metadata.RejectedBeforeDispatch &&
            HistoricalWriteScope.ConfirmedRefusal(job.Metadata, job.Plan, await jobs.ReadPublishedReportAsync(job, ct), ct))
            return null;

        // Validate before filtering. A removed action or an altered approval
        // must never let an earlier copy become the latest write.
        if (PlanExecutionAdmission.CheckRevision(job.Plan, job.Metadata.ExecutionDispatchProof?.PlanRevision) is not null)
            throw new InvalidDataException("A historical plan no longer matches its dispatch revision.");
        return job;
    }

    private static bool MatchesPair(JobHandle job, TwoWayPairBinding binding) =>
        job.Metadata.JobDefinitionId == binding.JobDefinitionId && job.Metadata.FolderPairId == binding.FolderPairId &&
        job.Plan.JobDefinitionId == binding.JobDefinitionId && job.Plan.ReviewedFolderPairId == binding.FolderPairId &&
        HistoricalWriteScope.SameOrigins(job.Plan, binding);

    private async Task<ILookup<string, ActionReportEntry>?> ReadProofsAsync(JobHandle job,
        Lazy<(string Left, string Right)> roots, CancellationToken ct)
    {
        var plan = job.Plan;
        if (!plan.SyncMode.IsOneWay() || !JobStatuses.IsTerminal(job.Metadata.Status) ||
            job.Metadata.Status == JobStatus.Unverified)
            return null;

        try
        {
            if (!MatchesPhysicalRoots(job, roots.Value.Left, roots.Value.Right))
                return null;
            var report = await jobs.ReadPublishedReportAsync(job, ct);
            if (report is not { Actions: not null } || !HistoricalWriteOrder.Corroborates(job.Metadata, report, ct) ||
                report.SyncMode != plan.SyncMode || report.CompareMode != plan.CompareMode ||
                string.IsNullOrWhiteSpace(report.LeftRoot) || string.IsNullOrWhiteSpace(report.RightRoot) ||
                !TwoWayReviewService.PathEquals(report.LeftRoot, plan.LeftRoot) ||
                !TwoWayReviewService.PathEquals(report.RightRoot, plan.RightRoot))
                return null;
            return report.Actions.ToLookup(action => action.ActionId, StringComparer.Ordinal);
        }
        catch (Exception ex) when (IsUnavailable(ex)) { return null; }
    }

    private static bool MatchesPhysicalRoots(JobHandle job, string leftRoot, string rightRoot)
    {
        var plan = job.Plan;
        var dispatch = job.Metadata.ExecutionDispatchProof;
        if (dispatch?.PathReservation is not { } paths ||
            string.IsNullOrWhiteSpace(paths.SourceRoot) || string.IsNullOrWhiteSpace(paths.DestinationRoot) ||
            dispatch.ExecutorKind != JobExecutionDispatchProof.EndpointPreconditionedExecutorKind ||
            dispatch.SourceSide != plan.SourceSide)
            return false;

        var sourceIsLeft = plan.SourceSide == EndpointSide.Left;
        return TwoWayReviewService.PathEquals(paths.SourceRoot, sourceIsLeft ? leftRoot : rightRoot) &&
            TwoWayReviewService.PathEquals(paths.DestinationRoot, sourceIsLeft ? rightRoot : leftRoot);
    }

    private static OneWayCopyProof? TryGetProof(JobHandle job, SyncAction action, IEnumerable<ActionReportEntry> entries,
        ObservedSyncRoot? leftRoot, ObservedSyncRoot? rightRoot)
    {
        if (!PlanExecutionAdmission.IsApprovedCopy(action) || action.ExpectedSizeBytes is not >= 0)
            return null;

        var results = entries.Take(2).ToArray();
        if (results.Length != 1 || results[0] is not
            { FinalState: ActionState.Finalized, Approval: PlanActionApproval.Process, ActualChecksum: { } sha256 } result ||
            result.Type != action.Type || !string.Equals(result.RelativePath, action.RelativePath.Value, StringComparison.OrdinalIgnoreCase) ||
            !EndpointCompletionEvidence.MatchesReport(job, action, result))
            return null;

        var sameFolders = result.VerifiedCopyRoots is { } roots &&
            MatchesRoot(roots.Left, leftRoot) && MatchesRoot(roots.Right, rightRoot);
        return new(action.RelativePath.Value, job.RunId, action.ExpectedSizeBytes.Value, sha256, sameFolders, action.ExpectedLastModifiedUtc);
    }

    private static bool MatchesRoot(ObservedSyncRoot? previous, ObservedSyncRoot? current) =>
        previous is { Present: true } && current is { Present: true } &&
        !string.IsNullOrWhiteSpace(previous.DirectoryIdentity) &&
        string.Equals(previous.DirectoryIdentity, current.DirectoryIdentity, StringComparison.OrdinalIgnoreCase) &&
        EndpointSyncRoot.SameStorage(previous, current);

    private static bool IsUnavailable(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or InvalidDataException;
}
