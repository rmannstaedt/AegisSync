namespace AegisSync.Application;

// Builds one-way copies and records differences that need a separate approved effect.
public sealed class OneWayPlanGenerator
{
    private readonly IClock _clock;

    public OneWayPlanGenerator(IClock clock) => _clock = clock;

    public SyncPlan Generate(
        DiffResult diff,
        SyncMode syncMode,
        string leftRoot,
        string rightRoot,
        string? runIdCandidate = null)
    {
        if (!syncMode.IsOneWay())
            throw new ArgumentException($"Sync mode '{syncMode}' cannot generate a one-way plan.", nameof(syncMode));

        var actions = new List<SyncAction>(diff.Entries.Count);
        var nextId = 1;
        var sourceSide = syncMode.SourceSide();

        foreach (var entry in diff.Entries)
        {
            var action = MapOneWay(entry, sourceSide);

            if (action is not null)
            {
                actions.Add(action with { ActionId = $"act-{nextId:D4}" });
                nextId++;
            }
        }

        return new SyncPlan
        {
            RunIdCandidate = runIdCandidate ?? Guid.NewGuid().ToString("N"),
            LeftRoot = leftRoot,
            RightRoot = rightRoot,
            SyncMode = syncMode,
            CompareMode = diff.CompareMode,
            GeneratedAt = _clock.UtcNow,
            Actions = actions
        };
    }

    private static SyncAction? MapOneWay(DiffEntry entry, EndpointSide sourceSide)
    {
        var source = sourceSide == EndpointSide.Left ? entry.Left : entry.Right;
        var destination = sourceSide == EndpointSide.Left ? entry.Right : entry.Left;
        var sourceOnly = sourceSide == EndpointSide.Left ? DiffKind.OnlyInLeft : DiffKind.OnlyInRight;
        var destinationOnly = sourceSide == EndpointSide.Left ? DiffKind.OnlyInRight : DiffKind.OnlyInLeft;
        return entry.Kind switch
        {
            DiffKind.Same => null,
            DiffKind.Different => Copy(entry, source!, destination, SyncActionType.CopyOverwrite, ReasonForDifferent(entry)),
            _ when entry.Kind == sourceOnly => Copy(entry, source!, null, SyncActionType.CopyNew, sourceSide.Opposite().MissingReason()),
            _ when entry.Kind == destinationOnly => Skip(entry, destination!, sourceSide.MissingReason()),
            DiffKind.Unstable => Skip(entry, entry.Left ?? entry.Right!, ActionReason.Unstable),
            DiffKind.NameConflict => NameConflict(entry),
            _ => null
        };
    }

    // Placeholder ActionId — final IDs are assigned during the foreach loop in Generate().
    private const string PlaceholderId = "";

    private static ActionReason ReasonForDifferent(DiffEntry entry)
    {
        var left = entry.Left;
        var right = entry.Right;
        if (left is null)
            return ActionReason.MissingLeft;
        if (right is null)
            return ActionReason.MissingRight;

        var leftModified = left.LastModifiedUtc.ToUniversalTime();
        var rightModified = right.LastModifiedUtc.ToUniversalTime();
        if (leftModified > rightModified)
            return ActionReason.NewerLeft;
        if (rightModified > leftModified)
            return ActionReason.NewerRight;

        if (left.SizeBytes != right.SizeBytes)
            return ActionReason.SizeDiffers;

        if (!string.IsNullOrWhiteSpace(left.Checksum) &&
            !string.IsNullOrWhiteSpace(right.Checksum) &&
            !string.Equals(left.Checksum, right.Checksum, StringComparison.OrdinalIgnoreCase))
        {
            return ActionReason.HashDiffers;
        }

        return ActionReason.HashDiffers;
    }

    private static SyncAction Copy(DiffEntry entry, ManifestFileEntry source, ManifestFileEntry? destination,
        SyncActionType type, ActionReason reason) =>
        new()
        {
            ActionId = PlaceholderId,
            RelativePath = entry.RelativePath,
            Type = type,
            Reason = reason,
            ExpectedSizeBytes = source.SizeBytes,
            ExpectedLastModifiedUtc = source.LastModifiedUtc,
            ExpectedChecksum = source.Checksum,
            ExpectedChecksumAlgorithm = source.ChecksumAlgorithm,
            ExpectedDestinationSizeBytes = destination?.SizeBytes,
            ExpectedDestinationLastModifiedUtc = destination?.LastModifiedUtc,
            ExpectedDestinationChecksum = destination?.Checksum,
            ExpectedDestinationChecksumAlgorithm = destination?.ChecksumAlgorithm
        };

    private static SyncAction Skip(DiffEntry entry, ManifestFileEntry file, ActionReason reason) =>
        new()
        {
            ActionId = PlaceholderId,
            RelativePath = entry.RelativePath,
            Type = SyncActionType.Skip,
            Reason = reason,
            Approval = PlanActionApproval.Ignore,
            ExpectedSizeBytes = file.SizeBytes,
            ExpectedLastModifiedUtc = file.LastModifiedUtc,
            ExpectedChecksum = file.Checksum,
            ExpectedChecksumAlgorithm = file.ChecksumAlgorithm
        };

    private static SyncAction NameConflict(DiffEntry entry)
    {
        var source = entry.Left ?? entry.Right!;
        var side = entry.Left is not null ? "left" : "right";
        return Skip(entry, source, ActionReason.NameConflict) with
        {
            Message = ManifestNameConflictClassifier.MessageForSide(side)
        };
    }
}
