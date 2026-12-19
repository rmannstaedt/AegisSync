namespace AegisSync.Application;

// Describes whether Review can exclude a writer or localize its uncertainty.
internal enum WriteScope { Unknown, Unrelated, ConfirmedPaths, LeftReceiverOnly, RightReceiverOnly }

// A disputed run can rule out a write only when independent evidence confirms its
// action list. None of these checks can turn that run into positive copy evidence.
internal static class HistoricalWriteScope
{
    internal static bool ConfirmedRefusal(JobMetadata? job, SyncPlan plan, RunReport? report, CancellationToken ct) =>
        job is { RejectedBeforeDispatch: true, ExecutionDispatchProof: null, Owner: JobOwner.Orchestrator,
            Status: JobStatus.Failed, CompletionSummary.Finalized: 0, CompletionRevision: not null, PendingCompletion: null } &&
        report is { TerminalStatus: JobStatus.Failed } && report.CompletionRevision == job.CompletionRevision &&
        job.RunId == plan.RunIdCandidate && report.Summary == job.CompletionSummary && RowsMatch(report, plan, ct) &&
        report.Actions.All(row => row is { FinalState: ActionState.Failed or ActionState.Skipped, TransferProof: null });

    internal static WriteScope Resolve(ReviewHistoryGap gap, TwoWayPairBinding binding,
        EndpointPathNamespaces endpointPaths, CancellationToken ct)
    {
        if (gap.Plan is not { } plan) return WriteScope.Unknown;
        if (ConfirmedRefusal(gap.Metadata, plan, gap.ScopeReport, ct)) return WriteScope.Unrelated;
        if (plan.Actions.Count == 0 && gap.ScopeReport is null &&
            gap.Claim is { HasDispatch: false, HasPublication: false })
            return WriteScope.Unrelated;

        // A report alone cannot place a standalone receiver in endpoint space.
        if (string.IsNullOrWhiteSpace(plan.JobDefinitionId) || string.IsNullOrWhiteSpace(plan.ReviewedFolderPairId))
        {
            if (gap.Claim?.DispatchRevision is not { } revision ||
                PlanExecutionAdmission.CheckRevision(plan, revision) is not null)
                return WriteScope.Unknown;
            return HistoricalReceiverScope.Resolve(gap, plan, binding, endpointPaths, revision, ct);
        }

        // Proving an action list and proving the origin of its relative paths
        // are separate obligations, regardless of which artifact survived.
        var evidence = CheckActionList(gap, plan, binding, ct);
        if (evidence == ActionList.Unrelated) return WriteScope.Unrelated;
        if (evidence != ActionList.Corroborated) return WriteScope.Unknown;
        if (SameOrigins(plan, binding)) return WriteScope.ConfirmedPaths;

        // Different jobs can share a receiver even when their sources differ.
        if (gap.Claim?.DispatchRevision is not { } dispatch ||
            PlanExecutionAdmission.CheckRevision(plan, dispatch) is not null)
            return WriteScope.Unknown;
        return HistoricalReceiverScope.Resolve(gap, plan, binding, endpointPaths, dispatch, ct);
    }

    internal static bool SameOrigins(SyncPlan plan, TwoWayPairBinding binding) =>
        (plan.EndpointPathRevision ?? "") == binding.EndpointPathRevision &&
        string.Equals(plan.LeftEndpointId, binding.LeftEndpointId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(plan.RightEndpointId, binding.RightEndpointId, StringComparison.OrdinalIgnoreCase) &&
        TwoWayReviewService.PathEquals(plan.LeftRoot, binding.LeftPath) &&
        TwoWayReviewService.PathEquals(plan.RightRoot, binding.RightPath);

    // Corroboration establishes the actions independently of their folder origins.
    private enum ActionList { Unknown, Unrelated, Corroborated }

    private static ActionList CheckActionList(ReviewHistoryGap gap, SyncPlan plan, TwoWayPairBinding binding,
        CancellationToken ct)
    {
        // A definition can survive in the plan while its pair survives only in
        // job.json, or vice versa. Neither record has priority over the other.
        var claim = gap.Claim;
        var possible = CouldMatch(binding.JobDefinitionId, plan.JobDefinitionId, claim?.JobDefinitionId) &&
            CouldMatch(binding.FolderPairId, plan.ReviewedFolderPairId, claim?.FolderPairId);
        if (claim?.DispatchRevision is not { } revision)
        {
            if (!possible && gap.ScopeReport is null && claim is not ({ HasDispatch: true } or { HasPublication: true }))
                return ActionList.Unrelated;
            return RowsMatch(gap.ScopeReport, plan, ct) ? ActionList.Corroborated : ActionList.Unknown;
        }

        if (PlanExecutionAdmission.CheckRevision(plan, revision) is null)
            return ActionList.Corroborated;

        // Check the queried pair itself, even if both stored labels have
        // changed. A match proves the action list but never a successful copy.
        if (Matches(binding.JobDefinitionId, binding.FolderPairId))
            return ActionList.Corroborated;
        if (Matches(claim.JobDefinitionId, claim.FolderPairId) ||
            Matches(claim.JobDefinitionId, plan.ReviewedFolderPairId) ||
            Matches(plan.JobDefinitionId, claim.FolderPairId))
            return ActionList.Corroborated;
        return ActionList.Unknown;

        bool Matches(string? definition, string? pair)
        {
            ct.ThrowIfCancellationRequested();
            return definition is not null && pair is not null && PlanExecutionAdmission.CheckRevision(
                plan with { JobDefinitionId = definition, ReviewedFolderPairId = pair }, revision) is null;
        }

        bool CouldMatch(string requested, string? stored, string? claimed) =>
            stored == requested || claimed == requested || (claim is not null && claimed is null);
    }

    internal static bool RowsMatch(RunReport? scopeReport, SyncPlan plan, CancellationToken ct)
    {
        // If job.json is unavailable, the surviving report may corroborate scope
        // for an already open Review. Admission stays blocked until status is known.
        if (scopeReport is not { Actions: not null, Summary: not null, CompletionRevision: not null } report ||
            report.RunId != plan.RunIdCandidate || report.SyncMode != plan.SyncMode ||
            report.CompareMode != plan.CompareMode || report.LeftRoot != plan.LeftRoot || report.RightRoot != plan.RightRoot ||
            report.Summary.Planned != plan.Actions.Count || report.Actions.Count != plan.Actions.Count)
            return false;
        for (var index = 0; index < plan.Actions.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var action = plan.Actions[index];
            var row = report.Actions[index];
            if (row is null || row.ActionId != action.ActionId || row.RelativePath != action.RelativePath.Value ||
                row.Type != action.Type || row.Approval != action.Approval)
                return false;
        }
        return true;
    }
}
