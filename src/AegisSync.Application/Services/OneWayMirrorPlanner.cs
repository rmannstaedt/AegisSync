namespace AegisSync.Application;

// Adds destination tree changes to the existing one-way copy plan using complete endpoint inventories.
internal sealed class OneWayMirrorPlanner(IClock clock)
{
    public SyncPlan Generate(ManifestDocument left, ManifestDocument right, SyncMode mode, CompareMode compareMode)
    {
        var diff = ManifestComparison.Compare(left, right, compareMode);
        if (left.Footer.TotalDirectories is null || right.Footer.TotalDirectories is null)
            throw new InvalidDataException("Mirror requires complete file and directory inventories from both endpoints.");
        if (diff.Entries.Any(entry => entry.Kind is DiffKind.Unstable or DiffKind.NameConflict) ||
            left.Entries.Any(file => file.Status != FileStatus.Ok) || right.Entries.Any(file => file.Status != FileStatus.Ok))
            throw new InvalidDataException("Mirror cannot use unstable files or conflicting path names. Prepare the pair again after resolving them.");

        var leftDirectories = left.Directories.ToHashSet();
        var rightDirectories = right.Directories.ToHashSet();
        if (leftDirectories.Count != left.Directories.Count || rightDirectories.Count != right.Directories.Count ||
            left.Entries.Any(file => leftDirectories.Contains(file.RelativePath) || rightDirectories.Contains(file.RelativePath)) ||
            right.Entries.Any(file => leftDirectories.Contains(file.RelativePath) || rightDirectories.Contains(file.RelativePath)))
            throw new InvalidDataException("Mirror cannot use conflicting directory names or replace a file with a directory at the same path.");

        var plan = new OneWayPlanGenerator(clock).Generate(diff, mode, left.Header.RootPath, right.Header.RootPath);
        var sourceMissing = plan.SourceSide.MissingReason();
        var sourceIsLeft = plan.SourceSide == EndpointSide.Left;
        var source = sourceIsLeft ? left : right;
        var sourceDirectories = sourceIsLeft ? leftDirectories : rightDirectories;
        var destinationDirectories = sourceIsLeft ? rightDirectories : leftDirectories;
        var actions = plan.Actions.Select(action => MirrorDestinationOnly(action, sourceMissing)).ToList();

        // File copies create their own parents. A directory leaf with no file work still needs a reviewed action.
        var sourceParents = source.Entries.Select(file => ParentOf(file.RelativePath))
            .Concat(source.Directories.Select(ParentOf)).OfType<RelativeFilePath>().ToHashSet();
        foreach (var path in sourceDirectories.Except(destinationDirectories).Where(path => !sourceParents.Contains(path)).Order())
            actions.Add(DirectoryAction(path, SyncActionType.CreateDirectory, plan.DestinationSide.MissingReason()));
        foreach (var path in destinationDirectories.Except(sourceDirectories).Order())
            actions.Add(DirectoryAction(path, SyncActionType.RemoveEmptyDirectory, sourceMissing));

        return plan with
        {
            Actions = actions.Select((action, index) => action with { ActionId = $"act-{index + 1:D4}" }).ToArray()
        };
    }

    private static SyncAction MirrorDestinationOnly(SyncAction action, ActionReason sourceMissing)
    {
        if (action.Type != SyncActionType.Skip || action.Reason != sourceMissing)
            return action;
        if (!MirrorActions.IsSha256(action.ExpectedChecksum, action.ExpectedChecksumAlgorithm))
            throw new InvalidDataException($"Destination-only file '{action.RelativePath}' has no verified checksum. Prepare the pair again.");

        return action with
        {
            Type = SyncActionType.Delete,
            Approval = PlanActionApproval.Process,
            ExpectedDestinationSizeBytes = action.ExpectedSizeBytes,
            ExpectedDestinationLastModifiedUtc = action.ExpectedLastModifiedUtc,
            ExpectedDestinationChecksum = action.ExpectedChecksum,
            ExpectedDestinationChecksumAlgorithm = action.ExpectedChecksumAlgorithm,
            ExpectedSizeBytes = null,
            ExpectedLastModifiedUtc = null,
            ExpectedChecksum = null,
            ExpectedChecksumAlgorithm = null
        };
    }

    private static SyncAction DirectoryAction(RelativeFilePath path, SyncActionType type, ActionReason reason) =>
        new() { ActionId = "", RelativePath = path, Type = type, Reason = reason };

    private static RelativeFilePath? ParentOf(RelativeFilePath path)
    {
        var separator = path.Value.LastIndexOf('/');
        return separator < 0 ? null : RelativeFilePath.Parse(path.Value[..separator]);
    }
}
