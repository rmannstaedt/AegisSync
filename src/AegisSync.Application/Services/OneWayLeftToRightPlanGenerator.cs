namespace AegisSync.Application;

// Generates a SyncPlan for SyncMode.VerifyOnly or SyncMode.OneWayLeftToRight.
//
// Invariants enforced:
//   BR-ONEWAY-001: Left is authoritative in OneWayLeftToRight.
//   BR-ONEWAY-003: Files only on the non-authoritative side become Report actions, not deletes.
//   BR-ONEWAY-004: The authoritative side is never targeted; no action ever writes to the left.
//   BR-DELETE-001: Deletion is never the default; no Delete actions emitted.
//   BR-PLAN-002: Every action carries a reason.
public sealed class OneWayLeftToRightPlanGenerator
{
    private readonly IClock _clock;

    public OneWayLeftToRightPlanGenerator(IClock clock) => _clock = clock;

    public SyncPlan Generate(
        DiffResult diff,
        SyncMode syncMode,
        string leftRoot,
        string rightRoot,
        string? runIdCandidate = null)
    {
        if (syncMode is not (SyncMode.VerifyOnly or SyncMode.OneWayLeftToRight))
        {
            throw new ArgumentException(
                $"OneWayLeftToRightPlanGenerator does not support sync mode {syncMode}. " +
                $"Use VerifyOnly or OneWayLeftToRight.",
                nameof(syncMode));
        }

        var actions = new List<SyncAction>(diff.Entries.Count);
        var nextId = 1;

        foreach (var entry in diff.Entries)
        {
            var action = syncMode switch
            {
                SyncMode.OneWayLeftToRight => MapOneWay(entry),
                SyncMode.VerifyOnly => MapVerifyOnly(entry),
                _ => null
            };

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

    private static SyncAction? MapOneWay(DiffEntry entry) => entry.Kind switch
    {
        DiffKind.Same => null, // matching files generate no action by default
        DiffKind.OnlyInLeft => CopyFromLeft(entry, SyncActionType.CopyNew, ActionReason.MissingRight),
        DiffKind.Different => CopyFromLeft(entry, SyncActionType.CopyOverwrite, ReasonForDifferent(entry)),
        DiffKind.OnlyInRight => ReportFromRight(entry, ActionReason.MissingLeft),
        DiffKind.Unstable => UnstableReport(entry),
        DiffKind.NameConflict => NameConflictReport(entry),
        _ => null
    };

    private static SyncAction? MapVerifyOnly(DiffEntry entry) => entry.Kind switch
    {
        DiffKind.Same => null, // VerifyOnly with default scope ignores matching files
        DiffKind.OnlyInLeft => ReportFromLeft(entry, ActionReason.MissingRight),
        DiffKind.OnlyInRight => ReportFromRight(entry, ActionReason.MissingLeft),
        DiffKind.Different => ReportFromLeft(entry, ReasonForDifferent(entry)),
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

    private static SyncAction CopyFromLeft(DiffEntry entry, SyncActionType type, ActionReason reason)
    {
        var l = entry.Left!;
        return new SyncAction
        {
            ActionId = PlaceholderId,
            RelativePath = entry.RelativePath,
            Type = type,
            Reason = reason,
            ExpectedSizeBytes = l.SizeBytes,
            ExpectedLastModifiedUtc = l.LastModifiedUtc,
            ExpectedChecksum = l.Checksum,
            ExpectedChecksumAlgorithm = l.ChecksumAlgorithm,
            ExpectedDestinationSizeBytes = entry.Right?.SizeBytes,
            ExpectedDestinationLastModifiedUtc = entry.Right?.LastModifiedUtc,
            ExpectedDestinationChecksum = entry.Right?.Checksum,
            ExpectedDestinationChecksumAlgorithm = entry.Right?.ChecksumAlgorithm
        };
    }

    private static SyncAction ReportFromRight(DiffEntry entry, ActionReason reason)
    {
        var r = entry.Right!;
        return new SyncAction
        {
            ActionId = PlaceholderId,
            RelativePath = entry.RelativePath,
            Type = SyncActionType.Report,
            Reason = reason,
            ExpectedSizeBytes = r.SizeBytes,
            ExpectedLastModifiedUtc = r.LastModifiedUtc,
            ExpectedChecksum = r.Checksum,
            ExpectedChecksumAlgorithm = r.ChecksumAlgorithm
        };
    }

    private static SyncAction ReportFromLeft(DiffEntry entry, ActionReason reason)
    {
        var l = entry.Left!;
        return new SyncAction
        {
            ActionId = PlaceholderId,
            RelativePath = entry.RelativePath,
            Type = SyncActionType.Report,
            Reason = reason,
            ExpectedSizeBytes = l.SizeBytes,
            ExpectedLastModifiedUtc = l.LastModifiedUtc,
            ExpectedChecksum = l.Checksum,
            ExpectedChecksumAlgorithm = l.ChecksumAlgorithm
        };
    }

    private static SyncAction UnstableReport(DiffEntry entry)
    {
        // Prefer left-side metadata if available; fall back to right.
        var source = entry.Left ?? entry.Right!;
        return new SyncAction
        {
            ActionId = PlaceholderId,
            RelativePath = entry.RelativePath,
            Type = SyncActionType.Report,
            Reason = ActionReason.Unstable,
            ExpectedSizeBytes = source.SizeBytes,
            ExpectedLastModifiedUtc = source.LastModifiedUtc,
            ExpectedChecksum = source.Checksum,
            ExpectedChecksumAlgorithm = source.ChecksumAlgorithm
        };
    }

    private static SyncAction NameConflictReport(DiffEntry entry)
    {
        var source = entry.Left ?? entry.Right!;
        var side = entry.Left is not null ? "left" : "right";
        return new SyncAction
        {
            ActionId = PlaceholderId,
            RelativePath = entry.RelativePath,
            Type = SyncActionType.Report,
            Reason = ActionReason.NameConflict,
            Approval = PlanActionApproval.Ignore,
            ExpectedSizeBytes = source.SizeBytes,
            ExpectedLastModifiedUtc = source.LastModifiedUtc,
            ExpectedChecksum = source.Checksum,
            ExpectedChecksumAlgorithm = source.ChecksumAlgorithm,
            Message = ManifestNameConflictClassifier.MessageForSide(side)
        };
    }
}
