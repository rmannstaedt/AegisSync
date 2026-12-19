namespace AegisSync.Application.Tests;

// Recreates the expected signed work for the in-memory reconciliation fixtures.
internal sealed class FixtureDispatchReader(EndpointPathNamespaces? paths = null) : IEndpointDispatchReader
{
    public static Dictionary<string, string> Finalized(JobHandle job, SyncAction action)
    {
        var digest = action.ExpectedChecksum ?? new string('a', 64);
        return new()
        {
            ["destinationOperationId"] = EndpointCopyBatchOperations.DestinationFor(job.RunId).Value,
            ["expectedHash"] = digest, ["actualHash"] = digest, ["verifiedSourceHash"] = digest,
            ["hashAlgorithm"] = "SHA-256", ["bytes"] = action.ExpectedSizeBytes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "0"
        };
    }

    internal static string Stage(string id) => Path.Combine(@"H:\stage", id);

    public Task<EndpointWorkRequest?> ReadDispatchAsync(JobHandle job, EndpointOperationId operation, CancellationToken ct)
    {
        var source = operation == EndpointCopyBatchOperations.SourceFor(job.RunId);
        var side = job.Plan.SourceSide;
        var endpoint = ManagedEndpointRoles.ForSide(source ? side : side.Opposite());
        return Task.FromResult<EndpointWorkRequest?>(new EndpointWorkRequest
        {
            OperationId = operation, EndpointId = endpoint, OrchestratorId = OrchestratorIdentity.Parse("test"),
            OperationKind = source ? EndpointOperationKind.SourceTransferBatch : EndpointOperationKind.DestinationVerifyFinalizeBatch,
            SourceEndpointId = ManagedEndpointRoles.ForSide(side), DestinationEndpointId = ManagedEndpointRoles.ForSide(side.Opposite()),
            RunId = job.RunId, RequestedAt = job.Metadata.CreatedAt,
            Items = job.Plan.Actions.Select(a => new EndpointWorkItem
            {
                ActionId = a.ActionId, RelativePath = a.RelativePath.Value,
                SourceSide = side, DestinationSide = side.Opposite(),
                ExpectedSizeBytes = a.ExpectedSizeBytes, ExpectedLastModifiedUtc = a.ExpectedLastModifiedUtc,
                ExpectedChecksum = a.ExpectedChecksum, FinalizationMode = FinalizationMode.CreateNew,
                StagedPayloadPath = Stage(a.ActionId),
                DestinationPath = (paths ?? EndpointPathNamespaces.Shared).Resolve(endpoint, Path.Combine(
                    TwoWayOperations.RootFor(job.Plan, side.Opposite()), a.RelativePath.Value))
            }).ToArray()
        });
    }
}
