using System.Diagnostics;

namespace AegisSync.Service.Tests;

public sealed class PreparationHistoryMeasurements
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 0)]
    [InlineData(1000, 0)]
    [InlineData(2, 10000)]
    [InlineData(100, 1, true)]
    [InlineData(2, 10000, true)]
    public async Task ScanEfficiency_HistoryListsAndReadsSummariesOnlyForDifferingPaths(
        int disjointRuns, int actionsPerRun, bool published = false)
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
        for (var index = 0; index < disjointRuns; index += 2)
        {
            var group = Guid.NewGuid();
            Directory.CreateDirectory(Path.Combine(jobsRoot, "_groups", $"group-{group:N}"));
            await StoreJobAsync(GroupedRunId.Create(group, 0), "unrelated");
            await StoreJobAsync($"unrelated-{index}", "unrelated");
        }

        var planBytes = Directory.EnumerateFiles(jobsRoot, "plan.json", SearchOption.AllDirectories)
            .Sum(path => new FileInfo(path).Length);
        var measured = new HistoryReads(storage);
        var review = new TwoWayReviewService(new FileTwoWayBaselineStore(jobsRoot), clock,
            EndpointPathNamespaces.Shared, history: new(measured, fs));
        Assert.Empty((await review.PrepareAsync(pair, "history-sample", left, same, null, ct)).Actions);
        Assert.Equal(0, measured.Listings);
        Assert.Equal(0, measured.SummaryReads);

        Assert.True(Assert.Single((await review.PrepareAsync(pair, "history-sample", left, changed, null, ct)).Actions).TwoWayReview!.NeedsResolution);
        Assert.Equal(1, measured.Listings);
        Assert.Equal(disjointRuns, measured.SummaryReads);
        Assert.Equal(0, measured.MetadataReads);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{disjointRuns} runs with disjoint action paths and {actionsPerRun} actions each and {planBytes} total plan bytes. " +
            $"Published with shared roots and dispatch approval = {published}. Matching inventories used 0 listings. " +
            $"Differing inventories used {measured.Listings} listing, " +
            $"{measured.SummaryReads} summaries checked against stored plans, {measured.MetadataReads} direct metadata reads, " +
            $"{measured.ListTime.TotalMilliseconds:F2} ms, {measured.ListAllocatedBytes?.ToString("N0") ?? "unmeasured"} managed bytes allocated on listing thread.");

        if (disjointRuns == 0)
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
            var plan = new SyncPlan
            {
                RunIdCandidate = id, JobDefinitionId = definition, ReviewedFolderPairId = pair.Id,
                LeftRoot = pair.LeftPath, RightRoot = pair.RightPath, SyncMode = SyncMode.OneWayLeftToRight,
                CompareMode = CompareMode.Fast, GeneratedAt = clock.UtcNow,
                Actions = Enumerable.Range(0, actionsPerRun).Select(i => new SyncAction
                {
                    ActionId = $"act-{i}", RelativePath = RelativeFilePath.Parse($"unrelated/{i}.bin"),
                    Type = SyncActionType.CopyNew, Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = 10, ExpectedLastModifiedUtc = DateTimeOffset.UnixEpoch
                }).ToArray()
            };
            var dispatch = published ? new JobExecutionDispatchProof
            {
                ProofId = id, CreatedAt = clock.UtcNow, PlanSafetyProofSatisfied = true, DestinationSpaceProofSatisfied = true,
                ExecutorKind = JobExecutionDispatchProof.EndpointPreconditionedExecutorKind,
                PathReservation = new(pair.LeftPath, pair.RightPath), PlanRevision = PlanRevision.Compute(plan)
            } : null;
            var job = await storage.CreateJobAsync(plan, cancellationToken: ct, folderPairId: pair.Id, dispatchProof: dispatch);
            if (!published)
            {
                await storage.UpdateStatusAsync(job, JobStatus.Completed, ct);
                return job;
            }

            // Exercise the published branch with real job, dispatch and report
            // artifacts. No test payload is needed to measure exclusion by identity.
            var report = await new ReportBuilder(clock).BuildAsync(job, ct);
            var outcome = new JobCompletion(Guid.NewGuid(), JobStatus.Failed, report.GeneratedAt, Summary: report.Summary);
            await storage.WriteCompletionAsync(job, outcome, null, ct);
            await storage.WriteReportAsync(job, "report.json", report with
            {
                TerminalStatus = outcome.Status, CompletionRevision = outcome.Revision
            }, new JsonReportWriter(), ct);
            await storage.WriteCompletionAsync(job, outcome, JobActionFailureSummary.From(report.Summary), ct);
            return job;
        }
    }

    private sealed class HistoryReads(FileSystemJobStore storage) : IReviewHistoryStore
    {
        public int Listings { get; private set; }
        public int SummaryReads { get; private set; }
        public int MetadataReads { get; private set; }
        public TimeSpan ListTime { get; private set; }
        public long? ListAllocatedBytes { get; private set; }
        public string? UnreadableRun { get; set; }
        public Action? BeforeList { get; set; }

        public async Task<ReviewHistoryIndex> ReadReviewHistoryAsync(ReviewHistoryQuery query, CancellationToken ct = default)
        {
            BeforeList?.Invoke();
            Listings++;
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var started = Stopwatch.GetTimestamp();
            // Report thread-local allocation only when the entire listing stays on this thread.
            var listingThread = Environment.CurrentManagedThreadId;
            var result = await storage.ReadReviewHistoryAsync(query, ct);
            ListTime += Stopwatch.GetElapsedTime(started);
            if (listingThread == Environment.CurrentManagedThreadId)
                ListAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            Assert.Empty(result.Gaps);
            SummaryReads += result.Inspected;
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
    }
}
