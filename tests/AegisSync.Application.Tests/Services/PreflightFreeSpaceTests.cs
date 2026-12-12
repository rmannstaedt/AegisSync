namespace AegisSync.Application.Tests;

// Verifies preflight free space behavior against its callers' expectations.
public class PreflightFreeSpaceTests
{
    private static SyncProfile ProfileWithPair(string left, string right, string id = "p") =>
        new()
        {
            Id = "p1",
            Name = "Test",
            FolderPairs =
            [
                new FolderPair { Id = id, LeftPath = left, RightPath = right, IsEnabled = true }
            ]
        };

    private static SyncPlan PlanWith(string leftRoot, string rightRoot, params (string Rel, long Bytes)[] copies)
    {
        var actions = new List<SyncAction>();
        var nextId = 1;
        foreach (var (rel, bytes) in copies)
        {
            actions.Add(new SyncAction
            {
                ActionId = $"act-{nextId++:D4}",
                RelativePath = RelativeFilePath.Parse(rel),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.MissingRight,
                ExpectedSizeBytes = bytes
            });
        }
        return new SyncPlan
        {
            RunIdCandidate = "test",
            LeftRoot = leftRoot,
            RightRoot = rightRoot,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = actions
        };
    }

    [Fact]
    public void Run_NoPlan_RaisesWarning_WhenBelowRecommendedFloor()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        fs.AddDirectory(@"C:\Right");
        fs.AddDirectory(@"C:\Jobs");
        fs.AvailableFreeSpaceByRoot[@"C:\"] = 512L * 1024 * 1024; // 512 MiB
        var profile = ProfileWithPair(@"C:\Left", @"C:\Right");

        var results = new PreflightService(fs).Run(profile, @"C:\Jobs");

        var warning = Assert.Single(results, r => r.Code == "PREFLIGHT_LOW_FREE_SPACE");
        Assert.Equal(PreflightSeverity.Warning, warning.Severity);
        Assert.Contains("below the recommended floor", warning.Message);
        Assert.Contains("continue to plan review", warning.Message);
        Assert.DoesNotContain(results, r => r.Code == "PREFLIGHT_INSUFFICIENT_FREE_SPACE");
    }

    [Fact]
    public void Run_NoPlan_RaisesWarning_WhenBetweenOneAndTwoGiB()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        fs.AddDirectory(@"C:\Right");
        fs.AddDirectory(@"C:\Jobs");
        fs.AvailableFreeSpaceByRoot[@"C:\"] = 1536L * 1024 * 1024; // 1.5 GiB
        var profile = ProfileWithPair(@"C:\Left", @"C:\Right");

        var results = new PreflightService(fs).Run(profile, @"C:\Jobs");

        Assert.Contains(results, r => r.Code == "PREFLIGHT_LOW_FREE_SPACE"
            && r.Severity == PreflightSeverity.Warning);
        Assert.DoesNotContain(results, r => r.Code == "PREFLIGHT_INSUFFICIENT_FREE_SPACE");
    }

    [Fact]
    public void Run_NoPlan_AmpleFreeSpace_NoFreeSpaceWarnings()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        fs.AddDirectory(@"C:\Right");
        fs.AddDirectory(@"C:\Jobs");
        fs.AvailableFreeSpaceByRoot[@"C:\"] = 10L * 1024 * 1024 * 1024; // 10 GiB
        var profile = ProfileWithPair(@"C:\Left", @"C:\Right");

        var results = new PreflightService(fs).Run(profile, @"C:\Jobs");

        Assert.DoesNotContain(results, r =>
            r.Code is "PREFLIGHT_INSUFFICIENT_FREE_SPACE" or "PREFLIGHT_LOW_FREE_SPACE");
    }

    [Fact]
    public void Run_WithDestinationCapacityEstimate_RaisesError_WhenEstimatePlusBufferExceedsFree()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        fs.AddDirectory(@"C:\Right");
        fs.AddDirectory(@"C:\Jobs");
        fs.AvailableFreeSpaceByRoot[@"C:\"] = 500L * 1024 * 1024; // 500 MiB
        var profile = ProfileWithPair(@"C:\Left", @"C:\Right");

        var results = new PreflightService(fs).Run(
            profile,
            @"C:\Jobs",
            destinationCapacityEstimate: new DestinationCapacityEstimate(
                2L * 1024 * 1024 * 1024,
                "the destination is empty, so the source file set"));

        var err = Assert.Single(results, r => r.Code == "PREFLIGHT_INSUFFICIENT_FREE_SPACE");
        Assert.Equal(PreflightSeverity.Error, err.Severity);
        Assert.Contains("source file set", err.Message);
        Assert.Contains("2 GB", err.Message);
        Assert.Contains("1 MB", err.Message);
    }

    [Fact]
    public void Run_WithDestinationCapacityEstimate_AmpleSpace_NoFreeSpaceFindings()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        fs.AddDirectory(@"C:\Right");
        fs.AddDirectory(@"C:\Jobs");
        fs.AvailableFreeSpaceByRoot[@"C:\"] = 3L * 1024 * 1024 * 1024; // 3 GiB
        var profile = ProfileWithPair(@"C:\Left", @"C:\Right");

        var results = new PreflightService(fs).Run(
            profile,
            @"C:\Jobs",
            destinationCapacityEstimate: new DestinationCapacityEstimate(
                2L * 1024 * 1024 * 1024,
                "the destination is empty, so the source file set"));

        Assert.DoesNotContain(results, r =>
            r.Code is "PREFLIGHT_INSUFFICIENT_FREE_SPACE" or "PREFLIGHT_LOW_FREE_SPACE");
    }

