namespace AegisSync.Application;

// This establishes that a writer stopped. Transfer success requires separate per-action evidence.
public static class EndpointCessationEvidence
{
    public static async Task<EndpointWorkResult?> ReadAsync(IEndpointWorkArtifactStore artifacts, string root,
        EndpointOperationId operation, EndpointIdentity endpoint, CancellationToken ct)
    {
        var completed = EndpointJobLayout.CompletedEndpointWorkResultPath(root, operation.Value);
        var failure = EndpointJobLayout.FailedEndpointWorkFailurePath(root, operation.Value);
        var hasCompleted = artifacts.ResultExists(completed);
        var hasFailure = artifacts.ResultExists(failure);
        if (!hasCompleted && !hasFailure)
            return null;
        if (hasCompleted && hasFailure)
            throw new InvalidDataException($"Conflicting endpoint results for {endpoint}/{operation}.");

        var result = await artifacts.ReadResultAsync(hasCompleted ? completed : failure, ct);
        if (result.OperationId != operation || result.EndpointId != endpoint ||
            !EndpointOperationStatusRules.IsTerminal(result.Status) || IsFailure(result) != hasFailure)
            throw new InvalidDataException($"Endpoint result {result.EndpointId}/{result.OperationId} ({result.Status}) " +
                $"does not match the request or terminal folder for {endpoint}/{operation}.");

        // A contradictory batch cannot be used to settle the writer or to authorize
        // fallback to an earlier successful item state, even for an already journaled action.
        if (result.Items is { Count: > 1 } items)
        {
            var actions = new HashSet<string>(items.Count, StringComparer.Ordinal);
            foreach (var item in items)
                if (!actions.Add(item.ActionId))
                    throw new InvalidDataException($"Conflicting endpoint rows for {endpoint}/{operation}, action {item.ActionId}.");
        }
        return result;
    }

    internal static bool IsFailure(EndpointWorkResult result) =>
        result.Status is EndpointOperationStatus.Failed or EndpointOperationStatus.Rejected;
}
