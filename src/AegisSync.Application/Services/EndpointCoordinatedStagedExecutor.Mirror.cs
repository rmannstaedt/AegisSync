namespace AegisSync.Application;

public sealed partial class EndpointCoordinatedStagedExecutor
{
    private async Task ExecuteMirrorBatchAsync(JobHandle job, IReadOnlyList<SyncAction> actions,
        EndpointExecutionDispatchPreconditions dispatchPreconditions, CancellationToken cancellationToken)
    {
        dispatchPreconditions.Validate();
        var sourceId = EndpointMirrorOperations.SourceFor(job.RunId);
        var destinationId = EndpointMirrorOperations.DestinationFor(job.RunId);
        if (job.Metadata.ExecutionDispatchProof is not { PathReservation: not null } proof ||
            !proof.EndpointOperationIds.Contains(sourceId.Value) || !proof.EndpointOperationIds.Contains(destinationId.Value))
            throw new InvalidOperationException("The reviewed mirror has no durable path reservation and dispatch proof.");
        if (PathAllowlist.Contains(proof.PathReservation.DestinationRoot, job.JobFolder))
            throw new InvalidOperationException("A mirror destination cannot contain its own Orchestrator job artifacts.");
        if (_fileSystem is not null &&
            PlanExecutionAdmission.CheckPhysicalWritePaths(_fileSystem, [job.Plan], _options.DestinationStagingRoot,
                endpointExecution: true) is { } conflict)
            throw new InvalidOperationException(conflict.Message);

        await foreach (var entry in job.EventLog.ReadAllAsync(cancellationToken))
        {
            if (entry.ToState is not (ActionState.Failed or ActionState.DestinationVerificationFailed) ||
                entry.Details?.ContainsKey("mirrorAction") == true ||
                !CurrentStateReplay.IsReplayable(entry))
                continue;
            await FailMirrorRowsAsync(job, actions, "Earlier actions failed. Mirror changes were stopped.", cancellationToken);
            return;
        }

        actions = await KeepParentsOfSkippedItemsAsync(job, actions, cancellationToken);
        if (actions.Count == 0)
            return;

        var items = actions.Select(action => new EndpointWorkItem
        {
            ActionId = action.ActionId, RelativePath = action.RelativePath.Value, MirrorAction = action.Type,
            SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right,
            ExpectedDestinationSizeBytes = action.ExpectedDestinationSizeBytes,
            ExpectedDestinationLastModifiedUtc = action.ExpectedDestinationLastModifiedUtc,
            ExpectedChecksum = action.ExpectedDestinationChecksum,
            ExpectedChecksumAlgorithm = action.ExpectedDestinationChecksumAlgorithm ?? "SHA-256"
        }).ToArray();

        RequireRunnable(job.RunId);
        await _endpointClient.DeliverMirrorBatchAsync(job.JobFolder, new EndpointMirrorBatchRequest(
            sourceId, job.RunId, EndpointSide.Left, _options.PathNamespaces.Resolve(_options.SourceEndpointId, job.Plan.LeftRoot),
            items), cancellationToken);
        var source = await AwaitTerminalStatusAsync(sourceId, _ => Task.CompletedTask, cancellationToken, job.RunId)
            ?? throw new EndpointWorkStillRunningException("Waiting for FIREBIRD to check the reviewed mirror paths.");
        var sourceRows = IndexResults(source);
        if (source.Status != EndpointExecutionStatus.Succeeded ||
            actions.Any(action => !MatchesResult(action, sourceRows.GetValueOrDefault(action.ActionId))))
        {
            await FailMirrorRowsAsync(job, actions, source.Failure?.Message ??
                "FIREBIRD could not confirm the reviewed source paths.", cancellationToken);
            return;
        }

        RequireRunnable(job.RunId);
        await _endpointClient.DeliverMirrorBatchAsync(job.JobFolder, new EndpointMirrorBatchRequest(
            destinationId, job.RunId, EndpointSide.Right,
            _options.PathNamespaces.Resolve(_options.DestinationEndpointId, job.Plan.RightRoot), items), cancellationToken);
        var destination = await AwaitTerminalStatusAsync(destinationId, _ => Task.CompletedTask, cancellationToken, job.RunId)
            ?? throw new EndpointWorkStillRunningException("Waiting for AEGIS to settle the reviewed mirror changes.");
        var destinationRows = IndexResults(destination);
        foreach (var action in actions)
        {
            var row = destinationRows.GetValueOrDefault(action.ActionId);
            var succeeded = MatchesResult(action, row) && (action.Type != SyncActionType.Delete ||
                string.Equals(action.ExpectedDestinationChecksum, row?.ActualChecksum, StringComparison.OrdinalIgnoreCase));
            await EmitAsync(job, action, ActionState.Approved, succeeded ? ActionState.Finalized : ActionState.Failed,
                succeeded
                    ? row!.Message ?? "AEGIS completed the reviewed mirror action."
                    : row?.Failure?.Message ?? destination.Failure?.Message ?? "AEGIS did not return matching mirror evidence.",
                MirrorActions.EventDetails(succeeded ? row!.ActualChecksum : null, row?.StagedPayloadPath), cancellationToken);
        }
    }

    private async Task<IReadOnlyList<SyncAction>> KeepParentsOfSkippedItemsAsync(JobHandle job,
        IReadOnlyList<SyncAction> actions, CancellationToken cancellationToken)
    {
        var retainedParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var skipped in job.Plan.Actions.Where(action => action.Approval == PlanActionApproval.Ignore && MirrorActions.IsRemoval(action)))
        {
            var path = skipped.RelativePath.Value;
            for (var index = path.LastIndexOf('/'); index >= 0; index = path.LastIndexOf('/'))
            {
                path = path[..index];
                retainedParents.Add(path);
            }
        }

        var changed = new List<SyncAction>(actions.Count);
        foreach (var action in actions)
        {
            if (action.Type == SyncActionType.RemoveEmptyDirectory && retainedParents.Contains(action.RelativePath.Value))
                await EmitAsync(job, action, ActionState.Approved, ActionState.Skipped,
                    "Kept this folder because an item inside it was skipped in Review.",
                    MirrorActions.EventDetails(retainedParent: true), cancellationToken);
            else
                changed.Add(action);
        }
        return changed;
    }

    private async Task FailMirrorRowsAsync(JobHandle job, IReadOnlyList<SyncAction> actions,
        string message, CancellationToken cancellationToken)
    {
        foreach (var action in actions)
            await EmitAsync(job, action, ActionState.Approved, ActionState.Failed, message, MirrorActions.EventDetails(), cancellationToken);
    }

    private static IReadOnlyDictionary<string, EndpointExecutionItemStatus> IndexResults(EndpointExecutionStatusSnapshot result) =>
        (result.Items ?? []).ToDictionary(row => row.ActionId, StringComparer.Ordinal);

    private static bool MatchesResult(SyncAction action, EndpointExecutionItemStatus? row) =>
        row is { Status: EndpointExecutionStatus.Succeeded } && row.RelativePath == action.RelativePath;
}
