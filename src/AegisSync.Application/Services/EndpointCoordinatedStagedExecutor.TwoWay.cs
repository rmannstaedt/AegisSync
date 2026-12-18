namespace AegisSync.Application;

// Advances one two-way run through its endpoint-owned creation, copy, and removal batches.
public sealed partial class EndpointCoordinatedStagedExecutor
{
    private async Task ExecuteTwoWayAsync(JobHandle job, EndpointExecutionDispatchPreconditions admission, CancellationToken ct)
    {
        admission.Validate();
        var verification = _twoWay ?? throw new InvalidOperationException("The two-way verification service is unavailable.");
        var proof = job.Metadata.ExecutionDispatchProof;
        if (proof is not { EndpointRoutes.Count: > 0, PathReservation: not null } ||
            TwoWayOperations.Routes(job.Plan).Any(route => !proof.EndpointRoutes.Contains(route)))
            throw new InvalidDataException("A two-way dispatch bucket is missing from the durable approved routes.");
        if (_fileSystem is null)
            throw new InvalidOperationException("Two-way dispatch requires physical storage verification.");
        if (!SamePhysicalPath(job.Plan.LeftRoot, proof.PathReservation.SourceRoot) ||
            !SamePhysicalPath(job.Plan.RightRoot, proof.PathReservation.DestinationRoot))
            throw new InvalidDataException("A reserved physical root changed before two-way dispatch.");
        if (PlanExecutionAdmission.CheckPhysicalWritePaths(_fileSystem, [job.Plan], _options.StagingRoots, true) is { } rejection)
            throw new InvalidDataException(rejection.Message);

        admission.Publication!.RequireOpen();
        var snapshot = await verification.ConfirmRootsAsync(job, ct, admission.Publication);
        admission.Publication.RequireOpen();
        var state = await ReadStatesAsync(job, ct);
        foreach (var action in Pending(job.Plan.Actions.Where(action => !PlanExecutionAdmission.IsApprovedWrite(action)), state))
            await ExecuteNonBatchActionAsync(job, action, _ => { }, ct);
        var creates = job.Plan.Actions.Where(action => action.Type == SyncActionType.CreateDirectory &&
            PlanExecutionAdmission.IsApprovedWrite(action)).ToArray();
        var copies = job.Plan.Actions.Where(PlanExecutionAdmission.IsApprovedCopy).ToArray();
        var removals = job.Plan.Actions.Where(action => MirrorActions.IsRemoval(action) &&
            PlanExecutionAdmission.IsApprovedWrite(action)).ToArray();

        // Every operation belongs to the same run. Parent creation settles before copy work. Directory
        // pruning runs after copies and file removals so there is no recursive unreviewed deletion.
        var pendingCreates = Pending(creates, state);
        if (pendingCreates.Length > 0)
        {
            await RunDirectionsAsync(pendingCreates, (actions, token) => ExecuteMirrorBatchAsync(job, actions, admission, token, snapshot), ct);
            state = await ReadStatesAsync(job, ct);
            RequireSettled(creates, state);
        }
        if (HasFailure(creates, state))
        {
            await FailPendingAsync(job, Pending(copies.Concat(removals), state), "Two-way writes stopped after directory creation failed.", ct);
            return;
        }
        snapshot = await verification.BindCreatedRootsAsync(job, snapshot, ct);
        var pendingCopies = Pending(copies, state);
        if (pendingCopies.Length > 0)
        {
            await RunDirectionsAsync(pendingCopies, (actions, token) =>
                ExecuteCopyBatchWithFailureBoundaryAsync(job, actions, admission, token, snapshot), ct);
            state = await ReadStatesAsync(job, ct);
            RequireSettled(copies, state);
        }
        if (HasFailure(copies, state))
        {
            await FailPendingAsync(job, Pending(removals, state), "Two-way removals stopped after a copy failed.", ct);
            return;
        }
        await RunDirectionsAsync(Pending(removals, state),
            (actions, token) => ExecuteMirrorBatchAsync(job, actions, admission, token, snapshot), ct);

        bool SamePhysicalPath(string path, string reserved) =>
            string.Equals(_fileSystem.ResolveStorageLocation(path).CanonicalPath, reserved, StringComparison.OrdinalIgnoreCase);
    }

    private static Task RunDirectionsAsync(IReadOnlyList<SyncAction> actions,
        Func<IReadOnlyList<SyncAction>, CancellationToken, Task> execute, CancellationToken ct) =>
        Task.WhenAll(actions.GroupBy(action => action.TwoWayReview!.SourceSide)
            .Select(group => execute(group.ToArray(), ct)));

    private static async Task<Dictionary<string, ActionState>> ReadStatesAsync(JobHandle job, CancellationToken ct) =>
        (await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, ct)).ToDictionary(state => state.ActionId, state => state.State);

    private static SyncAction[] Pending(IEnumerable<SyncAction> actions, IReadOnlyDictionary<string, ActionState> states) =>
        actions.Where(action => !ActionStates.IsTerminal(states.GetValueOrDefault(action.ActionId))).ToArray();

    private static bool HasFailure(IEnumerable<SyncAction> actions, IReadOnlyDictionary<string, ActionState> states) =>
        actions.Any(action => states.GetValueOrDefault(action.ActionId) != ActionState.Finalized);

    private static void RequireSettled(IEnumerable<SyncAction> actions, IReadOnlyDictionary<string, ActionState> states)
    {
        if (actions.Any(action => !ActionStates.IsTerminal(states.GetValueOrDefault(action.ActionId))))
            throw new EndpointWorkStillRunningException("Waiting for verified terminal evidence before starting the next two-way phase.");
    }

    private async Task FailPendingAsync(JobHandle job, IEnumerable<SyncAction> actions, string reason, CancellationToken ct)
    {
        foreach (var action in actions)
            await EmitAsync(job, action, ActionState.Approved, ActionState.Failed, reason, null, ct);
    }

    private static ObservedSyncRoot RootObservation(TwoWaySnapshot snapshot, EndpointSide side) =>
        (side == EndpointSide.Left ? snapshot.Left : snapshot.Right).Header.ObservedRoot
        ?? throw new InvalidDataException("Two-way dispatch requires endpoint-local root evidence.");
}
