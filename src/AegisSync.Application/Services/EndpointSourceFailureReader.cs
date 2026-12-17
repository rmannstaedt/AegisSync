namespace AegisSync.Application;

// Reads durable source failure evidence so destination work can settle without waiting for a missing proof.
internal sealed class EndpointSourceFailureReader(IEndpointWorkArtifactStore artifacts)
{
    internal bool SourceDeferred { get; private set; }
    private readonly Dictionary<string, BatchFailure?> _batches = new(StringComparer.OrdinalIgnoreCase);

    public async Task<EndpointWorkResultItem?> ReadAsync(
        EndpointWorkRequest request, EndpointWorkItem item, CancellationToken cancellationToken)
    {
        SourceDeferred = false;
        var proofPath = item.SourceProofPath!;
        var proofName = Path.GetFileName(proofPath);
        var suffix = $".{item.ActionId}.endpoint-source-proof.json";
        if (!proofName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            return null;

        var operation = proofName[..^suffix.Length];
        if (!EndpointJobLayout.IsSafeSegment(operation) || request.SourceEndpointId is null)
            return null;

        var working = Path.GetDirectoryName(proofPath)!;
        var sourceRoot = Path.GetDirectoryName(working)!;
        var operationId = EndpointOperationId.Parse(operation);
        var statePath = Path.Combine(working, EndpointJobLayout.EndpointWorkItemStateFileName(operation, item.ActionId));
        var state = await artifacts.TryReadItemStateAsync(statePath, cancellationToken);
        if (state is not null &&
            EndpointCompletionEvidence.MatchesIdentity(state, operationId, request.SourceEndpointId,
                request.RunId!, item.ActionId, item.RelativePath, item.SourceSide!.Value) &&
            string.Equals(state.StagedPayloadPath, item.SourcePathView?.StagedPayloadPath ?? item.StagedPayloadPath,
                StringComparison.OrdinalIgnoreCase) &&
            string.Equals(state.FinalDestinationPath, item.SourcePathView?.DestinationPath ?? item.DestinationPath,
                StringComparison.OrdinalIgnoreCase))
        {
            SourceDeferred = state.LockedSinceUtc is not null;
            if (state.Status == EndpointWorkItemStatus.Cancelled)
                return Negative(item, EndpointOperationStatus.Cancelled, EndpointFailureKind.Cancelled,
                    state.LastFailureMessage, state.AttemptCount);
            if (state.Status == EndpointWorkItemStatus.Rejected)
                return Negative(item, EndpointOperationStatus.Rejected, state.LastFailureKind,
                    state.LastFailureMessage, state.AttemptCount);
            if (state.Status == EndpointWorkItemStatus.Failed &&
                (state.AttemptCount >= 3 || state.LastFailureKind == EndpointFailureKind.FileLocked))
                return Negative(item, EndpointOperationStatus.Failed, state.LastFailureKind,
                    state.LastFailureMessage, state.AttemptCount);
        }

        var key = Path.Combine(sourceRoot, operation);
        if (!_batches.TryGetValue(key, out var batch))
        {
            batch = await ReadBatchFailureAsync(sourceRoot, operationId, request.SourceEndpointId, cancellationToken);
            _batches[key] = batch;
        }

        if (batch?.Rows.TryGetValue(item.ActionId, out var row) == true &&
            row.RelativePath == item.RelativePath && row.Status is EndpointOperationStatus.Failed or
                EndpointOperationStatus.Rejected or EndpointOperationStatus.Cancelled)
            return Negative(item, row.Status, row.FailureKind, row.Message, row.AttemptCount ?? 0);

        return batch is { WholeOperation: true }
            ? Negative(item, batch.Status, batch.Failure, batch.Message, 0)
            : null;
    }

    private async Task<BatchFailure?> ReadBatchFailureAsync(
        string root, EndpointOperationId operation, EndpointIdentity endpoint, CancellationToken cancellationToken)
    {
        var failed = EndpointJobLayout.FailedEndpointWorkFailurePath(root, operation.Value);
        var completed = EndpointJobLayout.CompletedEndpointWorkResultPath(root, operation.Value);
        var path = artifacts.ResultExists(failed) ? failed : artifacts.ResultExists(completed) ? completed : null;
        if (path is null)
            return null;

        var result = await artifacts.ReadResultAsync(path, cancellationToken);
        if (result.OperationId != operation || result.EndpointId != endpoint ||
            result.Status is not (EndpointOperationStatus.Failed or EndpointOperationStatus.Rejected or EndpointOperationStatus.Cancelled))
            return null;

        var rows = (result.Items ?? []).GroupBy(row => row.ActionId, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        return new(result.Status, result.FailureKind, result.Message, rows, result.Items is null or { Count: 0 });
    }

    private static EndpointWorkResultItem Negative(
        EndpointWorkItem item, EndpointOperationStatus status, EndpointFailureKind? failure, string? message, int attempts) =>
        new()
        {
            ActionId = item.ActionId,
            RelativePath = item.RelativePath,
            Status = status,
            FailureKind = failure ?? EndpointFailureKind.EndpointReturnedError,
            Message = message ?? "Source work ended without a usable payload.",
            StagedPayloadPath = item.StagedPayloadPath,
            DestinationPath = item.DestinationPath,
            AttemptCount = status == EndpointOperationStatus.Failed && failure != EndpointFailureKind.FileLocked
                ? Math.Max(3, attempts) : attempts
        };

    // Caches terminal source batch evidence for destination rows awaiting proof.
    private sealed record BatchFailure(
        EndpointOperationStatus Status, EndpointFailureKind? Failure, string? Message,
        IReadOnlyDictionary<string, EndpointWorkResultItem> Rows, bool WholeOperation);
}
