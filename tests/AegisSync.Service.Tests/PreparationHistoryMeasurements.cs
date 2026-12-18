using System.Diagnostics;

namespace AegisSync.Service.Tests;

public sealed class PreparationHistoryMeasurements
{
    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(1000)]
    public async Task ScanEfficiency_HistoryListsAndReadsSummariesOnlyForDifferingPaths(int unrelatedRuns)
    {
        var ct = TestContext.Current.CancellationToken;
        using var sandbox = new TempDirectory();
        var jobsRoot = Path.Combine(sandbox.Root, "jobs");
        Directory.CreateDirectory(jobsRoot);
        var clock = new SystemClock();
        var storage = new FileSystemJobStore(jobsRoot, clock);
        var fs = new SystemFileSystem();
        var pair = new FolderPair
        {
            Id = "pair", DisplayName = "History sample", SyncMode = SyncMode.TwoWay, CompareMode = CompareMode.Checksum,
            LeftPath = Directory.CreateDirectory(Path.Combine(sandbox.Root, "left")).FullName,
            RightPath = Directory.CreateDirectory(Path.Combine(sandbox.Root, "right")).FullName
        };
        var left = Inventory(pair.LeftPath, 'a');
        var same = Inventory(pair.RightPath, 'a');
        var changed = Inventory(pair.RightPath, 'b');
        for (var index = 0; index < unrelatedRuns; index += 2)
        {
            var group = Guid.NewGuid();
            Directory.CreateDirectory(Path.Combine(jobsRoot, "_groups", $"group-{group:N}"));
            await StoreJobAsync(GroupedRunId.Create(group, 0), "unrelated");
            await StoreJobAsync($"unrelated-{index}", "unrelated");
        }

        var measured = new HistoryReads(storage);
        var review = new TwoWayReviewService(new FileTwoWayBaselineStore(jobsRoot), clock,
            EndpointPathNamespaces.Shared, history: new(measured, fs));
        Assert.Empty((await review.PrepareAsync(pair, "history-sample", left, same, null, ct)).Actions);
        Assert.Equal(0, measured.Listings);
        Assert.Equal(0, measured.SummaryReads);

        Assert.True(Assert.Single((await review.PrepareAsync(pair, "history-sample", left, changed, null, ct)).Actions).TwoWayReview!.NeedsResolution);
        Assert.Equal(1, measured.Listings);
        Assert.Equal(unrelatedRuns, measured.SummaryReads);
        Assert.Equal(0, measured.MetadataReads);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{unrelatedRuns} unrelated runs: matching 0 listings; differing {measured.Listings} listing, " +
            $"{measured.SummaryReads} summary reads, {measured.MetadataReads} direct metadata reads, " +
            $"{measured.ListTime.TotalMilliseconds:F2} ms, {measured.ListAllocatedBytes:N0} managed bytes allocated on listing thread.");

        if (unrelatedRuns == 0)
        {
            var unreadable = await StoreJobAsync("unreadable-relevant-run", "history-sample");
            measured.UnreadableRun = unreadable.RunId;
            var uncertain = await review.PrepareAsync(pair, "history-sample", left, changed, null, ct);
            Assert.True(Assert.Single(uncertain.Actions).TwoWayReview!.NeedsResolution);
            Assert.Equal(1, measured.MetadataReads);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            measured.BeforeList = cancel.Cancel;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                review.PrepareAsync(pair, "history-sample", left, changed, null, cancel.Token));
        }

        ManifestDocument Inventory(string path, char digest) => new(
            new ManifestHeader
            {
                RunId = Guid.NewGuid().ToString("N"), FolderPairId = pair.Id, RootPath = path,
                ObservedRoot = fs.ObserveSyncRoot(path), ScannedAt = clock.UtcNow
            },
            [new ManifestFileEntry
            {
                RelativePath = RelativeFilePath.Parse("file.txt"), SizeBytes = 10, LastModifiedUtc = DateTimeOffset.UnixEpoch,
                Checksum = new string(digest, 64), ChecksumAlgorithm = "SHA-256"
            }],
            [], new ManifestFooter { TotalFiles = 1, TotalDirectories = 0, CompletedAt = clock.UtcNow });

        async Task<JobHandle> StoreJobAsync(string id, string definition)
        {
            var job = await storage.CreateJobAsync(new SyncPlan
            {
                RunIdCandidate = id, JobDefinitionId = definition, ReviewedFolderPairId = pair.Id,
                LeftRoot = pair.LeftPath, RightRoot = pair.RightPath, SyncMode = SyncMode.OneWayLeftToRight,
                CompareMode = CompareMode.Fast, GeneratedAt = clock.UtcNow, Actions = []
            }, cancellationToken: ct, folderPairId: pair.Id);
            await storage.UpdateStatusAsync(job, JobStatus.Completed, ct);
            return job;
        }
    }

    private sealed class HistoryReads(FileSystemJobStore storage) : IJobStore
    {
        public int Listings { get; private set; }
        public int SummaryReads { get; private set; }
        public int MetadataReads { get; private set; }
        public TimeSpan ListTime { get; private set; }
        public long ListAllocatedBytes { get; private set; }
        public string? UnreadableRun { get; set; }
        public Action? BeforeList { get; set; }

        public async Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken ct = default)
        {
            BeforeList?.Invoke();
            Listings++;
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var started = Stopwatch.GetTimestamp();
            // The uncontended pass stays synchronous. A file wait can resume on another thread.
            var listingThread = Environment.CurrentManagedThreadId;
            var result = await storage.ListJobsAsync(ct);
            ListTime += Stopwatch.GetElapsedTime(started);
            if (listingThread == Environment.CurrentManagedThreadId)
                ListAllocatedBytes += GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            SummaryReads += result.Count;
            return result;
        }

        public Task<JobMetadata> ReadMetadataAsync(string runId, CancellationToken ct = default)
        {
            MetadataReads++;
            if (runId == UnreadableRun)
                throw new IOException("Fixture made the newer history record unavailable.");
            return storage.ReadMetadataAsync(runId, ct);
        }

        public Task<JobHandle> LoadJobAsync(string runId, CancellationToken ct = default) => storage.LoadJobAsync(runId, ct);
        public Task<RunReport?> ReadPublishedReportAsync(JobHandle job, CancellationToken ct = default) => storage.ReadPublishedReportAsync(job, ct);

        public Task<JobHandle> CreateJobAsync(SyncPlan plan, string? profileId = null, string? displayName = null,
            CancellationToken ct = default, string? folderPairId = null, JobExecutionDispatchProof? dispatchProof = null,
            JobRecoveryContext? recovery = null) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateStatusAsync(JobHandle job, JobStatus status, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateExecutionDispatchProofAsync(JobHandle job, JobExecutionDispatchProof proof, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task WriteCurrentStateAsync(JobHandle job, IReadOnlyList<ActionCurrentState> states, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task WriteReportAsync(JobHandle job, string name, string content, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
