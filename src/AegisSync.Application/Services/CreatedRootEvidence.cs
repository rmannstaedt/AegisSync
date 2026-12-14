namespace AegisSync.Application;

// A reviewed absence becomes a specific directory only through its signed creation operation.
// Reconstruct this transition from durable evidence on every retry, including empty-root settlement.
public sealed class CreatedRootEvidence(IEndpointWorkArtifactStore artifacts, IEndpointWorkTrustService trust,
    EndpointJobRootMap spools, EndpointPathNamespaces paths, EndpointSpoolAvailability? availability = null)
{
    public async Task<ObservedSyncRoot> ReadAsync(JobHandle job, SyncAction action, ObservedSyncRoot before,
        CancellationToken ct)
    {
        var source = TwoWayOperations.SourceFor(job.Plan, action);
        var side = source.Opposite();
        var receiver = ManagedEndpointRoles.ForSide(side);
        var operation = TwoWayOperations.DirectoryOrRemoval(job.RunId, source, create: true, onSource: false);
        var path = paths.Resolve(receiver, TwoWayOperations.RootFor(job.Plan, side));
        var request = await artifacts.ReadRequestAsync(Path.Combine(job.JobFolder, "endpoint-dispatch",
            EndpointJobLayout.EndpointWorkRequestFileName(operation.Value)), ct);
        if (before.Present || request.ExpectedSyncRoot != before || request.RunId != job.RunId ||
            request.OperationId != operation || request.EndpointId != receiver || request.RootPath != path ||
            request.OperationKind != EndpointOperationKind.MirrorDestinationApply || request.Authorization is null ||
            trust.Sign(request.Validate()).Authorization != request.Authorization ||
            request.Items?.Any(item => item.ActionId == action.ActionId && item.RelativePath == "." &&
                item.MirrorAction == SyncActionType.CreateDirectory) != true)
            throw new InvalidDataException("The saved root creation request differs from the approved run.");

        var root = spools.GetRequired(receiver);
        availability?.RequireAccess(root);
        var journal = await artifacts.TryReadMirrorIntentAsync(
            EndpointJobLayout.EndpointWorkItemStatePath(root, operation.Value, action.ActionId) + ".mirror-intent", ct);
        availability?.RequireAccess(root);
        if (journal?.Identity is null || journal.RequestSignature != request.Authorization.Signature ||
            journal.ActionId != action.ActionId ||
            !string.Equals(journal.DestinationPath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Cannot prove the identity of the newly created two-way root.");
        return before with { Present = true, DirectoryIdentity = journal.Identity.DirectoryKey() };
    }
}
