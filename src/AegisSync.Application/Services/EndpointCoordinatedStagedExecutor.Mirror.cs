namespace AegisSync.Application;

public sealed partial class EndpointCoordinatedStagedExecutor
{
    private async Task ExecuteMirrorBatchAsync(JobHandle job, IReadOnlyList<SyncAction> actions,
        EndpointExecutionDispatchPreconditions dispatchPreconditions, CancellationToken cancellationToken,
        TwoWaySnapshot? snapshot = null)
    {
        dispatchPreconditions.Validate();
        var sourceSide = TwoWayOperations.SourceFor(job.Plan, actions[0]);
        var destinationSide = sourceSide.Opposite();
        var create = actions.All(action => action.Type == SyncActionType.CreateDirectory);
        var sourceId = snapshot is null ? EndpointMirrorOperations.SourceFor(job.RunId)
            : TwoWayOperations.DirectoryOrRemoval(job.RunId, sourceSide, create, onSource: true);
        var destinationId = snapshot is null ? EndpointMirrorOperations.DestinationFor(job.RunId)
            : TwoWayOperations.DirectoryOrRemoval(job.RunId, sourceSide, create, onSource: false);
        var sourceEndpoint = ManagedEndpointRoles.ForSide(sourceSide);
        var destinationEndpoint = ManagedEndpointRoles.ForSide(destinationSide);
        if (job.Metadata.ExecutionDispatchProof is not { PathReservation: not null } proof ||
            !proof.EndpointOperationIds.Contains(sourceId.Value) || !proof.EndpointOperationIds.Contains(destinationId.Value))
            throw new InvalidOperationException("The reviewed mirror has no durable path reservation and dispatch proof.");
        var plannedDestination = snapshot is not null && destinationSide == EndpointSide.Left
            ? proof.PathReservation.SourceRoot : proof.PathReservation.DestinationRoot;
        if (PathAllowlist.Contains(plannedDestination, job.JobFolder))
            throw new InvalidOperationException("A mirror destination cannot contain its own Orchestrator job artifacts.");

        if (snapshot is null)
        {
            await foreach (var entry in job.EventLog.ReadAllAsync(cancellationToken))
            {
                if (entry.ToState is not (ActionState.Failed or ActionState.DestinationVerificationFailed) ||
                    entry.Details?.ContainsKey("mirrorAction") == true ||
                    !CurrentStateReplay.IsReplayable(entry))
                    continue;
                await FailMirrorRowsAsync(job, actions, "Earlier actions failed. Mirror changes were stopped.", cancellationToken);
                return;
            }
        }

        actions = await KeepParentsOfRetainedItemsAsync(job, actions, cancellationToken);
        if (actions.Count == 0)
            return;

        var items = actions.Select(action => new EndpointWorkItem
        {
            ActionId = action.ActionId, RelativePath = action.RelativePath.Value, MirrorAction = action.Type,
            SourceSide = sourceSide, DestinationSide = destinationSide,
            ExpectedDestinationSizeBytes = action.ExpectedDestinationSizeBytes,
            ExpectedDestinationLastModifiedUtc = action.ExpectedDestinationLastModifiedUtc,
            MetadataOnlyRemoval = action.Type == SyncActionType.Delete && job.Plan.MetadataOnlyRemovals,
            ExpectedChecksum = job.Plan.MetadataOnlyRemovals ? null : action.ExpectedDestinationChecksum,
            ExpectedChecksumAlgorithm = action.ExpectedDestinationChecksumAlgorithm ?? "SHA-256"
        }).ToArray();

        var publication = dispatchPreconditions.Publication!;
        publication.RequireOpen();
        var destinationRoot = _options.PathNamespaces.Resolve(destinationEndpoint, TwoWayOperations.RootFor(job.Plan, destinationSide));
        var request = new EndpointMirrorBatchRequest(destinationId, job.RunId, destinationSide, sourceSide,
            destinationRoot, items, snapshot is null ? null : RootObservation(snapshot, destinationSide))
            { Publication = publication };

        // The receiver may already be pruning these paths. Re-admit only work that still needs dispatch.
        if (!await _endpointClient.TryResumeMirrorObservationAsync(job.JobFolder, request, cancellationToken))
        {
            if (_fileSystem is not null &&
                PlanExecutionAdmission.CheckPhysicalWritePaths(_fileSystem, [job.Plan], _options.StagingRoots,
                    endpointExecution: true) is { } conflict)
                throw new InvalidOperationException(conflict.Message);

            publication.RequireOpen();
            await _endpointClient.DeliverMirrorBatchAsync(job.JobFolder, new EndpointMirrorBatchRequest(
                sourceId, job.RunId, sourceSide, sourceSide,
                _options.PathNamespaces.Resolve(sourceEndpoint, TwoWayOperations.RootFor(job.Plan, sourceSide)),
                items, snapshot is null ? null : RootObservation(snapshot, sourceSide))
                { Publication = publication }, cancellationToken);
            var source = await AwaitTerminalStatusAsync(sourceId, _ => Task.CompletedTask, cancellationToken, job.RunId)
                ?? throw new EndpointWorkStillRunningException($"Waiting for {sourceEndpoint.Value} to check the reviewed mirror paths.");
            var sourceRows = IndexResults(source);
            if (source.Status != EndpointExecutionStatus.Succeeded ||
                actions.Any(action => !MatchesResult(action, sourceRows.GetValueOrDefault(action.ActionId))))
            {
                await FailMirrorRowsAsync(job, actions, source.Failure?.Message ??
                    $"{sourceEndpoint.Value} could not confirm the reviewed source paths.", cancellationToken);
                return;
            }

            publication.RequireOpen();
            await _endpointClient.DeliverMirrorBatchAsync(job.JobFolder, request, cancellationToken);
        }

        var destination = await AwaitTerminalStatusAsync(destinationId, _ => Task.CompletedTask, cancellationToken, job.RunId)
            ?? throw new EndpointWorkStillRunningException($"Waiting for {destinationEndpoint.Value} to settle the reviewed mirror changes.");
        var destinationRows = IndexResults(destination);
        foreach (var action in actions)
        {
            var row = destinationRows.GetValueOrDefault(action.ActionId);
            var target = snapshot is null ? CombineUnderRoot(destinationRoot, action.RelativePath)
                : TwoWayOperations.TargetPath(destinationRoot, action.RelativePath);
            var succeeded = MatchesResult(action, row) &&
                string.Equals(target, row!.FinalDestinationPath, StringComparison.OrdinalIgnoreCase) &&
                (action.Type != SyncActionType.Delete ||
                 MirrorActions.MatchesRemovalResult(job.Plan, action, row.ActualChecksum, row.StagedPayloadPath));
            await EmitAsync(job, action, ActionState.Approved, succeeded ? ActionState.Finalized : ActionState.Failed,
                succeeded
                    ? row!.Message ?? $"{destinationEndpoint.Value} completed the reviewed mirror action."
                    : row?.Failure?.Message ?? destination.Failure?.Message ?? $"{destinationEndpoint.Value} did not return matching mirror evidence.",
                MirrorActions.EventDetails(job.Plan, succeeded ? row!.ActualChecksum : null, row?.StagedPayloadPath,
                    sourceSide: sourceSide), cancellationToken);
        }
    }

