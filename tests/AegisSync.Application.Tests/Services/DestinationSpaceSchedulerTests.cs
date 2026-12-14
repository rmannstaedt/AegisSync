namespace AegisSync.Application.Tests;

// Verifies destination space scheduler behavior against its callers' expectations.
public sealed class DestinationSpaceSchedulerTests
{
    private const long MiB = 1024L * 1024;
    private const long Buffer = DestinationSpaceScheduler.DefaultMinimumFreeBytes;

    [Fact]
    public void Schedule_CopyNewFailsWhenPayloadWouldBreakMinimumBuffer()
    {
        var fs = FileSystemWithSpace(@"C:\Dest", 10 * MiB + Buffer - 1);
        var scheduler = new DestinationSpaceScheduler(fs);

        var result = scheduler.Schedule([
            Action("act-0001", @"C:\Dest\a.bin", SyncActionType.CopyNew, 10 * MiB, index: 0)
        ]);

        Assert.False(result.IsSafe);
        var finding = Assert.Single(result.Findings);
        Assert.Equal("DESTINATION_SPACE_INSUFFICIENT", finding.Code);
        Assert.Equal(1, finding.MissingBytes);
        Assert.Contains("approved copy data on this volume totals 10 MB", finding.Message);
        Assert.Contains("1 B short", finding.Message);
        Assert.DoesNotContain(@"C:\Dest\a.bin", finding.Message);
        Assert.DoesNotContain("action 'act-0001'", finding.Message);
        Assert.DoesNotContain("MiB", finding.Message);
    }

    [Fact]
    public void Schedule_OriginalOrderSafe_DoesNotRequireReordering()
    {
        var fs = FileSystemWithSpace(@"C:\Dest", 20 * MiB);
        var scheduler = new DestinationSpaceScheduler(fs);

        var result = scheduler.Schedule([
            Action("act-0001", @"C:\Dest\a.bin", SyncActionType.CopyNew, 2 * MiB, index: 0),
            Action("act-0002", @"C:\Dest\b.bin", SyncActionType.CopyNew, 3 * MiB, index: 1)
        ]);

        Assert.True(result.IsSafe);
        Assert.False(result.RequiresReordering);
        Assert.Equal(["act-0001", "act-0002"], result.OrderedActions.Select(a => a.ActionId));
    }

    [Fact]
    public void EndpointBatchReservesIncomingBytesWithoutRelyingOnEarlierOverwrites()
    {
        var scheduler = new DestinationSpaceScheduler(FileSystemWithSpace(@"C:\Dest", 6 * MiB + Buffer));
        var seed = Plan(@"C:\Dest", "first.bin", 4 * MiB);
        var first = seed.Actions[0] with { Type = SyncActionType.CopyOverwrite, ExpectedDestinationSizeBytes = 4 * MiB };
        var plan = seed with
        {
            Actions = [first, first with { ActionId = "act-0002", RelativePath = RelativeFilePath.Parse("second.bin") }]
        };

        Assert.True(scheduler.Schedule(plan).IsSafe);

        var result = scheduler.ScheduleEndpointBatches([plan]);
        Assert.False(result.IsSafe);
        Assert.Equal(2 * MiB, Assert.Single(result.Findings).MissingBytes);
    }

