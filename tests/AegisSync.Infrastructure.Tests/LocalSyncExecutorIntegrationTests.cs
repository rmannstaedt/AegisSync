using System.Security.Cryptography;
using System.Text;

namespace AegisSync.Infrastructure.Tests;

// Checks real staged copy and destination preservation when checksum verification fails.
public sealed class LocalSyncExecutorIntegrationTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private string LeftRoot => Path.Combine(_dir.Root, "Left");
    private string RightRoot => Path.Combine(_dir.Root, "Right");
    private string JobRoot => Path.Combine(_dir.Root, "Jobs");

    private static string ExpectedSha(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private async Task<JobHandle> CreateJobAndRunPlanAsync(SyncPlan plan)
    {
        var store = new FileSystemJobStore(JobRoot, new SystemClock());
        var job = await store.CreateJobAsync(plan);
        var executor = new LocalSyncExecutor(new SystemFileSystem(),
            new StreamingSha256HashCalculator(), new SystemClock());
        await executor.ExecuteAsync(job);

        var states = await CurrentStateReplay.ReplayAsync(plan, job.EventLog);
        await store.WriteCurrentStateAsync(job, states);
        var clock = new SystemClock();
        var report = await new ReportBuilder(clock).BuildAsync(job);
        await store.WriteReportAsync(job, "report.md", new MarkdownReportWriter().Render(report));
        await store.WriteReportAsync(job, "report.json", new JsonReportWriter().Render(report));
        return job;
    }

    [Fact]
    public async Task ExecutePlan_CopyNew_RealFilesystem_LeftUnchanged()
    {
        Directory.CreateDirectory(LeftRoot);
        Directory.CreateDirectory(RightRoot);

        var bytes = Encoding.UTF8.GetBytes("hello world");
        var srcPath = Path.Combine(LeftRoot, "a.txt");
        File.WriteAllBytes(srcPath, bytes);
        var info = new FileInfo(srcPath);

        var plan = new SyncPlan
        {
            RunIdCandidate = "exec-1",
            LeftRoot = LeftRoot,
            RightRoot = RightRoot,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("a.txt"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = info.Length,
                    ExpectedLastModifiedUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
                    ExpectedChecksum = ExpectedSha(bytes),
                    ExpectedChecksumAlgorithm = "SHA-256"
                }
            ]
        };

        var job = await CreateJobAndRunPlanAsync(plan);

        // Destination has the file with identical bytes.
        var dest = Path.Combine(RightRoot, "a.txt");
        Assert.True(File.Exists(dest));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(dest));

        // Left side is unchanged.
        Assert.Equal(bytes, await File.ReadAllBytesAsync(srcPath));

        // No leftover staging file.
        Assert.False(File.Exists(dest + ".aegissync-part"));

        // Job folder artifacts exist.
        Assert.True(File.Exists(Path.Combine(job.JobFolder, "current-state.json")));
        Assert.True(File.Exists(Path.Combine(job.JobFolder, "reports", "report.md")));
        Assert.True(File.Exists(Path.Combine(job.JobFolder, "reports", "report.json")));
    }

    [Fact]
    public async Task ExecutePlan_HashMismatch_LeavesNoFinalFileAndNoStagingFile()
    {
        Directory.CreateDirectory(LeftRoot);
        Directory.CreateDirectory(RightRoot);

        var bytes = Encoding.UTF8.GetBytes("hello world");
        var srcPath = Path.Combine(LeftRoot, "a.txt");
        File.WriteAllBytes(srcPath, bytes);
        var info = new FileInfo(srcPath);

        var plan = new SyncPlan
        {
            RunIdCandidate = "exec-mismatch",
            LeftRoot = LeftRoot,
            RightRoot = RightRoot,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("a.txt"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = info.Length,
                    ExpectedLastModifiedUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
                    ExpectedChecksum = "00deadbeefcafe"
                }
            ]
        };

        await CreateJobAndRunPlanAsync(plan);

        var dest = Path.Combine(RightRoot, "a.txt");
        Assert.False(File.Exists(dest));
        Assert.False(File.Exists(dest + ".aegissync-part"));
    }

    [Fact]
    public async Task ExecutePlan_CancelledMidCopy_NeverCreatesFinalDestinationFile()
    {
        // Atomic rename invariant: the destination path is only ever touched by the final Move().
        // If the copy is interrupted partway through, the staging file may or may not be around,
        // but the destination path must never contain a partially-written file.
        Directory.CreateDirectory(LeftRoot);
        Directory.CreateDirectory(RightRoot);

        // Large enough that cancellation lands in the middle of the copy.
        var bytes = new byte[32 * 1024 * 1024];
        new Random(99).NextBytes(bytes);
        var srcPath = Path.Combine(LeftRoot, "big.bin");
        await File.WriteAllBytesAsync(srcPath, bytes);
        var info = new FileInfo(srcPath);

        var plan = new SyncPlan
        {
            RunIdCandidate = "exec-cancel",
            LeftRoot = LeftRoot,
            RightRoot = RightRoot,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("big.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = info.Length,
                    ExpectedLastModifiedUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
                    ExpectedChecksum = ExpectedSha(bytes)
                }
            ]
        };

        var store = new FileSystemJobStore(JobRoot, new SystemClock());
        var job = await store.CreateJobAsync(plan);
        var executor = new LocalSyncExecutor(new SystemFileSystem(),
            new StreamingSha256HashCalculator(), new SystemClock());

        using var cts = new CancellationTokenSource();
        cts.CancelAfter(10); // mid-copy

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => executor.ExecuteAsync(job, cts.Token));

        var dest = Path.Combine(RightRoot, "big.bin");
        Assert.False(File.Exists(dest),
            "Destination file must not exist when the copy was interrupted.");
    }

    [Fact]
    public async Task ExecutePlan_RerunOnSyncedState_IsNoOpWithSameRightSide()
    {
        Directory.CreateDirectory(LeftRoot);
        Directory.CreateDirectory(RightRoot);

        var bytes = Encoding.UTF8.GetBytes("idempotent");
        var srcPath = Path.Combine(LeftRoot, "a.txt");
        File.WriteAllBytes(srcPath, bytes);
        var destPath = Path.Combine(RightRoot, "a.txt");
        File.WriteAllBytes(destPath, bytes); // already synced
        var info = new FileInfo(srcPath);

        // Plan generated against an already-synced state would have no actions for "Same"
        // files; a Verify action exercises the no-op path for a file that exists on both sides.
        var plan = new SyncPlan
        {
            RunIdCandidate = "exec-noop",
            LeftRoot = LeftRoot,
            RightRoot = RightRoot,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("a.txt"),
                    Type = SyncActionType.Verify,
                    Reason = ActionReason.Same,
                    ExpectedSizeBytes = info.Length,
                    ExpectedLastModifiedUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
                    ExpectedChecksum = ExpectedSha(bytes)
                }
            ]
        };

        await CreateJobAndRunPlanAsync(plan);

        // Right side unchanged.
        Assert.Equal(bytes, await File.ReadAllBytesAsync(destPath));
    }
}
