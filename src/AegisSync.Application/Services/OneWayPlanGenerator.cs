namespace AegisSync.Application;

// Plans one-way copies from the authoritative side and reports destination-only files.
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
        if (!syncMode.IsOneWay() && syncMode != SyncMode.VerifyOnly)
            throw new ArgumentException($"Sync mode '{syncMode}' cannot generate a one-way or verify-only plan.", nameof(syncMode));

        var actions = new List<SyncAction>(diff.Entries.Count);
        var nextId = 1;
        var sourceSide = syncMode.SourceSide();

        foreach (var entry in diff.Entries)
        {
            var action = syncMode == SyncMode.VerifyOnly ? MapVerifyOnly(entry) : MapOneWay(entry, sourceSide);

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
            _ when entry.Kind == destinationOnly => Report(entry, destination!, sourceSide.MissingReason()),
            DiffKind.Unstable => UnstableReport(entry),
            DiffKind.NameConflict => NameConflictReport(entry),
            _ => null
        };
    }

    private static SyncAction? MapVerifyOnly(DiffEntry entry) => entry.Kind switch
    {
        DiffKind.Same => null, // VerifyOnly with default scope ignores matching files
        DiffKind.OnlyInLeft => Report(entry, entry.Left!, ActionReason.MissingRight),
        DiffKind.OnlyInRight => Report(entry, entry.Right!, ActionReason.MissingLeft),
        DiffKind.Different => Report(entry, entry.Left!, ReasonForDifferent(entry)),
        DiffKind.Unstable => UnstableReport(entry),
        DiffKind.NameConflict => NameConflictReport(entry),
        _ => null
    };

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

    private static SyncAction Report(DiffEntry entry, ManifestFileEntry file, ActionReason reason) =>
        new()
        {
            ActionId = PlaceholderId,
            RelativePath = entry.RelativePath,
            Type = SyncActionType.Report,
            Reason = reason,
            ExpectedSizeBytes = file.SizeBytes,
            ExpectedLastModifiedUtc = file.LastModifiedUtc,
            ExpectedChecksum = file.Checksum,
            ExpectedChecksumAlgorithm = file.ChecksumAlgorithm
        };

    private static SyncAction UnstableReport(DiffEntry entry) =>
        Report(entry, entry.Left ?? entry.Right!, ActionReason.Unstable);

    private static SyncAction NameConflictReport(DiffEntry entry)
    {
        var source = entry.Left ?? entry.Right!;
        var side = entry.Left is not null ? "left" : "right";
        return Report(entry, source, ActionReason.NameConflict) with
        {
            Approval = PlanActionApproval.Ignore,
            Message = ManifestNameConflictClassifier.MessageForSide(side)
        };
    }
}
