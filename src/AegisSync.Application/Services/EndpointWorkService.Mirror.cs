namespace AegisSync.Application;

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
        if (!sourceCheck &&
            (PathAllowlist.Contains(request.RootPath!, jobsRoot) || PathAllowlist.Contains(jobsRoot, request.RootPath!)))
            throw new UnauthorizedAccessException("A reviewed destination cannot overlap the endpoint work spool.");
        using var sourceRoot = sourceCheck ? _mirror.PinSourceRoot(request, policy) : null;
        var rows = new List<EndpointWorkResultItem>(request.Items!.Count);
        // Empty directories are pruned from the leaves upwards after file removals.
        var items = creates && request.ExpectedSyncRoot is not null
            ? request.Items.OrderBy(item => item.RelativePath == "." ? -1 : Depth(item))
            : request.Items.OrderBy(item => item.MirrorAction == SyncActionType.RemoveEmptyDirectory)
                .ThenByDescending(item => item.RelativePath == "." ? -1 : Depth(item));
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EndpointJobLayout.EnsureSafeSegment(item.ActionId);
            if (!sourceCheck &&
                await _artifacts.TryReadItemStateAsync(ItemStatePath(jobsRoot, request, item), cancellationToken) is { } state)
            {
                if (state.OperationId != request.OperationId || state.EndpointId != request.EndpointId ||
                    state.ActionId != item.ActionId || state.RunId != request.RunId || state.RelativePath != item.RelativePath)
                    throw new InvalidDataException("Mirror action state does not match the authorized endpoint request.");
                rows.Add(ItemFromState(item, state));
                continue;
            }

            var row = await RunMirrorRowAsync(jobsRoot, request, item, policy, sourceCheck, cancellationToken);
            if (!sourceCheck)
            {
                await WriteItemStateAsync(jobsRoot, request, item,
                    row.Status == EndpointOperationStatus.Succeeded ? EndpointWorkItemStatus.Succeeded : EndpointWorkItemStatus.Rejected,
                    attemptCount: 1, CancellationToken.None, result: row);
            }
            rows.Add(row);
        }

        return await CompleteBatchAsync(jobsRoot, request, workingPath, rows,
            sourceCheck ? "Verified the reviewed source paths." : "Completed the reviewed mirror actions.", cancellationToken);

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
        catch (Exception ex) when (ex is not EndpointMirrorWork.JournalUnavailableException &&
                                   ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            return RejectedItem(item, ex.Message, ex is UnauthorizedAccessException
                ? EndpointFailureKind.PathPolicyRejected
                : EndpointFailureKind.EndpointReturnedError);
        }
    }

    private static EndpointWorkResultItem MirrorResultRow(EndpointWorkItem item, EndpointMirrorWork.MirrorResult result) =>
        new()
        {
            ActionId = item.ActionId, RelativePath = item.RelativePath, Status = EndpointOperationStatus.Succeeded,
            Message = result.Message, DestinationPath = result.DestinationPath, StagedPayloadPath = result.HoldingPath,
            ExpectedChecksum = item.ExpectedChecksum, ActualChecksum = item.ExpectedChecksum,
            ChecksumAlgorithm = item.MirrorAction == SyncActionType.Delete ? item.ExpectedChecksumAlgorithm : null
        };
}
