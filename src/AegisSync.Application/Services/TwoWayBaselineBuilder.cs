namespace AegisSync.Application;

// The next comparison needs the versions we reviewed and the changes we actually finalized.
// Observing unrelated edits here would silently accept them as part of this run.
internal static class TwoWayBaselineBuilder
{
    public static void RequireVerifiedResults(JobHandle job, RunReport report, CancellationToken ct)
    {
        var actions = job.Plan.Actions;
        if (report.RunId != job.RunId || report.Actions.Count != actions.Count)
            throw new InvalidDataException("The two-way results do not belong to this run.");

        // ReportBuilder replays the journal into one result per action in plan order.
        for (var index = 0; index < actions.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var action = actions[index];
            var result = report.Actions[index];
            if (result.ActionId != action.ActionId || result.RelativePath != action.RelativePath.Value ||
                result.Type != action.Type || result.SourceSide != action.TwoWayReview?.SourceSide ||
                result.Approval != action.Approval)
                throw new InvalidDataException("A two-way result does not match the reviewed action.");
            if (action.Approval == PlanActionApproval.Ignore && result.FinalState == ActionState.Skipped)
                continue;
            if (!PlanExecutionAdmission.IsApprovedWrite(action) || result.FinalState != ActionState.Finalized)
                throw new InvalidDataException("A two-way action lacks verified finalization evidence.");

            if (action.Type is SyncActionType.CreateDirectory or SyncActionType.RemoveEmptyDirectory)
                continue;
            if (action.Type == SyncActionType.Delete)
            {
                if (!MirrorActions.MatchesRemovalResult(job.Plan, action, result.ActualChecksum, result.MirrorHoldingPath))
                    throw new InvalidDataException($"Missing or mismatched removal evidence for '{action.RelativePath}'.");
                continue;
            }
            // With no comparison hash, the expected digest comes from the source's staging proof.
            if (!MirrorActions.IsSha256(result.ExpectedChecksum, action.ExpectedChecksumAlgorithm ?? "SHA-256") ||
                !EndpointCompletionEvidence.MatchesChecksum(action.ExpectedChecksum, result.ExpectedChecksum, result.ActualChecksum))
                throw new InvalidDataException($"Missing or mismatched checksum proof for '{action.RelativePath}'.");
        }
    }

    public static TwoWaySnapshot Build(TwoWaySnapshot review, SyncPlan plan, RunReport report, string generation,
        ObservedSyncRoot leftRoot, ObservedSyncRoot rightRoot, CancellationToken ct)
    {
        var left = new TwoWayInventory(review.Left);
        var right = new TwoWayInventory(review.Right);
        for (var index = 0; index < plan.Actions.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var action = plan.Actions[index];
            if (!PlanExecutionAdmission.IsApprovedWrite(action))
                continue;
            var fromLeft = TwoWayOperations.SourceFor(plan, action) == EndpointSide.Left;
            var source = fromLeft ? left : right;
            var destination = fromLeft ? right : left;
            var path = action.RelativePath;
            switch (action.Type)
            {
                case SyncActionType.CopyNew:
                case SyncActionType.CopyOverwrite:
                    if (!source.Files.TryGetValue(path, out var file) || file.SizeBytes != action.ExpectedSizeBytes ||
                        file.LastModifiedUtc != action.ExpectedLastModifiedUtc ||
                        !string.Equals(file.Checksum, action.ExpectedChecksum, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"The verified copy differs from the reviewed source at '{path}'.");
                    source.Files[path] = destination.Files[path] = file with
                    {
                        Checksum = report.Actions[index].ActualChecksum, ChecksumAlgorithm = "SHA-256"
                    };
                    break;
                case SyncActionType.Delete:
                    if (!destination.Files.Remove(path))
                        throw new InvalidDataException($"The reviewed file removal is missing from the inventory at '{path}'.");
                    break;
                case SyncActionType.CreateDirectory:
                    // A created configured root is already bound to its journaled directory identity.
                    destination.Directories.Add(path);
                    break;
                case SyncActionType.RemoveEmptyDirectory:
                    if (!destination.Directories.Remove(path))
                        throw new InvalidDataException($"The reviewed folder removal is missing from the inventory at '{path}'.");
                    break;
            }
        }

        return new TwoWaySnapshot(review.Metadata with { Id = generation, SettlementRunId = report.RunId },
            Project(review.Left, left, leftRoot), Project(review.Right, right, rightRoot));
    }

    private static ManifestDocument Project(ManifestDocument before, TwoWayInventory inventory, ObservedSyncRoot observed)
    {
        inventory.RequireParents();
        var present = inventory.Directories.Remove(RelativeFilePath.ConfiguredRoot);
        if (!EndpointSyncRoot.SameStorage(inventory.Root, observed) || present != observed.Present ||
            present != !string.IsNullOrWhiteSpace(observed.DirectoryIdentity) ||
            (present && inventory.Root.DirectoryIdentity != observed.DirectoryIdentity) ||
            (!present && (inventory.Files.Count != 0 || inventory.Directories.Count != 0)))
            throw new InvalidDataException($"The root '{before.Header.RootPath}' changed during the run. The verified baseline was retained.");

        return before with
        {
            Header = before.Header with { ObservedRoot = observed },
            Entries = inventory.Files.Values.ToArray(),
            Directories = inventory.Directories.ToArray(),
            Footer = before.Footer with { TotalFiles = inventory.Files.Count, TotalDirectories = inventory.Directories.Count }
        };
    }
}
