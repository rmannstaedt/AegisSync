namespace AegisSync.Application;

// Finds the latest verified shared versions of files that differ in Review.
public sealed class OneWayReviewHistory(IJobStore jobs, IFileSystem fileSystem)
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

    internal async Task<OneWayCopyProof[]> ReadAsync(
        TwoWaySnapshot snapshot, TwoWaySnapshot? head, CancellationToken ct)
    {
        var binding = snapshot.Metadata.Binding;
        var comparison = new TwoWayComparison(snapshot.Metadata);
        var leftFiles = snapshot.Left.Entries.ToDictionary(file => file.RelativePath);
        var rightFiles = snapshot.Right.Entries.ToDictionary(file => file.RelativePath);
        var leftRoot = snapshot.Left.Header.ObservedRoot;
        var rightRoot = snapshot.Right.Header.ObservedRoot;
        var canCheckAbsence = leftRoot is { Present: true } && rightRoot is { Present: true };
        var remaining = leftFiles.Keys.Union(rightFiles.Keys).Where(path =>
        {
            var left = leftFiles.GetValueOrDefault(path);
            var right = rightFiles.GetValueOrDefault(path);
            if (left is not null && right is not null)
                return !comparison.Matches(left, right);
            var present = (left ?? right)!;
            return canCheckAbsence && present.Status == FileStatus.Ok;
        }).ToHashSet();
        if (remaining.Count == 0)
            return [];

        // Settlement and one-way completion are ordered by the Orchestrator's clock.
        var after = DateTimeOffset.MinValue;
        if (head?.Metadata.SettlementRunId is { } settlementRun)
        {
            try
            {
                var settled = await jobs.ReadMetadataAsync(settlementRun, ct);
                if (settled.Status != JobStatus.Completed || settled.LastUpdatedAt is not { } completedAt)
                    return [];
                after = completedAt;
            }
            catch (Exception ex) when (IsUnavailable(ex)) { return []; }
        }

        var proofs = new List<OneWayCopyProof>();
        var history = await jobs.ListJobsAsync(ct);
        (string Left, string Right)? reservationRoots = null;
        foreach (var summary in history.Where(job => job.Owner == JobOwner.Orchestrator &&
                     job.JobDefinitionId == binding.JobDefinitionId && (job.LastUpdatedAt ?? job.CreatedAt) > after)
                     .OrderByDescending(job => job.LastUpdatedAt ?? job.CreatedAt)
                     .ThenByDescending(job => job.CreatedAt))
        {
            ct.ThrowIfCancellationRequested();
            if (remaining.Count == 0)
                break;

            JobHandle job;
            try
            {
                var metadata = await jobs.ReadMetadataAsync(summary.RunId, ct);
                if (metadata.FolderPairId != binding.FolderPairId)
                    continue;
                job = await jobs.LoadJobAsync(summary.RunId, ct);
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                // This unreadable run may have superseded older evidence.
                break;
            }

            var plan = job.Plan;
            if (job.Metadata.JobDefinitionId != binding.JobDefinitionId || job.Metadata.FolderPairId != binding.FolderPairId ||
                plan.JobDefinitionId != binding.JobDefinitionId || plan.ReviewedFolderPairId != binding.FolderPairId ||
                (plan.EndpointPathRevision ?? "") != binding.EndpointPathRevision ||
                !TwoWayReviewService.PathEquals(plan.LeftRoot, binding.LeftPath) ||
                !TwoWayReviewService.PathEquals(plan.RightRoot, binding.RightPath))
                break;

            var writes = plan.Actions.Where(action => PlanExecutionAdmission.IsApprovedWrite(action) &&
                remaining.Contains(action.RelativePath)).ToArray();
            if (writes.Length == 0)
                continue;

            // A newer approved write to this file can supersede an older copy even if it failed or was interrupted.
            foreach (var action in writes)
                remaining.Remove(action.RelativePath);

            if (!plan.SyncMode.IsOneWay() || !JobStatuses.IsTerminal(job.Metadata.Status) ||
                job.Metadata.Status == JobStatus.Unverified)
                continue;

            try
            {
                // Dispatch recorded the Orchestrator's addresses. Endpoint-local addresses can differ under path mappings.
                reservationRoots ??= (fileSystem.ResolveStorageLocation(binding.LeftPath).CanonicalPath,
                    fileSystem.ResolveStorageLocation(binding.RightPath).CanonicalPath);
            }
            catch (Exception ex) when (IsUnavailable(ex)) { break; }
            if (!MatchesPhysicalRoots(job, reservationRoots.Value.Left, reservationRoots.Value.Right))
                continue;

            RunReport? report;
            try { report = await jobs.ReadPublishedReportAsync(job, ct); }
            catch (Exception ex) when (IsUnavailable(ex)) { continue; }
            if (report is not { Actions: not null } || report.SyncMode != plan.SyncMode || report.CompareMode != plan.CompareMode ||
                !TwoWayReviewService.PathEquals(report.LeftRoot, plan.LeftRoot) ||
                !TwoWayReviewService.PathEquals(report.RightRoot, plan.RightRoot))
                continue;

            var byId = report.Actions.ToLookup(action => action.ActionId, StringComparer.Ordinal);
            foreach (var action in writes)
            {
                if (TryGetProof(job, action, byId[action.ActionId], leftRoot, rightRoot) is { } proof &&
                    (proof.SameFolders || leftFiles.ContainsKey(action.RelativePath) && rightFiles.ContainsKey(action.RelativePath)))
                    proofs.Add(proof);
            }
        }

        return proofs.OrderBy(proof => proof.Path, StringComparer.OrdinalIgnoreCase).ToArray();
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
