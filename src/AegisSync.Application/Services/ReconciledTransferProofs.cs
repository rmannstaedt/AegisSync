namespace AegisSync.Application;

// A reconciliation pass can cover many thousands of actions in one signed dispatch.
// Index each relevant batch once, and validate only the rows being reconciled.
internal sealed class ReconciledTransferProofs(JobHandle job, IEndpointDispatchReader? dispatches,
    EndpointTransferResultReader reader, EndpointPathNamespaces paths)
{
    private readonly Dictionary<EndpointOperationId, Batch> _batches = [];

    public async Task ValidateAsync(SyncAction action, EndpointOperationId operation, bool source,
        EndpointWorkResultItem? row, EndpointWorkItemState? state, CancellationToken ct)
    {
        if (!_batches.TryGetValue(operation, out var batch))
        {
            var work = dispatches is null ? null : await dispatches.ReadDispatchAsync(job, operation, ct);
            if (work?.Items is null || work.RunId != job.RunId || work.OperationId != operation ||
                work.OperationKind != (source ? EndpointOperationKind.SourceTransferBatch :
                    EndpointOperationKind.DestinationVerifyFinalizeBatch))
                throw new InvalidDataException($"Missing or inconsistent dispatch for {operation}.");
            batch = new(work, work.Items.ToDictionary(i => i.ActionId, StringComparer.Ordinal));
            _batches.Add(operation, batch);
        }

        var side = TwoWayOperations.SourceFor(job.Plan, action);
        var endpoint = ManagedEndpointRoles.ForSide(source ? side : side.Opposite());
        var destination = TwoWayOperations.TargetPath(TwoWayOperations.RootFor(job.Plan, side.Opposite()), action.RelativePath);
        if (!batch.Items.TryGetValue(action.ActionId, out var item) || item.SourceSide != side ||
            batch.Request.EndpointId != endpoint || item.RelativePath != action.RelativePath.Value ||
            item.ExpectedSizeBytes != action.ExpectedSizeBytes ||
            item.ExpectedLastModifiedUtc != action.ExpectedLastModifiedUtc ||
            !string.Equals(action.ExpectedChecksum, item.ExpectedChecksum, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(action.ExpectedChecksumAlgorithm ?? "SHA-256", item.ExpectedChecksumAlgorithm, StringComparison.OrdinalIgnoreCase) ||
            item.FinalizationMode != (action.Type == SyncActionType.CopyOverwrite ? FinalizationMode.Overwrite : FinalizationMode.CreateNew) ||
            !EndpointCompletionEvidence.SamePath(paths.Resolve(endpoint, destination), item.DestinationPath))
            throw new InvalidDataException($"The dispatch does not match approved action '{action.ActionId}'.");

        if (state is not null)
            await reader.RequireStateAsync(batch.Request, item, state, ct);
        else
            await reader.RequireSuccessAsync(batch.Request, item, row!, ct);
    }

    private sealed record Batch(EndpointWorkRequest Request, Dictionary<string, EndpointWorkItem> Items);
}