    [Fact]
    public void TwoWayBatchesReserveEachActionsReceivingVolume()
    {
        var fs = FileSystemWithSpace(@"C:\Left", 3 * MiB + Buffer);
        fs.AddDirectory(@"D:\Right");
        fs.AvailableFreeSpaceByRoot[@"D:\"] = 8 * MiB + Buffer;
        var plan = Plan(@"D:\Right", "left.bin", 7 * MiB) with
        {
            LeftRoot = @"C:\Left",
            SyncMode = SyncMode.TwoWay
        };
        var left = plan.Actions[0] with { TwoWayReview = new(EndpointSide.Left, false, false, null, "left") };
        var right = left with
        {
            ActionId = "act-right", RelativePath = RelativeFilePath.Parse("right.bin"), ExpectedSizeBytes = 4 * MiB,
            TwoWayReview = new(EndpointSide.Right, false, false, null, "right")
        };
        var schedule = new DestinationSpaceScheduler(fs).ScheduleEndpointBatches([plan with { Actions = [left, right] }]);
        Assert.False(schedule.IsSafe);
        Assert.Equal(2, schedule.Volumes.Count);
        Assert.Equal(1 * MiB, Assert.Single(schedule.Findings).MissingBytes);
    }

    [Fact]
    public void Schedule_ShrinkingOverwriteCanMakeLaterCopySafe()
    {
        var fs = FileSystemWithSpace(@"C:\Dest", 5 * MiB);
        var scheduler = new DestinationSpaceScheduler(fs);

        var result = scheduler.Schedule([
            Action("copy", @"C:\Dest\copy.bin", SyncActionType.CopyNew, 7 * MiB, index: 0),
            Action("shrink", @"C:\Dest\old.bin", SyncActionType.CopyOverwrite, 4 * MiB, destinationBytes: 10 * MiB, index: 1)
        ]);

        Assert.True(result.IsSafe);
        Assert.True(result.RequiresReordering);
        Assert.Equal(["shrink", "copy"], result.OrderedActions.Select(a => a.ActionId));
    }

    [Fact]
    public void Schedule_IgnoresIgnoredActions()
    {
        var fs = FileSystemWithSpace(@"C:\Dest", 3 * MiB);
        var scheduler = new DestinationSpaceScheduler(fs);

        var result = scheduler.Schedule([
            Action("ignored", @"C:\Dest\ignored.bin", SyncActionType.CopyNew, 100 * MiB, index: 0, approval: PlanActionApproval.Ignore),
            Action("copy", @"C:\Dest\copy.bin", SyncActionType.CopyNew, 2 * MiB, index: 1)
        ]);

        Assert.True(result.IsSafe);
        Assert.Equal(["copy"], result.OrderedActions.Select(a => a.ActionId));
    }

    [Fact]
    public void Schedule_ReportOnlyActionsDoNotReleaseSpace()
    {
        var fs = FileSystemWithSpace(@"C:\Dest", 5 * MiB);
        var scheduler = new DestinationSpaceScheduler(fs);

        var result = scheduler.Schedule([
            Action("report", @"C:\Dest\right-only.bin", SyncActionType.Report, 100 * MiB, destinationBytes: 100 * MiB, index: 0),
            Action("copy", @"C:\Dest\copy.bin", SyncActionType.CopyNew, 5 * MiB, index: 1)
        ]);

        Assert.False(result.IsSafe);
        Assert.Equal("copy", Assert.Single(result.Findings).ActionId);
    }

    [Fact]
    public void Schedule_MultiVolumeEvaluatesEachRootIndependently()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Dest");
        fs.AddDirectory(@"D:\Dest");
        fs.AvailableFreeSpaceByRoot[@"C:\"] = 3 * MiB;
        fs.AvailableFreeSpaceByRoot[@"D:\"] = 5 * MiB;
        var scheduler = new DestinationSpaceScheduler(fs);

        var result = scheduler.Schedule([
            Action("c", @"C:\Dest\c.bin", SyncActionType.CopyNew, 2 * MiB, index: 0),
            Action("d", @"D:\Dest\d.bin", SyncActionType.CopyNew, 4 * MiB, index: 1)
        ]);

        Assert.True(result.IsSafe);
        Assert.Equal(2, result.Volumes.Count);
        Assert.Contains(result.Volumes, v => v.VolumeKey.Equals(@"C:\", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Volumes, v => v.VolumeKey.Equals(@"D:\", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Schedule_MultiplePlansOnSameVolumeAggregatesRequiredSpace()
    {
        var fs = FileSystemWithSpace(@"C:\Dest", 10 * MiB + Buffer);
        var scheduler = new DestinationSpaceScheduler(fs);

        var first = Plan(@"C:\Dest\Photos", "a.bin", 6 * MiB);
        var second = Plan(@"C:\Dest\Docs", "b.bin", 6 * MiB);

        Assert.True(scheduler.Schedule(first).IsSafe);
        Assert.True(scheduler.Schedule(second).IsSafe);

        var result = scheduler.Schedule([first, second]);

        Assert.False(result.IsSafe);
        var finding = Assert.Single(result.Findings);
        Assert.Equal("DESTINATION_SPACE_INSUFFICIENT", finding.Code);
        Assert.Equal("2:act-0001", finding.ActionId);
        Assert.Contains("approved copy data on this volume totals 12 MB", finding.Message);
        Assert.Contains("2 MB short", finding.Message);
        Assert.DoesNotContain(@"C:\Dest\Docs\b.bin", finding.Message);
        Assert.DoesNotContain("2:act-0001", finding.Message);
    }

    [Fact]
    public void Schedule_UnknownSizeFindingUsesDestinationPathNotInternalActionId()
    {
        var fs = FileSystemWithSpace(@"C:\Dest", 10 * MiB);
        var scheduler = new DestinationSpaceScheduler(fs);

        var result = scheduler.Schedule([
            Action("act-0001", @"C:\Dest\unknown.bin", SyncActionType.CopyNew, sourceBytes: null, index: 0)
        ]);

        Assert.False(result.IsSafe);
        var finding = Assert.Single(result.Findings);
        Assert.Equal("DESTINATION_SPACE_SIZE_UNKNOWN", finding.Code);
        Assert.Equal("act-0001", finding.ActionId);
        Assert.Contains("no expected source size", finding.Message);
        Assert.DoesNotContain(@"C:\Dest\unknown.bin", finding.Message);
        Assert.DoesNotContain("act-0001", finding.Message);
    }

    [Fact]
    public void Schedule_MissingDestinationUsesNearestExistingParent()
    {
        var fs = FileSystemWithSpace(@"C:\ExistingParent", 3 * MiB);
        var scheduler = new DestinationSpaceScheduler(fs);

        var result = scheduler.Schedule([
            Action("copy", @"C:\ExistingParent\NewRight\a.bin", SyncActionType.CopyNew, 2 * MiB, index: 0)
        ]);

        Assert.True(result.IsSafe);
        var volume = Assert.Single(result.Volumes);
        Assert.Equal(@"C:\ExistingParent", volume.ProbePath);
    }

    private static FakeFileSystem FileSystemWithSpace(string existingDirectory, long availableBytes)
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(existingDirectory);
        var root = Path.GetPathRoot(existingDirectory) ?? existingDirectory;
        fs.AvailableFreeSpaceByRoot[root] = availableBytes;
        return fs;
    }

    private static DestinationSpaceAction Action(
        string actionId,
        string destinationPath,
        SyncActionType type,
        long? sourceBytes,
        long? destinationBytes = null,
        int index = 0,
        PlanActionApproval approval = PlanActionApproval.Process) =>
        new(
            ActionId: actionId,
            DestinationPath: destinationPath,
            Type: type,
            Approval: approval,
            ExpectedSizeBytes: sourceBytes,
            ExpectedDestinationSizeBytes: destinationBytes,
            OriginalIndex: index);

    private static SyncPlan Plan(string rightRoot, string relativePath, long bytes) => new()
    {
        RunIdCandidate = Guid.NewGuid().ToString("N"),
        LeftRoot = @"C:\Source",
        RightRoot = rightRoot,
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        GeneratedAt = DateTimeOffset.UtcNow,
        Actions =
        [
            new SyncAction
            {
                ActionId = "act-0001",
                RelativePath = RelativeFilePath.Parse(relativePath),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.MissingRight,
                ExpectedSizeBytes = bytes
            }
        ]
    };
}
