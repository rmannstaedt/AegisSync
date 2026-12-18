namespace AegisSync.Application;

// Older one-way approvals store the source side and deterministic operation IDs instead of explicit routes.
internal static class EndpointDispatchRoutes
{
    public static IEnumerable<JobEndpointOperation> For(string runId, JobExecutionDispatchProof proof)
    {
        foreach (var id in proof.EndpointOperationIds)
        {
            var route = proof.EndpointRoutes.SingleOrDefault(r => r.OperationId == id);
            if (route is not null)
            {
                yield return route;
                continue;
            }
            var source = id == EndpointCopyBatchOperations.SourceFor(runId).Value ||
                         id == EndpointMirrorOperations.SourceFor(runId).Value;
            if (!source && id != EndpointCopyBatchOperations.DestinationFor(runId).Value &&
                id != EndpointMirrorOperations.DestinationFor(runId).Value)
                throw new InvalidDataException($"Missing endpoint route for {id}.");
            var side = source ? proof.SourceSide : proof.SourceSide.Opposite();
            yield return new JobEndpointOperation(id, ManagedEndpointRoles.ForSide(side).Value);
        }
    }
}
