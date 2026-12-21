namespace AegisSync.Application;

// Applies reviewed Mirror batches and reuses only outcomes belonging to each signed action.
public sealed partial class EndpointWorkService
{
    private async Task<ProcessOutcome> ProcessMirrorBatchAsync(string jobsRoot, EndpointWorkRequest request,
        string workingPath, IPathAllowlist policy, CancellationToken cancellationToken)
    {
        var sourceCheck = request.OperationKind == EndpointOperationKind.MirrorSourceCheck;
        EndpointJobLayout.EnsureSafeSegment(request.RunId!);
        var creates = request.Items!.All(item => item.MirrorAction == SyncActionType.CreateDirectory);
        if (request.ExpectedSyncRoot is not null && !creates &&
            request.Items!.Any(item => item.MirrorAction == SyncActionType.CreateDirectory))
            throw new InvalidDataException("A two-way directory creation must precede removals in a separate batch.");
        var operation = request.ExpectedSyncRoot is not null
            ? TwoWayOperations.DirectoryOrRemoval(request.RunId!, request.SourceSide!.Value, creates, sourceCheck)
            : sourceCheck ? EndpointMirrorOperations.SourceFor(request.RunId!) : EndpointMirrorOperations.DestinationFor(request.RunId!);
        if (operation != request.OperationId)
            throw new InvalidDataException("Mirror operation identity does not match the authorized run.");
        _launch.RequireRecoveryWindow(request);
        using var sourceRoot = sourceCheck ? ProbeRoot(request, () => _mirror.PinSourceRoot(request, policy)) : null;
        if (sourceCheck)
            await RootOpenedAsync(jobsRoot, request, cancellationToken);
        var locks = new LockPass(_clock, request.Waits);
        var rows = new List<EndpointWorkResultItem>(request.Items!.Count);
        // Empty directories are pruned from the leaves upwards after file removals.
        var items = creates && request.ExpectedSyncRoot is not null
            ? request.Items.OrderBy(item => item.RelativePath == "." ? -1 : Depth(item))
            : request.Items.OrderBy(item => item.MirrorAction == SyncActionType.RemoveEmptyDirectory)
                .ThenByDescending(item => item.RelativePath == "." ? -1 : Depth(item));
        foreach (var item in creates ? items : locks.Interleave(items))
        {
            cancellationToken.ThrowIfCancellationRequested();
            EndpointJobLayout.EnsureSafeSegment(item.ActionId);
            var state = await _evidence.ReadAsync(jobsRoot, request, item, cancellationToken);
            if (EndpointItemEvidence.Terminal(item, state) is { } terminal)
            {
                rows.Add(terminal);
                continue;
            }

            if (state is not null && state.LockedSinceUtc is null && !(sourceCheck && state.Status == EndpointWorkItemStatus.Queued))
                throw new InvalidDataException("A saved Mirror outcome must be terminal or waiting for file access.");
            if (Parked(locks, item, state))
                continue;
            if (locks.Pending.Any(other =>
                item.MirrorAction == SyncActionType.RemoveEmptyDirectory && Below(other.Item.RelativePath, item.RelativePath) ||
                other.Item.MirrorAction == SyncActionType.CreateDirectory && Below(item.RelativePath, other.Item.RelativePath)))
                continue;

            EndpointWorkResultItem row;
            _launch.RequireRecoveryWindow(request);
            try
            {
                row = await RunMirrorRowAsync(jobsRoot, request, item, policy, sourceCheck, cancellationToken);
            }
            catch (Exception ex) when (Locked(ex) && ex is not EndpointMirrorWork.JournalUnavailableException)
            {
                await ParkAsync(jobsRoot, request, item, state, 0, null, locks, ex, cancellationToken);
                continue;
            }
            if (!sourceCheck)
            {
                await WriteItemStateAsync(jobsRoot, request, item,
                    row.Status == EndpointOperationStatus.Succeeded ? EndpointWorkItemStatus.Succeeded : EndpointWorkItemStatus.Rejected,
                    attemptCount: 1, CancellationToken.None, result: row);
            }
            else if (state?.LockedSinceUtc is not null)
            {
                // Source checks must run afresh on the next pass. Retire this resolved lock.
                await WriteItemStateAsync(jobsRoot, request, item, EndpointWorkItemStatus.Queued, 0, cancellationToken);
            }
            rows.Add(row);
        }

        if (locks.Pending.Count > 0)
            return await YieldLocksAsync(jobsRoot, workingPath, request, locks, rows.Count, cancellationToken);

        if (rows.Count != request.Items.Count)
        {
            // A parent was skipped before a child succeeded on a later retry.
            ReleaseRequestToIncoming(jobsRoot, workingPath, request.OperationId);
            return new ProcessOutcome(EndpointOperationStatus.Running, request.RunId, request.OperationId.Value,
                "Rechecking dependent directory actions.");
        }

        return await CompleteBatchAsync(jobsRoot, request, workingPath, rows,
            sourceCheck ? "Verified the reviewed source paths." : "Completed the reviewed mirror actions.", cancellationToken);

        static bool Below(string child, string parent) => parent == "." ||
            child.StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase);
        static int Depth(EndpointWorkItem item) => item.RelativePath.Count(character => character is '/' or '\\');
    }

    private async Task<EndpointWorkResultItem> RunMirrorRowAsync(string jobsRoot, EndpointWorkRequest request,
        EndpointWorkItem item, IPathAllowlist policy, bool sourceCheck, CancellationToken cancellationToken)
    {
        try
        {
            if (!sourceCheck)
                return MirrorResultRow(item, await _mirror.ApplyAsync(jobsRoot, request, item, policy, cancellationToken));

            return new EndpointWorkResultItem
            {
                ActionId = item.ActionId, RelativePath = item.RelativePath, Status = EndpointOperationStatus.Succeeded,
                Message = _mirror.VerifySource(request, item, policy)
            };
        }
        catch (Exception ex) when (!Locked(ex) && ex is not EndpointMirrorWork.JournalUnavailableException &&
                                   ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            return RejectedItem(item, ex.Message, ex is UnauthorizedAccessException
                ? EndpointFailureKind.PathPolicyRejected
                : EndpointFailureKind.EndpointReturnedError);
        }
    }

    private EndpointWorkResultItem MirrorResultRow(EndpointWorkItem item, EndpointMirrorWork.MirrorResult result) =>
        new()
        {
            PerformedAt = result.Changed ? _clock.UtcNow : null,
            ActionId = item.ActionId, RelativePath = item.RelativePath, Status = EndpointOperationStatus.Succeeded,
            Message = result.Message, DestinationPath = result.DestinationPath, StagedPayloadPath = result.HoldingPath,
            ExpectedChecksum = item.ExpectedChecksum, ActualChecksum = item.ExpectedChecksum,
            ChecksumAlgorithm = item.ExpectedChecksum is null ? null : item.ExpectedChecksumAlgorithm
        };
}
