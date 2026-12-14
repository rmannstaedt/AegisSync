namespace AegisSync.Application.Tests;

// Checks root availability and other conditions that affect preparation or execution.
public class PreflightServiceTests
{
    private static SyncProfile Build(params FolderPair[] pairs) => new()
    {
        Id = "p1",
        Name = "Test",
        FolderPairs = pairs
    };

    [Theory]
    [InlineData(SyncMode.OneWayLeftToRight, @"C:\Left", @"C:\Right", "PREFLIGHT_LEFT_MISSING")]
    [InlineData(SyncMode.OneWayRightToLeft, @"C:\Right", @"C:\Left", "PREFLIGHT_RIGHT_MISSING")]
    public void Run_MissingAuthoritativeRoot_ErrorsForEnabledPair(
        SyncMode direction, string source, string destination, string expectedCode)
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(destination);
        var profile = Build(new FolderPair
        {
            Id = "p",
            LeftPath = @"C:\Left",
            RightPath = @"C:\Right",
            SyncMode = direction,
            IsEnabled = true
        });

        var results = new PreflightService(fs).Run(profile, @"C:\Jobs");
        var issue = Assert.Single(results, r => r.Code == expectedCode);
        Assert.Equal(PreflightSeverity.Error, issue.Severity);
        Assert.Equal("Source folder does not exist.", issue.Message);
        Assert.Equal(source, issue.Subject);
        Assert.DoesNotContain("Pair", issue.Message);
    }

    [Fact]
    public void Run_RightMissing_WarnsNotErrors()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        var profile = Build(new FolderPair
        {
            Id = "p",
            LeftPath = @"C:\Left",
            RightPath = @"C:\Right",
            IsEnabled = true
        });

        var results = new PreflightService(fs).Run(profile, @"C:\Jobs");
        var issue = Assert.Single(results, r => r.Code == "PREFLIGHT_RIGHT_MISSING");
        Assert.Equal(PreflightSeverity.Warning, issue.Severity);
        Assert.Equal("Destination folder does not exist. AegisSync will create it when the run starts.", issue.Message);
        Assert.Equal(@"C:\Right", issue.Subject);
        Assert.DoesNotContain("Pair", issue.Message);
    }

    [Fact]
    public void Run_DisabledPair_IsNotChecked()
    {
        var fs = new FakeFileSystem();
        var profile = Build(new FolderPair
        {
            Id = "p",
            LeftPath = @"C:\Left",
            RightPath = @"C:\Right",
            IsEnabled = false
        });

        var results = new PreflightService(fs).Run(profile, @"C:\Jobs");
        // No pair-level checks should fire for a disabled pair.
        Assert.DoesNotContain(results, r =>
            r.Code is "PREFLIGHT_LEFT_MISSING" or "PREFLIGHT_RIGHT_MISSING" or "PREFLIGHT_LOW_FREE_SPACE");
    }

    [Fact]
    public void Run_JobRootMissing_DoesNotEmitInfo()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        fs.AddDirectory(@"C:\Right");
        var profile = Build(new FolderPair
        {
            Id = "p",
            LeftPath = @"C:\Left",
            RightPath = @"C:\Right",
            IsEnabled = true
        });

        var results = new PreflightService(fs).Run(profile, @"C:\NoSuchJobs");
        Assert.DoesNotContain(results, r => r.Code == "PREFLIGHT_JOB_ROOT_WILL_BE_CREATED");
    }

    [Fact]
    public void Run_NoErrorRowsForValidProfile()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        fs.AddDirectory(@"C:\Right");
        fs.AddDirectory(@"C:\Jobs");
        var profile = Build(new FolderPair
        {
            Id = "p",
            LeftPath = @"C:\Left",
            RightPath = @"C:\Right",
            IsEnabled = true
        });

        var results = new PreflightService(fs).Run(profile, @"C:\Jobs");
        Assert.DoesNotContain(results, r => r.Severity == PreflightSeverity.Error);
    }

    [Fact]
    public void Run_ProfileWithEndpoints_RequiresReachableEndpointJobRoots()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Left");
        fs.AddDirectory(@"C:\Right");
        fs.AddDirectory(@"C:\Jobs");
        var profile = new SyncProfile
        {
            Id = "p1",
            Name = "Test",
            FolderPairs =
            [
                new FolderPair
                {
                    Id = "p",
                    LeftPath = @"C:\Left",
                    RightPath = @"C:\Right",
                    IsEnabled = true,
                    RightEndpointId = "aegis"
                }
            ],
            Endpoints = [new EndpointDefinition { Id = "aegis", MachineName = "AEGIS" }]
        };

        var missing = new PreflightService(fs).Run(profile, @"C:\Jobs");
        Assert.Contains(missing, r => r.Code == "PREFLIGHT_ENDPOINT_JOBS_NOT_CONFIGURED"
            && r.Severity == PreflightSeverity.Error);

        fs.AddDirectory(@"C:\EndpointJobs");
        var reachable = new PreflightService(fs).Run(
            profile,
            @"C:\Jobs",
            endpointJobRoots: EndpointJobRootMap.FromDictionary(
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["aegis"] = @"C:\EndpointJobs"
                }));
        Assert.Contains(reachable, r => r.Code == "PREFLIGHT_ENDPOINT_JOBS_REACHABLE"
            && r.Severity == PreflightSeverity.Info);
    }
}
