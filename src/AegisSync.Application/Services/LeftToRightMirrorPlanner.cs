namespace AegisSync.Application;

// Adds destination tree changes to the existing one-way copy plan using complete endpoint inventories.
internal sealed class LeftToRightMirrorPlanner(IClock clock)
{
    public SyncPlan Generate(ManifestDocument left, ManifestDocument right)
    {
        var diff = ManifestComparison.Compare(left, right, CompareMode.Checksum);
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

        var plan = new OneWayLeftToRightPlanGenerator(clock).Generate(diff, SyncMode.OneWayLeftToRight,
            left.Header.RootPath, right.Header.RootPath);
        var actions = plan.Actions.Select(MirrorRightOnly).ToList();

        // File copies create their own parents. A directory leaf with no file work still needs a reviewed action.
        var leftParents = left.Entries.Select(file => ParentOf(file.RelativePath))
            .Concat(left.Directories.Select(ParentOf)).OfType<RelativeFilePath>().ToHashSet();
        foreach (var path in leftDirectories.Where(path => !rightDirectories.Contains(path) && !leftParents.Contains(path)).Order())
            actions.Add(DirectoryAction(path, SyncActionType.CreateDirectory, ActionReason.MissingRight));
        foreach (var path in rightDirectories.Except(leftDirectories).Order())
            actions.Add(DirectoryAction(path, SyncActionType.RemoveEmptyDirectory, ActionReason.MissingLeft));

        return plan with
        {
            Actions = actions.Select((action, index) => action with { ActionId = $"act-{index + 1:D4}" }).ToArray()
        };
    }

    private static SyncAction MirrorRightOnly(SyncAction action)
    {
        if (action.Type != SyncActionType.Report || action.Reason != ActionReason.MissingLeft)
            return action;
        if (!MirrorActions.IsSha256(action.ExpectedChecksum, action.ExpectedChecksumAlgorithm))
            throw new InvalidDataException($"Destination-only file '{action.RelativePath}' has no verified checksum. Prepare the pair again.");

        return action with
        {
            Type = SyncActionType.Delete,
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
