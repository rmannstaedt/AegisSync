using System.Runtime.CompilerServices;

namespace AegisSync.Infrastructure.Tests;

// Verifies deep verification performance behavior against its callers' expectations.
public sealed class DeepVerificationPerformanceTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [PerformanceFact]
    public async Task VerifyAsync_LargeRepresentativeSample_CompletesWithExpectedCounts()
    {
        var left = Path.Combine(_dir.Root, "left");
        var right = Path.Combine(_dir.Root, "right");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);

        const int fileCount = 2_000;
        for (var i = 0; i < fileCount; i++)
        {
            var relative = Path.Combine("folder-" + (i % 20).ToString("D2"), $"file-{i:D4}.txt");
            var content = $"AegisSync performance sample {i:D4}";
            var leftPath = Path.Combine(left, relative);
            var rightPath = Path.Combine(right, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(leftPath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(rightPath)!);
            await File.WriteAllTextAsync(leftPath, content);
            await File.WriteAllTextAsync(rightPath, content);
        }

        var service = new DeepVerificationService(
            new FileSystemReader(),
            new StreamingSha256HashCalculator(),
            new SystemClock());

        var report = await service.VerifyAsync(Profile(left, right), "perf-sample");

        Assert.Equal(fileCount, report.Summary.Matched);
        Assert.Equal(0, report.Summary.Problems);
    }

    private static SyncProfile Profile(string left, string right) => new()
    {
        Id = "perf-profile",
        Name = "Performance Profile",
        FolderPairs =
        [
            new FolderPair
            {
                Id = "pair-1",
                DisplayName = "Pair 1",
                LeftPath = left,
                RightPath = right,
                IsEnabled = true
            }
        ]
    };

    // Gates the opt-in scenario so the standard test run stays isolated.
    private sealed class PerformanceFactAttribute : FactAttribute
    {
        public PerformanceFactAttribute(
            [CallerFilePath] string? sourceFilePath = null,
            [CallerLineNumber] int sourceLineNumber = -1)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (!string.Equals(
                Environment.GetEnvironmentVariable("AEGISSYNC_RUN_PERF_TESTS"),
                "1",
                StringComparison.Ordinal))
            {
                Skip = "Set AEGISSYNC_RUN_PERF_TESTS=1 to run representative deep verification performance tests.";
            }
        }
    }
}
