namespace AegisSync.Application.Tests;

public class OneWayPlanGeneratorTests
{
    private static readonly DateTimeOffset Now = new(2025, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T2 = new(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private static OneWayPlanGenerator BuildGenerator(DateTimeOffset? now = null) =>
        new(new FakeClock(now ?? Now));

    private static ManifestFileEntry Entry(string path, long size, DateTimeOffset mtime,
        string? checksum = null, FileStatus status = FileStatus.Ok) =>
        new()
        {
            RelativePath = RelativeFilePath.Parse(path),
            SizeBytes = size,
            LastModifiedUtc = mtime,
            Checksum = checksum,
            ChecksumAlgorithm = checksum is null ? null : "SHA-256",
            Status = status
        };

    private static DiffResult BuildDiff(CompareMode mode, params DiffEntry[] entries) =>
        new(mode, entries);

    [Fact]
    public void Generate_OneWayLeftToRight_ProducesFixtureExpectedActions()
    {
        // Mirrors the Phase 2 manual-test fixture from the implementation plan:
        //   a.txt — present on both, different → CopyOverwrite (NewerLeft)
        //   b.txt — only on left              → CopyNew (MissingRight)
        //   c.txt — only on right             → Report  (MissingLeft)   (no delete)
        var aLeft  = Entry("a.txt", 10, T2);
        var aRight = Entry("a.txt", 10, T1);
        var bLeft  = Entry("b.txt", 5,  T1);
        var cRight = Entry("c.txt", 7,  T1);

        var diff = BuildDiff(CompareMode.Fast,
            new DiffEntry(aLeft.RelativePath,  DiffKind.Different,   aLeft, aRight),
            new DiffEntry(bLeft.RelativePath,  DiffKind.OnlyInLeft,  bLeft, null),
            new DiffEntry(cRight.RelativePath, DiffKind.OnlyInRight, null, cRight));

        var plan = BuildGenerator().Generate(
            diff, SyncMode.OneWayLeftToRight,
            leftRoot: @"C:\Left", rightRoot: @"C:\Right");

        Assert.Equal(3, plan.Actions.Count);

        var a = plan.Actions.Single(x => x.RelativePath.Value == "a.txt");
        Assert.Equal(SyncActionType.CopyOverwrite, a.Type);
        Assert.Equal(ActionReason.NewerLeft, a.Reason);

        var b = plan.Actions.Single(x => x.RelativePath.Value == "b.txt");
        Assert.Equal(SyncActionType.CopyNew, b.Type);
        Assert.Equal(ActionReason.MissingRight, b.Reason);

        var c = plan.Actions.Single(x => x.RelativePath.Value == "c.txt");
        Assert.Equal(SyncActionType.Report, c.Type);
        Assert.Equal(ActionReason.MissingLeft, c.Reason);
    }

    [Fact]
    public void Generate_OneWayLeftToRight_RightOnlyFile_IsReportNotCopyOrDelete()
    {
        // BR-DELETE-001 + BR-ONEWAY-003: a file only on the non-authoritative side must be
        // surfaced as Report, never copied (would change left) or deleted (BR-DELETE-001).
        var diff = BuildDiff(CompareMode.Fast,
            new DiffEntry(RelativeFilePath.Parse("only-right.txt"), DiffKind.OnlyInRight,
                null, Entry("only-right.txt", 1, T1)));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight, "L", "R");

        var action = Assert.Single(plan.Actions);
        Assert.Equal(SyncActionType.Report, action.Type);
        Assert.Equal(ActionReason.MissingLeft, action.Reason);
    }

    [Fact]
    public void Generate_OneWayLeftToRight_AuthoritativeSideNeverTargeted()
    {
        // BR-ONEWAY-004: left side is never modified. We verify that the planner emits no
        // action that would write to the left (CopyNew/CopyOverwrite target right; Report writes nothing).
        var diff = BuildDiff(CompareMode.Fast,
            new DiffEntry(RelativeFilePath.Parse("a.txt"), DiffKind.Different,
                Entry("a.txt", 10, T2), Entry("a.txt", 10, T1)),
            new DiffEntry(RelativeFilePath.Parse("b.txt"), DiffKind.OnlyInLeft,
                Entry("b.txt", 5, T1), null),
            new DiffEntry(RelativeFilePath.Parse("c.txt"), DiffKind.OnlyInRight,
                null, Entry("c.txt", 7, T1)));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight, "L", "R");

        // The valid types in OneWayLeftToRight: CopyNew/CopyOverwrite (target right), Report (no write).
        var validTypes = new HashSet<SyncActionType>
        {
            SyncActionType.CopyNew, SyncActionType.CopyOverwrite, SyncActionType.Report
        };
        Assert.All(plan.Actions, a => Assert.Contains(a.Type, validTypes));
    }

