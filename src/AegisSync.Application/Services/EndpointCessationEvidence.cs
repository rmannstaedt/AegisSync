namespace AegisSync.Application;

// This establishes that a writer stopped. Transfer success requires separate per-action evidence.
public static class EndpointCessationEvidence
{
    public static async Task<EndpointWorkResult?> ReadAsync(IEndpointWorkArtifactStore artifacts, string root,
        EndpointOperationId operation, EndpointIdentity endpoint, CancellationToken ct, bool cessationOnly = false)
    {
        var completed = EndpointJobLayout.CompletedEndpointWorkResultPath(root, operation.Value);
        var failure = EndpointJobLayout.FailedEndpointWorkFailurePath(root, operation.Value);
        var hasCompleted = artifacts.ResultExists(completed);
        var hasFailure = artifacts.ResultExists(failure);
        if (!hasCompleted && !hasFailure)
            return null;
        if (hasCompleted && hasFailure)
            throw new InvalidDataException($"Conflicting endpoint results for {endpoint}/{operation}.");

        var path = hasCompleted ? completed : failure;
        var result = cessationOnly ? await artifacts.ReadResultEnvelopeAsync(path, ct)
            : await artifacts.ReadResultAsync(path, ct);
        if (result.OperationId != operation || result.EndpointId != endpoint ||
            !EndpointOperationStatusRules.IsTerminal(result.Status) || IsFailure(result) != hasFailure)
            throw new InvalidDataException($"Endpoint result {result.EndpointId}/{result.OperationId} ({result.Status}) " +
                $"does not match the request or terminal folder for {endpoint}/{operation}.");

        // A matching terminal envelope can confirm cessation even if its rows disagree.
        // Conflicting rows must never authorize fallback to an earlier successful item state.
        if (cessationOnly)
            return result;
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
