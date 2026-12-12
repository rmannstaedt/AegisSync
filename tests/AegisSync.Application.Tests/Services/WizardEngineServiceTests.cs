namespace AegisSync.Application.Tests;

// Checks plan persistence, versioned review and wizard validation errors.
public sealed class WizardEngineServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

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
        var workspace = new WizardWorkspaceOptions(@"C:\Jobs", @"C:\Scratch", EndpointJobRootMap.FromDictionary(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["aegis"] = @"C:\EndpointJobs" }));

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

    [Fact]
    public async Task PlanAsync_NumericCompareMode_Throws()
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
        var service = CreateService(
            manifestReader: new MapManifestReader(new Dictionary<string, ManifestDocument>
            {
                ["left.manifest.jsonl"] = leftManifest,
                ["right.manifest.jsonl"] = rightManifest
            }));
        var workspace = new WizardWorkspaceOptions(@"C:\Jobs", @"C:\Scratch", EndpointJobRootMap.FromDictionary(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["aegis"] = @"C:\EndpointJobs" }));

        var ex = await Assert.ThrowsAsync<WizardEngineValidationException>(() =>
            service.PlanAsync(
                new PlanRequestDto("left.manifest.jsonl", "right.manifest.jsonl", "OneWayLeftToRight", "999"),
                workspace));

        Assert.Equal("unknown-compare-mode", ex.ErrorCode);
    }

    [Fact]
    public async Task PreflightAsync_WithoutProfile_Throws()
    {
        var service = CreateService();
        var workspace = new WizardWorkspaceOptions(
            @"C:\Jobs",
            @"C:\Scratch",
            EndpointJobRootMap.FromDictionary(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["aegis"] = @"C:\EndpointJobs"
            }));

        var ex = await Assert.ThrowsAsync<WizardEngineValidationException>(() =>
            service.PreflightAsync(
                new PreflightRequestDto(ProfilePath: null, PlanPath: null),
                workspace));

        Assert.Equal("profile-required", ex.ErrorCode);
    }

    private static WizardEngineService CreateService(
        IManifestReader? manifestReader = null,
        ISyncPlanWriter? planWriter = null)
    {
        var fs = new FakeFileSystem();
        var clock = new FakeClock(Now);
        return new WizardEngineService(
            manifestReader ?? new MapManifestReader(new Dictionary<string, ManifestDocument>()),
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

    // Supplies repeatable map manifest input without opening production data.
    private sealed class MapManifestReader(
        IReadOnlyDictionary<string, ManifestDocument> manifests) : IManifestReader
    {
        public Task<ManifestDocument> ReadAsync(
            string sourcePath,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(manifests[sourcePath]);
    }

    // Captures plan writer interactions so the test can check the observed inputs.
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

    // Provides a controllable plan reader so the test can exercise its caller in isolation.
    private sealed class StubPlanReader : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    // Provides a controllable profile repository so the test can exercise its caller in isolation.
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
