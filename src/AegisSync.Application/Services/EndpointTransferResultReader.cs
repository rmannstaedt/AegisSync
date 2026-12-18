namespace AegisSync.Application;

// Joins endpoint observations to the signed dispatch. Only the Orchestrator's spool mapping
// can locate source proof here. A receiver's signed path can refer to a different namespace.
public sealed class EndpointTransferResultReader(IEndpointWorkArtifactStore artifacts, EndpointJobRootMap roots,
    EndpointSpoolAvailability? availability = null)
{
    public async Task<EndpointWorkResult> ReadAsync(EndpointWorkRequest request, EndpointWorkResult result, CancellationToken ct)
    {
        if (result.EndpointId != request.EndpointId || result.OperationId != request.OperationId)
            throw new InvalidDataException("The terminal result does not belong to this dispatch.");
        var items = request.Items!.ToDictionary(i => i.ActionId, StringComparer.Ordinal);
        var rows = new List<EndpointWorkResultItem>(items.Count);
        foreach (var row in result.Items ?? [])
        {
            ct.ThrowIfCancellationRequested();
            if (row.FailureKind == EndpointFailureKind.InvalidOrUntrustedResponse ||
                !items.Remove(row.ActionId, out var item) || item.RelativePath != row.RelativePath ||
                result.Status == EndpointOperationStatus.Succeeded && row.Status != EndpointOperationStatus.Succeeded)
                throw Invalid(row.ActionId);

            if (row.Status == EndpointOperationStatus.Succeeded)
                await RequireSuccessAsync(request, item, row, ct);
            rows.Add(row);
        }
        foreach (var item in items.Values)
        {
            ct.ThrowIfCancellationRequested();
            var root = roots.GetRequired(request.EndpointId);
            var state = await artifacts.TryReadItemStateAsync(
                EndpointJobLayout.EndpointWorkItemStatePath(root, request.OperationId.Value, item.ActionId), ct);
            // A failed batch still reports its failure if a foreign state occupied this slot.
            // An unrelated row can neither establish success nor conceal a terminal failure.
            if (state?.Status == EndpointWorkItemStatus.Succeeded && EndpointItemEvidence.HasSettledDisposition(state) &&
                EndpointCompletionEvidence.MatchesIdentity(state, request.OperationId, request.EndpointId,
                    request.RunId!, item.ActionId, item.RelativePath, item.SourceSide!.Value))
                rows.Add(await RequireStateAsync(request, item, state, ct));
            else if (result.Status == EndpointOperationStatus.Succeeded)
                throw Invalid(item.ActionId);
        }
        return result with { Items = rows };
    }

    internal async Task<EndpointWorkResultItem> RequireStateAsync(EndpointWorkRequest request, EndpointWorkItem item,
        EndpointWorkItemState state, CancellationToken ct)
    {
        // A sender records its endpoint-local spool path. The file name encodes operation and action.
        var source = request.OperationKind == EndpointOperationKind.SourceTransferBatch;
        var proofPath = source
            ? EndpointJobLayout.EndpointSourceProofFileName(request.OperationId.Value, item.ActionId) : item.SourceProofPath;
        if (state.Status != EndpointWorkItemStatus.Succeeded || !EndpointItemEvidence.HasSettledDisposition(state) ||
            !EndpointCompletionEvidence.MatchesIdentity(state, request.OperationId, request.EndpointId,
                request.RunId!, item.ActionId, item.RelativePath, item.SourceSide!.Value) ||
            !string.Equals(source ? Path.GetFileName(state.SourceProofPath) : state.SourceProofPath,
                proofPath, StringComparison.OrdinalIgnoreCase))
            throw Invalid(item.ActionId);
        var row = EndpointItemEvidence.RecordedSuccess(state);
        await RequireSuccessAsync(request, item, row, ct);
        return row;
    }

    internal async Task RequireSuccessAsync(EndpointWorkRequest request, EndpointWorkItem item,
        EndpointWorkResultItem row, CancellationToken ct)
    {
        EndpointSourceProof? proof = null;
        if (item.ExpectedChecksum is null)
        {
            var source = request.OperationKind == EndpointOperationKind.SourceTransferBatch
                ? request.OperationId : request.ExpectedSyncRoot is null ? EndpointCopyBatchOperations.SourceFor(request.RunId!)
                : TwoWayOperations.Copy(request.RunId!, item.SourceSide!.Value, onSource: true);
            var root = roots.GetRequired(request.SourceEndpointId!);
            availability?.RequireAccess(root);
            proof = await artifacts.TryReadSourceProofAsync(
                EndpointJobLayout.EndpointSourceProofPath(root, source.Value, item.ActionId), ct);
            availability?.RequireAccess(root);
            if (proof?.OperationId != source)
                throw Invalid(item.ActionId);
        }
        if (!EndpointCompletionEvidence.MatchesTransfer(request, item, row, proof))
            throw Invalid(item.ActionId);
    }

    private static InvalidDataException Invalid(string action) =>
        new($"Missing or inconsistent transfer proof for action '{action}'.");
}
