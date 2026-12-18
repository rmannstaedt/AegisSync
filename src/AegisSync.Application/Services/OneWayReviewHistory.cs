namespace AegisSync.Application;

// Finds the latest verified shared versions of files that differ in Review.
public sealed class OneWayReviewHistory(IReviewHistoryStore jobs, IFileSystem fileSystem)
{
    // A generation can become visible just before the run publishes its reports.
    // A later discrepancy revokes its use as deletion evidence without rolling it back.
    internal async Task<bool> IsVerifiedAsync(TwoWaySnapshot head, CancellationToken ct)
    {
        if (head.Metadata.SettlementRunId is not { } run)
            return false;
        try
        {
            var job = await jobs.ReadMetadataAsync(run, ct);
            return job.Status == JobStatus.Completed && job.RunId == run &&
                job.Owner == JobOwner.Orchestrator && job.PendingCompletion is null &&
                job.SettlementEvidence == head.Metadata.SettlementEvidence &&
                (job.SettlementEvidence is null || job.CompletionRevision == head.Metadata.CompletionRevision &&
                    job.CompletionSummary == head.Metadata.CompletionSummary);
        }
        catch (Exception ex) when (IsUnavailable(ex)) { return false; }
    }

    internal async Task<TwoWaySnapshot> WithEvidenceAsync(
        TwoWaySnapshot snapshot, TwoWaySnapshot? head, CancellationToken ct)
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
            var after = await LastSettlementAsync(head, ct);
            var history = await jobs.ReadReviewHistoryAsync(ct);
            IdentifyGaps(history, binding, remaining, gaps, ct);
            remaining.ExceptWith(gaps);
            foreach (var summary in history.Jobs.Where(job => job.Owner == JobOwner.Orchestrator &&
                         job.JobDefinitionId == binding.JobDefinitionId && (job.LastUpdatedAt ?? job.CreatedAt) > after)
                         .OrderByDescending(job => job.LastUpdatedAt ?? job.CreatedAt)
                         .ThenByDescending(job => job.CreatedAt))
            {
                ct.ThrowIfCancellationRequested();
                if (remaining.Count == 0)
                    break;
                var metadata = await jobs.ReadMetadataAsync(summary.RunId, ct);
                if (metadata.FolderPairId != binding.FolderPairId)
                    continue;
                var job = await jobs.LoadJobAsync(summary.RunId, ct);
                if (!MatchesPair(job, binding))
                {
                    gaps.UnionWith(remaining);
                    break;
                }

                // Consume each path at its most recent approved write, including a failed attempt.
                var writes = job.Plan.Actions.Where(action => PlanExecutionAdmission.IsApprovedWrite(action) &&
                    remaining.Contains(action.RelativePath)).ToArray();
                if (writes.Length == 0)
                    continue;
                var byId = await ReadProofsAsync(job, roots, ct);
                foreach (var action in writes)
                {
                    remaining.Remove(action.RelativePath);
                    if (byId is not null &&
                        TryGetProof(job, action, byId[action.ActionId], leftRoot, rightRoot) is { } proof &&
                        (proof.SameFolders || leftFiles.ContainsKey(action.RelativePath) && rightFiles.ContainsKey(action.RelativePath)))
                        proofs.Add(proof);
                    else
                        gaps.Add(action.RelativePath);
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

    // There is no trustworthy timestamp for a missing summary. A surviving plan
    // can disprove a write to an unrelated file, but cannot supply a copy proof.
    private static void IdentifyGaps(ReviewHistoryIndex history, TwoWayPairBinding binding,
        HashSet<RelativeFilePath> remaining, HashSet<RelativeFilePath> gaps, CancellationToken ct)
    {
        foreach (var plan in history.MissingSummaries)
        {
            ct.ThrowIfCancellationRequested();
            if (plan is null)
            {
                gaps.UnionWith(remaining);
                break;
            }
            if (!string.IsNullOrWhiteSpace(plan.JobDefinitionId) && plan.JobDefinitionId != binding.JobDefinitionId ||
                !string.IsNullOrWhiteSpace(plan.ReviewedFolderPairId) && plan.ReviewedFolderPairId != binding.FolderPairId)
                continue;
            foreach (var action in plan.Actions)
            {
                ct.ThrowIfCancellationRequested();
                if (remaining.Contains(action.RelativePath) && PlanExecutionAdmission.IsApprovedWrite(action))
                    gaps.Add(action.RelativePath);
            }
        }
    }

    private async Task<DateTimeOffset> LastSettlementAsync(TwoWaySnapshot? head, CancellationToken ct)
    {
        if (head?.Metadata.SettlementRunId is not { } settlementRun)
            return DateTimeOffset.MinValue;
        var settled = await jobs.ReadMetadataAsync(settlementRun, ct);
        if (settled.Status != JobStatus.Completed || settled.LastUpdatedAt is not { } completedAt)
            throw new InvalidDataException("The last two-way settlement cannot be dated.");
        return completedAt;
    }

    private static bool MatchesPair(JobHandle job, TwoWayPairBinding binding) =>
        job.Metadata.JobDefinitionId == binding.JobDefinitionId && job.Metadata.FolderPairId == binding.FolderPairId &&
        job.Plan.JobDefinitionId == binding.JobDefinitionId && job.Plan.ReviewedFolderPairId == binding.FolderPairId &&
        (job.Plan.EndpointPathRevision ?? "") == binding.EndpointPathRevision &&
        TwoWayReviewService.PathEquals(job.Plan.LeftRoot, binding.LeftPath) &&
        TwoWayReviewService.PathEquals(job.Plan.RightRoot, binding.RightPath);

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
            if (report is not { Actions: not null } || report.SyncMode != plan.SyncMode || report.CompareMode != plan.CompareMode ||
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
            dispatch.ExecutorKind != JobExecutionDispatchProof.EndpointPreconditionedExecutorKind ||
            dispatch.SourceSide != plan.SourceSide ||
            PlanExecutionAdmission.CheckRevision(plan, dispatch.PlanRevision) is not null)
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