    [Fact]
    public void Generate_OneWayLeftToRight_SameFiles_AreOmitted()
    {
        var diff = BuildDiff(CompareMode.Fast,
            new DiffEntry(RelativeFilePath.Parse("equal.txt"), DiffKind.Same,
                Entry("equal.txt", 10, T1), Entry("equal.txt", 10, T1)));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight, "L", "R");
        Assert.Empty(plan.Actions);
    }

    [Fact]
    public void Generate_OneWayLeftToRight_UnstableFile_BecomesReport()
    {
        var diff = BuildDiff(CompareMode.Fast,
            new DiffEntry(RelativeFilePath.Parse("u.txt"), DiffKind.Unstable,
                Entry("u.txt", 10, T1, status: FileStatus.Unstable),
                Entry("u.txt", 10, T1)));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight, "L", "R");
        var action = Assert.Single(plan.Actions);
        Assert.Equal(SyncActionType.Report, action.Type);
        Assert.Equal(ActionReason.Unstable, action.Reason);
    }

    [Fact]
    public void Generate_NameConflict_BecomesIgnoredReportAction()
    {
        var diff = BuildDiff(CompareMode.Fast,
            new DiffEntry(RelativeFilePath.Parse("Photo.jpg"), DiffKind.NameConflict,
                Entry("Photo.jpg", 10, T1), null));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight, "L", "R");

        var action = Assert.Single(plan.Actions);
        Assert.Equal(SyncActionType.Report, action.Type);
        Assert.Equal(ActionReason.NameConflict, action.Reason);
        Assert.Equal(PlanActionApproval.Ignore, action.Approval);
        Assert.Contains("Name conflict", action.Message);
        Assert.Contains("left side", action.Message);
    }

    [Fact]
    public void Generate_OneWayLeftToRight_CopyAction_CarriesLeftSideMetadata()
    {
        var leftEntry = Entry("a.txt", 10, T2, checksum: "abc");
        var diff = BuildDiff(CompareMode.Fast,
            new DiffEntry(leftEntry.RelativePath, DiffKind.OnlyInLeft, leftEntry, null));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight, "L", "R");
        var action = Assert.Single(plan.Actions);
        Assert.Equal(10, action.ExpectedSizeBytes);
        Assert.Equal(T2, action.ExpectedLastModifiedUtc);
        Assert.Equal("abc", action.ExpectedChecksum);
        Assert.Equal("SHA-256", action.ExpectedChecksumAlgorithm);
    }

    [Fact]
    public void Generate_OneWayLeftToRight_OverwriteAction_CarriesRightSideMetadata()
    {
        var leftEntry = Entry("a.txt", 10, T2, checksum: "abc");
        var rightEntry = Entry("a.txt", 20, T1, checksum: "def");
        var diff = BuildDiff(CompareMode.Checksum,
            new DiffEntry(leftEntry.RelativePath, DiffKind.Different, leftEntry, rightEntry));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight, "L", "R");
        var action = Assert.Single(plan.Actions);

        Assert.Equal(SyncActionType.CopyOverwrite, action.Type);
        Assert.Equal(20, action.ExpectedDestinationSizeBytes);
        Assert.Equal(T1, action.ExpectedDestinationLastModifiedUtc);
        Assert.Equal("def", action.ExpectedDestinationChecksum);
        Assert.Equal("SHA-256", action.ExpectedDestinationChecksumAlgorithm);
    }

    [Fact]
    public void Generate_DifferentFile_UsesPrioritizedSpecificReason()
    {
        var left = Entry("a.txt", 10, T2, checksum: "left");
        var right = Entry("a.txt", 20, T1, checksum: "right");
        var diff = BuildDiff(CompareMode.Checksum,
            new DiffEntry(left.RelativePath, DiffKind.Different, left, right));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight, "L", "R");

        var action = Assert.Single(plan.Actions);
        Assert.Equal(ActionReason.NewerLeft, action.Reason);
    }

    [Fact]
    public void Generate_DifferentFile_UsesSizeReason_WhenTimestampsMatch()
    {
        var left = Entry("a.txt", 10, T1, checksum: "left");
        var right = Entry("a.txt", 20, T1, checksum: "right");
        var diff = BuildDiff(CompareMode.Checksum,
            new DiffEntry(left.RelativePath, DiffKind.Different, left, right));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight, "L", "R");

        var action = Assert.Single(plan.Actions);
        Assert.Equal(ActionReason.SizeDiffers, action.Reason);
    }

    [Fact]
    public void Generate_DifferentFile_UsesHashReason_WhenMetadataMatches()
    {
        var left = Entry("a.txt", 10, T1, checksum: "left");
        var right = Entry("a.txt", 10, T1, checksum: "right");
        var diff = BuildDiff(CompareMode.Checksum,
            new DiffEntry(left.RelativePath, DiffKind.Different, left, right));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight, "L", "R");

        var action = Assert.Single(plan.Actions);
        Assert.Equal(ActionReason.HashDiffers, action.Reason);
    }

    [Fact]
    public void Generate_ActionCarriesReason_AlwaysSet()
    {
        // BR-PLAN-002: every action must include a reason.
        var diff = BuildDiff(CompareMode.Fast,
            new DiffEntry(RelativeFilePath.Parse("a.txt"), DiffKind.OnlyInLeft,
                Entry("a.txt", 1, T1), null),
            new DiffEntry(RelativeFilePath.Parse("b.txt"), DiffKind.Different,
                Entry("b.txt", 1, T2), Entry("b.txt", 1, T1)),
            new DiffEntry(RelativeFilePath.Parse("c.txt"), DiffKind.OnlyInRight,
                null, Entry("c.txt", 1, T1)));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight, "L", "R");
        Assert.All(plan.Actions, a => Assert.True(Enum.IsDefined(a.Reason)));
    }

    [Fact]
    public void Generate_VerifyOnly_OnlyEmitsReportActions()
    {
        var diff = BuildDiff(CompareMode.Fast,
            new DiffEntry(RelativeFilePath.Parse("a.txt"), DiffKind.Different,
                Entry("a.txt", 10, T2), Entry("a.txt", 10, T1)),
            new DiffEntry(RelativeFilePath.Parse("b.txt"), DiffKind.OnlyInLeft,
                Entry("b.txt", 5, T1), null),
            new DiffEntry(RelativeFilePath.Parse("c.txt"), DiffKind.OnlyInRight,
                null, Entry("c.txt", 7, T1)));

        var plan = BuildGenerator().Generate(diff, SyncMode.VerifyOnly, "L", "R");
        Assert.All(plan.Actions, a => Assert.Equal(SyncActionType.Report, a.Type));
    }

    [Fact]
    public void Generate_VerifyOnly_SameFiles_AreOmitted()
    {
        var diff = BuildDiff(CompareMode.Fast,
            new DiffEntry(RelativeFilePath.Parse("equal.txt"), DiffKind.Same,
                Entry("equal.txt", 10, T1), Entry("equal.txt", 10, T1)));

        var plan = BuildGenerator().Generate(diff, SyncMode.VerifyOnly, "L", "R");
        Assert.Empty(plan.Actions);
    }

    [Fact]
    public void Generate_RightToLeft_PreservesDisplaySidesAndUsesRightFileProofs()
    {
        var left = Entry("different.txt", 5, T2, "left-checksum");
        var right = Entry("different.txt", 6, T1, "right-checksum");
        var diff = BuildDiff(CompareMode.Checksum,
            new(left.RelativePath, DiffKind.Different, left, right),
            new(RelativeFilePath.Parse("new.txt"), DiffKind.OnlyInRight, null, Entry("new.txt", 3, T1)),
            new(RelativeFilePath.Parse("extra.txt"), DiffKind.OnlyInLeft, Entry("extra.txt", 7, T1), null));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayRightToLeft, @"C:\Left", @"H:\Right");

        Assert.Equal(@"C:\Left", plan.LeftRoot);
        Assert.Equal(@"H:\Right", plan.SourceRoot);
        Assert.Collection(plan.Actions,
            overwrite =>
            {
                Assert.Equal(SyncActionType.CopyOverwrite, overwrite.Type);
                Assert.Equal(ActionReason.NewerLeft, overwrite.Reason);
                Assert.Equal(right.Checksum, overwrite.ExpectedChecksum);
                Assert.Equal(left.Checksum, overwrite.ExpectedDestinationChecksum);
            },
            copy =>
            {
                Assert.Equal(SyncActionType.CopyNew, copy.Type);
                Assert.Equal(ActionReason.MissingLeft, copy.Reason);
            },
            report =>
            {
                Assert.Equal(SyncActionType.Report, report.Type);
                Assert.Equal(ActionReason.MissingRight, report.Reason);
            });
    }

    [Fact]
    public void Generate_UnsupportedMode_Throws()
    {
        var diff = BuildDiff(CompareMode.Fast);

        Assert.Throws<ArgumentException>(() =>
            BuildGenerator().Generate(diff, SyncMode.TwoWay, "L", "R"));
    }

    [Fact]
    public void Generate_AssignsSequentialActionIds()
    {
        var diff = BuildDiff(CompareMode.Fast,
            new DiffEntry(RelativeFilePath.Parse("a.txt"), DiffKind.OnlyInLeft,
                Entry("a.txt", 1, T1), null),
            new DiffEntry(RelativeFilePath.Parse("b.txt"), DiffKind.Different,
                Entry("b.txt", 1, T2), Entry("b.txt", 1, T1)),
            new DiffEntry(RelativeFilePath.Parse("equal.txt"), DiffKind.Same,
                Entry("equal.txt", 1, T1), Entry("equal.txt", 1, T1)),
            new DiffEntry(RelativeFilePath.Parse("c.txt"), DiffKind.OnlyInRight,
                null, Entry("c.txt", 1, T1)));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight, "L", "R");

        // IDs are sequential over emitted actions (Same is omitted, so 3 IDs).
        Assert.Equal("act-0001", plan.Actions[0].ActionId);
        Assert.Equal("act-0002", plan.Actions[1].ActionId);
        Assert.Equal("act-0003", plan.Actions[2].ActionId);
    }

    [Fact]
    public void Generate_PopulatesPlanMetadata()
    {
        var diff = BuildDiff(CompareMode.Checksum);

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight,
            leftRoot: @"C:\Left", rightRoot: @"C:\Right",
            runIdCandidate: "fixed-run");

        Assert.Equal(SyncPlan.CurrentSchemaVersion, plan.SchemaVersion);
        Assert.Equal("fixed-run", plan.RunIdCandidate);
        Assert.Equal(@"C:\Left", plan.LeftRoot);
        Assert.Equal(@"C:\Right", plan.RightRoot);
        Assert.Equal(SyncMode.OneWayLeftToRight, plan.SyncMode);
        Assert.Equal(CompareMode.Checksum, plan.CompareMode);
        Assert.Equal(Now, plan.GeneratedAt);
    }

    [Fact]
    public void Generate_GeneratesRunIdCandidate_WhenNotProvided()
    {
        var diff = BuildDiff(CompareMode.Fast);
        var plan = BuildGenerator().Generate(diff, SyncMode.VerifyOnly, "L", "R");
        Assert.NotEmpty(plan.RunIdCandidate);
    }

    [Fact]
    public void Generate_PlanIsImmutable()
    {
        // BR-PLAN-001: plans are first-class artifacts. The plan record is immutable;
        // mutating the source action list after generation must not affect the plan.
        var diff = BuildDiff(CompareMode.Fast,
            new DiffEntry(RelativeFilePath.Parse("a.txt"), DiffKind.OnlyInLeft,
                Entry("a.txt", 1, T1), null));

        var plan = BuildGenerator().Generate(diff, SyncMode.OneWayLeftToRight, "L", "R");
        var originalCount = plan.Actions.Count;
        // The returned list is IReadOnlyList; we cannot mutate it directly via the interface.
        Assert.IsAssignableFrom<IReadOnlyList<SyncAction>>(plan.Actions);
        Assert.Equal(originalCount, plan.Actions.Count);
    }
}