    private async Task<IReadOnlyList<SyncAction>> KeepParentsOfRetainedItemsAsync(JobHandle job,
        IReadOnlyList<SyncAction> actions, CancellationToken cancellationToken)
    {
        var retainedParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // A retained destination file also retains its parent folders.
        foreach (var retained in job.Plan.Actions.Where(action =>
                     action.Approval == PlanActionApproval.Ignore && MirrorActions.IsRemoval(action)))
        {
            var path = retained.RelativePath.Value;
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
                    "Kept this folder because Review retained an item inside it.",
                    MirrorActions.EventDetails(job.Plan, retainedParent: true), cancellationToken);
            else
                changed.Add(action);
        }
        return changed;
    }

    private async Task FailMirrorRowsAsync(JobHandle job, IReadOnlyList<SyncAction> actions,
        string message, CancellationToken cancellationToken)
    {
        foreach (var action in actions)
            await EmitAsync(job, action, ActionState.Approved, ActionState.Failed, message,
                MirrorActions.EventDetails(job.Plan, sourceSide: TwoWayOperations.SourceFor(job.Plan, action)), cancellationToken);
    }

    private static IReadOnlyDictionary<string, EndpointExecutionItemStatus> IndexResults(EndpointExecutionStatusSnapshot result) =>
        (result.Items ?? []).ToDictionary(row => row.ActionId, StringComparer.Ordinal);

    private static bool MatchesResult(SyncAction action, EndpointExecutionItemStatus? row) =>
        row is { Status: EndpointExecutionStatus.Succeeded } && row.RelativePath == action.RelativePath;
}