    [Fact]
    public void Run_WithPlan_RaisesError_WhenPlanExceedsAvailableSpace()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        fs.AddDirectory(@"C:\Right");
        fs.AddDirectory(@"C:\Jobs");
        fs.AvailableFreeSpaceByRoot[@"C:\"] = 10L * 1024 * 1024 * 1024; // 10 GiB

        var profile = ProfileWithPair(@"C:\Left", @"C:\Right");
        var plan = PlanWith(@"C:\Left", @"C:\Right",
            ("a.bin", 8L * 1024 * 1024 * 1024),
            ("b.bin", 5L * 1024 * 1024 * 1024));

        var results = new PreflightService(fs).Run(profile, @"C:\Jobs", plan);

        var err = Assert.Single(results, r => r.Code == "PREFLIGHT_INSUFFICIENT_FREE_SPACE");
        Assert.Equal(PreflightSeverity.Error, err.Severity);
        Assert.Contains("does not have enough usable free space", err.Message);
    }

    [Fact]
    public void Run_WithPlan_AmpleSpace_NoFreeSpaceFindings()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        fs.AddDirectory(@"C:\Right");
        fs.AddDirectory(@"C:\Jobs");
        fs.AvailableFreeSpaceByRoot[@"C:\"] = 10L * 1024 * 1024 * 1024; // 10 GiB

        var profile = ProfileWithPair(@"C:\Left", @"C:\Right");
        var plan = PlanWith(@"C:\Left", @"C:\Right", ("a.bin", 1024L * 1024)); // 1 MiB

        var results = new PreflightService(fs).Run(profile, @"C:\Jobs", plan);

        Assert.DoesNotContain(results, r =>
            r.Code is "PREFLIGHT_INSUFFICIENT_FREE_SPACE" or "PREFLIGHT_LOW_FREE_SPACE");
    }

    [Fact]
    public void Run_WithPlan_FreeSpaceMessageUsesPlanSizingPhrase()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        fs.AddDirectory(@"C:\Right");
        fs.AddDirectory(@"C:\Jobs");
        fs.AvailableFreeSpaceByRoot[@"C:\"] = 100L * 1024 * 1024; // 100 MiB

        var profile = ProfileWithPair(@"C:\Left", @"C:\Right");
        var plan = PlanWith(@"C:\Left", @"C:\Right", ("big.bin", 200L * 1024 * 1024)); // 200 MiB

        var results = new PreflightService(fs).Run(profile, @"C:\Jobs", plan);

        var err = Assert.Single(results, r => r.Code == "PREFLIGHT_INSUFFICIENT_FREE_SPACE");
        Assert.Contains("approved copy data on this volume totals 200 MB", err.Message);
        Assert.Contains("MB", err.Message);
        Assert.DoesNotContain("MiB", err.Message);
    }

    [Fact]
    public void Run_WithMissingDestination_StillChecksTargetVolumeFreeSpace()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        fs.AddDirectory(@"C:\ExistingParent");
        fs.AddDirectory(@"C:\Jobs");
        fs.AvailableFreeSpaceByRoot[@"C:\"] = 100L * 1024 * 1024; // 100 MiB

        var profile = ProfileWithPair(@"C:\Left", @"C:\ExistingParent\NewRight");
        var plan = PlanWith(@"C:\Left", @"C:\ExistingParent\NewRight",
            ("big.bin", 200L * 1024 * 1024)); // 200 MiB

        var results = new PreflightService(fs).Run(profile, @"C:\Jobs", plan);

        Assert.Contains(results, r => r.Code == "PREFLIGHT_RIGHT_MISSING"
            && r.Severity == PreflightSeverity.Warning);
        var err = Assert.Single(results, r => r.Code == "PREFLIGHT_INSUFFICIENT_FREE_SPACE");
        Assert.Equal(@"C:\ExistingParent\NewRight", err.Subject);
    }

    [Fact]
    public void Run_WithPlan_WhenOnlySafeScheduleRequiresReordering_BlocksUntilExecutionOrderCanBeApplied()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        fs.AddDirectory(@"C:\Right");
        fs.AddDirectory(@"C:\Jobs");
        fs.AvailableFreeSpaceByRoot[@"C:\"] = 5L * 1024 * 1024; // 5 MiB

        var profile = ProfileWithPair(@"C:\Left", @"C:\Right");
        var plan = new SyncPlan
        {
            RunIdCandidate = "test",
            LeftRoot = @"C:\Left",
            RightRoot = @"C:\Right",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "copy",
                    RelativePath = RelativeFilePath.Parse("copy.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = 7L * 1024 * 1024
                },
                new SyncAction
                {
                    ActionId = "shrink",
                    RelativePath = RelativeFilePath.Parse("old.bin"),
                    Type = SyncActionType.CopyOverwrite,
                    Reason = ActionReason.NewerLeft,
                    ExpectedSizeBytes = 4L * 1024 * 1024,
                    ExpectedDestinationSizeBytes = 10L * 1024 * 1024
                }
            ]
        };

        var results = new PreflightService(fs).Run(profile, @"C:\Jobs", plan);

        var err = Assert.Single(results, r => r.Code == "PREFLIGHT_DESTINATION_SPACE_REORDER_REQUIRED");
        Assert.Equal(PreflightSeverity.Error, err.Severity);
        Assert.Contains("different order", err.Message);
    }

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1024L, "1 KB")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(1024L * 1024, "1 MB")]
    [InlineData(1024L * 1024 * 1024, "1 GB")]
    [InlineData(2560L * 1024 * 1024, "2.5 GB")]
    public void FormatBytes_UsesFileManagerBinaryUnits(long bytes, string expected)
    {
        Assert.Equal(expected, PreflightService.FormatBytes(bytes));
    }
}
