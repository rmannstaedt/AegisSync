namespace AegisSync.Application.Tests;

public sealed class WizardEngineServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    [Fact]
    public async Task ScanAsync_WhenMissingFolderAllowed_WritesEmptyManifest()
    {
        var manifestWriter = new FakeManifestWriter();
        var service = CreateService(manifestWriter: manifestWriter);
        var workspace = new WizardWorkspaceOptions(@"C:\Jobs", @"C:\Scratch", @"C:\EndpointJobs");

        var result = await service.ScanAsync(
            new ScanRequestDto(@"C:\Missing", Hash: true, AllowMissingAsEmpty: true),
            workspace);

        Assert.Equal(0, result.FileCount);
        Assert.Equal(0, result.ErrorCount);
        Assert.Equal(0, result.TotalBytes);
        Assert.Equal(@"C:\Missing", manifestWriter.WrittenHeader!.RootPath);
        Assert.Equal(0, manifestWriter.WrittenFooter!.TotalFiles);
    }

    [Fact]
    public async Task ScanAsync_SameFolderAndTimestamp_UsesDistinctManifestPaths()
    {
        var service = CreateService();
        var workspace = new WizardWorkspaceOptions(@"C:\Jobs", @"C:\Scratch", @"C:\EndpointJobs");

        var first = await service.ScanAsync(
            new ScanRequestDto(@"C:\Missing\Large Files", Hash: true, AllowMissingAsEmpty: true),
            workspace);
        var second = await service.ScanAsync(
            new ScanRequestDto(@"D:\Other\Large Files", Hash: true, AllowMissingAsEmpty: true),
            workspace);

        Assert.NotEqual(first.ManifestPath, second.ManifestPath);
        Assert.StartsWith(@"C:\Scratch\20260102T030405000-Large Files-", first.ManifestPath);
        Assert.EndsWith(".manifest.jsonl", first.ManifestPath);
        Assert.EndsWith(".manifest.jsonl", second.ManifestPath);
    }

    [Fact]
    public async Task PlanAsync_BuildsPlanAndPersistsResult()
    {
        var leftManifest = Manifest(@"C:\Left",
        [
            new ManifestFileEntry
            {
                RelativePath = RelativeFilePath.Parse("a.txt"),
                SizeBytes = 5,
                LastModifiedUtc = Now,
                Checksum = "abc",
                ChecksumAlgorithm = "SHA-256"
            }
        ]);
        var rightManifest = Manifest(@"C:\Right", []);
        var planWriter = new CapturingPlanWriter();
        var service = CreateService(
            manifestReader: new MapManifestReader(new Dictionary<string, ManifestDocument>
            {
                ["left.manifest.jsonl"] = leftManifest,
                ["right.manifest.jsonl"] = rightManifest
            }),
            planWriter: planWriter);
        var workspace = new WizardWorkspaceOptions(@"C:\Jobs", @"C:\Scratch", @"C:\EndpointJobs");

        var result = await service.PlanAsync(
            new PlanRequestDto("left.manifest.jsonl", "right.manifest.jsonl", "OneWayLeftToRight", "Checksum"),
            workspace);

        Assert.NotNull(planWriter.WrittenPlan);
        Assert.Equal(planWriter.OutputPath, result.PlanPath);
        Assert.Equal(@"C:\Left", result.LeftRoot);
        Assert.Equal(@"C:\Right", result.RightRoot);
        Assert.Equal(1, result.TotalActions);
        Assert.Equal(1, result.CopyNew);
        Assert.Equal("a.txt", Assert.Single(result.Actions).RelativePath);
    }

    private static WizardEngineService CreateService(
        IManifestReader? manifestReader = null,
        IManifestWriter? manifestWriter = null,
        ISyncPlanWriter? planWriter = null)
    {
        var fs = new FakeFileSystem();
        var clock = new FakeClock(Now);
        return new WizardEngineService(
            new ScanService(new FakeFileSystemReader([]), new FakeHashCalculator(), manifestWriter ?? new FakeManifestWriter(), clock),
            manifestReader ?? new MapManifestReader(new Dictionary<string, ManifestDocument>()),
            manifestWriter ?? new FakeManifestWriter(),
            planWriter ?? new CapturingPlanWriter(),
            new StubProfileRepository(),
            new StubPlanReader(),
            new PreflightService(fs),
            fs,
            clock);
    }

    private static ManifestDocument Manifest(string root, IReadOnlyList<ManifestFileEntry> entries) => new(
        new ManifestHeader
        {
            RunId = Guid.NewGuid().ToString("N"),
            FolderPairId = "pair-1",
            RootPath = root,
            ScannedAt = Now
        },
        entries,
        [],
        new ManifestFooter
        {
            TotalFiles = entries.Count,
            TotalErrors = 0,
            CompletedAt = Now
        });

    private sealed class MapManifestReader(
        IReadOnlyDictionary<string, ManifestDocument> manifests) : IManifestReader
    {
        public Task<ManifestDocument> ReadAsync(
            string sourcePath,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(manifests[sourcePath]);
    }

    private sealed class CapturingPlanWriter : ISyncPlanWriter
    {
        public SyncPlan? WrittenPlan { get; private set; }
        public string? OutputPath { get; private set; }

        public Task WriteAsync(
            SyncPlan plan,
            string outputPath,
            CancellationToken cancellationToken = default)
        {
            WrittenPlan = plan;
            OutputPath = outputPath;
            return Task.CompletedTask;
        }
    }

    private sealed class StubPlanReader : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubProfileRepository : IProfileRepository
    {
        public Task<SyncProfile> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task WriteAsync(
            SyncProfile profile,
            string outputPath,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
