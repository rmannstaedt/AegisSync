namespace AegisSync.Application.Tests;

// Checks the manifest records and counters published during a scan.
public class ScanServiceTests
{
    private static readonly DateTimeOffset FixedTime =
        new(2025, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static (ScanService Service, FakeManifestWriter Writer, FakeHashCalculator Hasher) Build(
        IReadOnlyList<FileSystemEntry>? entries = null,
        FakeHashCalculator? hasher = null,
        DateTimeOffset? now = null)
    {
        var writer = new FakeManifestWriter();
        var hashCalculator = hasher ?? new FakeHashCalculator();
        var service = new ScanService(
            new FakeFileSystemReader(entries ?? []),
            hashCalculator,
            writer,
            new FakeClock(now ?? FixedTime));
        return (service, writer, hashCalculator);
    }

    private static FileSystemEntry MakeEntry(string relative, long size, DateTimeOffset mtime) =>
        new(RelativeFilePath.Parse(relative), @"C:\left\" + relative.Replace('/', '\\'), size, mtime);

    // Supplies capture progress state for scan service.
    private sealed class CaptureProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    // Holds first enumeration reader work at a controlled boundary so the test can observe the in-flight state.
    private sealed class BlockingFirstEnumerationReader(
        IReadOnlyList<FileSystemEntry> entries,
        TaskCompletionSource firstEnumerationStarted,
        TaskCompletionSource firstEnumerationCanFinish) : IFileSystemReader
    {
        private int _enumerationCount;

        public async IAsyncEnumerable<FileSystemEntry> EnumerateAsync(
            string rootPath,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var enumeration = Interlocked.Increment(ref _enumerationCount);
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return entry;
                if (enumeration == 1)
                {
                    firstEnumerationStarted.TrySetResult();
                    await firstEnumerationCanFinish.Task.WaitAsync(cancellationToken);
                }
                else
                {
                    await Task.Yield();
                }
            }
        }
    }

    [Fact]
    public async Task LockedHashIsDeferredUntilOtherFilesFinishAndCountedOnlyOnce()
    {
        var entries = new[] { MakeEntry("held.bin", 2, FixedTime), MakeEntry("free.bin", 4, FixedTime) };
        var (service, writer, hash) = Build(entries);
        hash.OnCompute = (_, _) =>
        {
            if (hash.RequestedPaths.Count == 1)
                throw new FileBusyException("held.bin", new IOException("Sharing violation"));
        };
        var progress = new List<ScanProgress>();
        var summary = await service.ScanAsync(new ScanRequest(@"C:\left", "out", ComputeHash: true),
            TestContext.Current.CancellationToken, new CaptureProgress<ScanProgress>(progress.Add));
        Assert.Equal(new[] { "free.bin", "held.bin" }, writer.WrittenEntries.Select(file => file.RelativePath.Value));
        Assert.Contains(progress, sample => sample.Stage?.Contains("Temporarily locked") == true);
        Assert.Contains(progress, sample => sample.CurrentPath == "free.bin" && sample.FileWait?.Contains("held.bin") == true);
        Assert.Null(progress[^1].FileWait);
        Assert.Equal(3, hash.RequestedPaths.Count);
        Assert.Equal(2, summary.FileCount);
        Assert.Equal(6, summary.TotalBytes);
        Assert.Equal(0, summary.ErrorCount);
    }

    private sealed class ScanClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = FixedTime;
    }

    [Fact]
    public async Task ScanCanResolveALockDuringOtherWorkBeyondTheMinimumWait()
    {
        var clock = new ScanClock();
        var writer = new FakeManifestWriter();
        var hash = new FakeHashCalculator();
        hash.OnCompute = (_, _) =>
        {
            if (hash.RequestedPaths.Count == 1)
                throw new FileBusyException("held.bin", new IOException("Sharing violation"));
            clock.UtcNow = FixedTime.AddHours(4);
        };
        var scan = new ScanService(new FakeFileSystemReader(
            [MakeEntry("held.bin", 2, FixedTime), MakeEntry("free.bin", 4, FixedTime),
             MakeEntry("last.bin", 1, FixedTime)]), hash, writer, clock);
        var summary = await scan.ScanAsync(new ScanRequest(@"C:\left", "out", ComputeHash: true),
            TestContext.Current.CancellationToken);
        Assert.Equal(3, summary.FileCount);
        Assert.Equal(7, summary.TotalBytes);
        Assert.Equal(new[] { "free.bin", "held.bin", "last.bin" },
            writer.WrittenEntries.Select(file => file.RelativePath.Value));
    }

    [Fact]
    public async Task ExpiredScanFileIsNotReopenedAndCannotProduceACompleteComparison()
    {
        var clock = new ScanClock();
        var writer = new FakeManifestWriter();
        var hash = new FakeHashCalculator();
        hash.OnCompute = (_, _) =>
        {
            if (hash.RequestedPaths.Count == 1)
                throw new FileBusyException("held.bin", new IOException("Sharing violation"));
            clock.UtcNow = FixedTime.AddHours(4);
        };
        var scan = new ScanService(new FakeFileSystemReader(
            [MakeEntry("held.bin", 2, FixedTime), MakeEntry("free.bin", 4, FixedTime)]), hash, writer, clock);
        var failure = await Assert.ThrowsAsync<IOException>(() => scan.ScanAsync(
            new ScanRequest(@"C:\left", "out", ComputeHash: true), TestContext.Current.CancellationToken));
        Assert.Contains("held.bin", failure.Message);
        Assert.Equal(2, hash.RequestedPaths.Count);
        Assert.Equal("free.bin", Assert.Single(writer.WrittenEntries).RelativePath.Value);
        Assert.Null(writer.WrittenFooter);
    }

    [Fact]
    public async Task ScanAsync_WritesHeaderWithCorrectFields()
    {
        var (service, writer, _) = Build();
        var request = new ScanRequest(
            RootPath: @"C:\left",
            OutputPath: "manifest.jsonl",
            FolderPairId: "pair-1",
            RunId: "run-abc");

        await service.ScanAsync(request);

        Assert.NotNull(writer.WrittenHeader);
        Assert.Equal("run-abc", writer.WrittenHeader!.RunId);
        Assert.Equal("pair-1", writer.WrittenHeader.FolderPairId);
        Assert.Equal(@"C:\left", writer.WrittenHeader.RootPath);
        Assert.Equal(FixedTime, writer.WrittenHeader.ScannedAt);
    }

    [Fact]
    public async Task ScanAsync_GeneratesRunId_WhenNotProvided()
    {
        var (service, writer, _) = Build();
        var request = new ScanRequest(RootPath: @"C:\left", OutputPath: "manifest.jsonl");

        await service.ScanAsync(request);

        Assert.NotNull(writer.WrittenHeader);
        Assert.NotEmpty(writer.WrittenHeader!.RunId);
    }

    [Fact]
    public async Task ScanAsync_WritesOneEntryPerFile()
    {
        var entries = new[]
        {
            MakeEntry("a.txt", 10, FixedTime),
            MakeEntry("b/c.txt", 20, FixedTime)
        };
        var (service, writer, _) = Build(entries);
        var request = new ScanRequest(RootPath: @"C:\left", OutputPath: "manifest.jsonl");

        await service.ScanAsync(request);

        Assert.Equal(2, writer.WrittenEntries.Count);
        Assert.Equal("a.txt", writer.WrittenEntries[0].RelativePath.Value);
        Assert.Equal("b/c.txt", writer.WrittenEntries[1].RelativePath.Value);
    }

    [Fact]
    public async Task ScanAsync_FooterTotalFilesMatchesEntryCount()
    {
        var entries = new[]
        {
            MakeEntry("a.txt", 1, FixedTime),
            MakeEntry("b.txt", 2, FixedTime),
            MakeEntry("c.txt", 3, FixedTime)
        };
        var (service, writer, _) = Build(entries);

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl"));

        Assert.Equal(3, writer.WrittenFooter!.TotalFiles);
    }

    [Fact]
    public async Task ScanAsync_EmptyFolder_WritesZeroEntries()
    {
        var (service, writer, _) = Build([]);

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl"));

        Assert.Empty(writer.WrittenEntries);
        Assert.Equal(0, writer.WrittenFooter!.TotalFiles);
    }

    [Fact]
    public async Task ScanAsync_PreservesFileSizeAndTimestamp()
    {
        var ts = new DateTimeOffset(2024, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var entries = new[] { MakeEntry("file.txt", 4096, ts) };
        var (service, writer, _) = Build(entries);

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl"));

        var entry = Assert.Single(writer.WrittenEntries);
        Assert.Equal(4096, entry.SizeBytes);
        Assert.Equal(ts, entry.LastModifiedUtc);
    }

    [Fact]
    public async Task ScanAsync_FooterCompletedAt_IsAfterOrEqualToScannedAt()
    {
        var (service, writer, _) = Build();

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl"));

        // FakeClock returns a fixed time, so both timestamps are equal.
        Assert.Equal(writer.WrittenHeader!.ScannedAt, writer.WrittenFooter!.CompletedAt);
    }

    [Fact]
    public async Task ScanAsync_WithoutComputeHash_DoesNotCallHashCalculator()
    {
        var entries = new[] { MakeEntry("a.txt", 1, FixedTime) };
        var (service, writer, hasher) = Build(entries);

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl", ComputeHash: false));

        Assert.Empty(hasher.RequestedPaths);
        var entry = Assert.Single(writer.WrittenEntries);
        Assert.Null(entry.Checksum);
        Assert.Null(entry.ChecksumAlgorithm);
    }

    [Fact]
    public async Task EstimateWorkAsync_CountsMetadataWithoutHashingOrWritingManifest()
    {
        var entries = new[]
        {
            MakeEntry("a.txt", 10, FixedTime),
            MakeEntry("b/c.txt", 20, FixedTime),
            new FileSystemEntry(RelativeFilePath.Parse("blocked"), "", 0, default, "access denied")
        };
        var (service, writer, hasher) = Build(entries);

        var result = await service.EstimateWorkAsync(@"C:\left");

        Assert.Equal(2, result.FileCount);
        Assert.Equal(1, result.ErrorCount);
        Assert.Equal(30, result.TotalBytes);
        Assert.Empty(hasher.RequestedPaths);
        Assert.Null(writer.WrittenHeader);
        Assert.Empty(writer.WrittenEntries);
    }

    [Fact]
    public async Task ScanAsync_WithComputeHash_WritesChecksumAndAlgorithm()
    {
        var entries = new[] { MakeEntry("a.txt", 1, FixedTime) };
        var hasher = new FakeHashCalculator(_ => new HashOutcome("FAKE", "abcdef", FileStatus.Ok));
        var (service, writer, _) = Build(entries, hasher);

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl", ComputeHash: true));

        var entry = Assert.Single(writer.WrittenEntries);
        Assert.Equal("abcdef", entry.Checksum);
        Assert.Equal("FAKE", entry.ChecksumAlgorithm);
        Assert.Equal(FileStatus.Ok, entry.Status);
    }

    [Fact]
    public async Task ScanAsync_WithHashRelativePaths_HashesOnlySelectedFiles()
    {
        var entries = new[]
        {
            MakeEntry("a.txt", 1, FixedTime),
            MakeEntry("b.txt", 1, FixedTime)
        };
        var hasher = new FakeHashCalculator(path => new HashOutcome("FAKE", Path.GetFileName(path), FileStatus.Ok));
        var (service, writer, _) = Build(entries, hasher);

        await service.ScanAsync(new ScanRequest(
            @"C:\left",
            "manifest.jsonl",
            HashRelativePaths: ["b.txt"]));

        Assert.Equal([@"C:\left\b.txt"], hasher.RequestedPaths);
        Assert.Null(writer.WrittenEntries[0].Checksum);
        Assert.Equal("b.txt", writer.WrittenEntries[1].Checksum);
    }

    [Fact]
    public async Task ScanAsync_WithComputeHash_ReportsCurrentFileHashProgress()
    {
        var entries = new[] { MakeEntry("large.bin", 1024, FixedTime) };
        var hasher = new FakeHashCalculator(_ => new HashOutcome("FAKE", "abcdef", FileStatus.Ok))
        {
            OnCompute = (_, progress) => progress?.Report(new HashProgress(512, 1024))
        };
        var (service, _, _) = Build(entries, hasher);
        var reports = new List<ScanProgress>();

        await service.ScanAsync(
            new ScanRequest(@"C:\left", "manifest.jsonl", ComputeHash: true),
            progress: new CaptureProgress<ScanProgress>(reports.Add));

        Assert.Contains(reports, p =>
            p.CurrentPath == "large.bin" &&
            p.BytesProcessed == 512 &&
            p.CurrentItemBytesProcessed == 512 &&
            p.CurrentItemTotalBytes == 1024);
        Assert.Contains(reports, p =>
            p.TotalBytesExpected == 1024 &&
            p.TotalFilesExpected == 1);
        Assert.Contains(reports, p =>
            p.CurrentPath == "large.bin" &&
            p.FilesProcessed == 1 &&
            p.BytesProcessed == 1024 &&
            p.CurrentItemBytesProcessed == 0 &&
            p.CurrentItemTotalBytes is null);
    }

    [Fact]
    public async Task ScanAsync_SelectiveProgressCountsSuccessfulEmptyFilesAndOnlyBytesActuallyRead()
    {
        var entries = new[]
        {
            MakeEntry("skip.bin", 4096, FixedTime), MakeEntry("empty.bin", 0, FixedTime),
            MakeEntry("unstable.bin", 1024, FixedTime)
        };
        var hasher = new FakeHashCalculator(path => path.EndsWith("empty.bin", StringComparison.Ordinal)
            ? new("SHA-256", new string('a', 64), FileStatus.Ok)
            : new("SHA-256", null, FileStatus.Unstable))
        {
            OnCompute = (path, progress) =>
            {
                if (path.EndsWith("unstable.bin", StringComparison.Ordinal))
                {
                    progress?.Report(new HashProgress(512, 1024));
                    progress?.Report(new HashProgress(256, 1024));
                }
            }
        };
        var (service, writer, _) = Build(entries, hasher);
        var reports = new List<ScanProgress>();

        var summary = await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl",
            HashRelativePaths: ["empty.bin", "unstable.bin"]), progress: new CaptureProgress<ScanProgress>(reports.Add));

        Assert.Equal(3, summary.FileCount);
        Assert.Equal(5120, summary.TotalBytes);
        Assert.Null(writer.WrittenEntries[0].Checksum);
        Assert.Equal(FileStatus.Unstable, writer.WrittenEntries[2].Status);
        Assert.Contains(reports, report => report.CurrentPath == "empty.bin" && report.FilesProcessed == 1 && report.BytesProcessed == 0);
        Assert.All(reports, report => Assert.InRange(report.BytesProcessed, 0, 512));
        Assert.Equal(reports.Select(report => report.BytesProcessed).Order(), reports.Select(report => report.BytesProcessed));
        Assert.Equal((1, 512L), (reports[^1].FilesProcessed, reports[^1].BytesProcessed));
    }

    [Fact]
    public async Task ScanAsync_WithComputeHash_StartsHashingBeforeEstimateCompletes()
    {
        var estimateCanFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var estimateStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hashingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new BlockingFirstEnumerationReader(
            [
                MakeEntry("large.bin", 1024, FixedTime),
                MakeEntry("small.bin", 1, FixedTime)
            ],
            estimateStarted,
            estimateCanFinish);
        var hasher = new FakeHashCalculator(_ => new HashOutcome("FAKE", "abcdef", FileStatus.Ok))
        {
            OnCompute = (_, _) => hashingStarted.TrySetResult()
        };
        var service = new ScanService(reader, hasher, new FakeManifestWriter(), new FakeClock(FixedTime));

        var scan = service.ScanAsync(
            new ScanRequest(@"C:\left", "manifest.jsonl", ComputeHash: true),
            progress: new CaptureProgress<ScanProgress>(_ => { }));

        await estimateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await hashingStarted.Task.WaitAsync(TimeSpan.FromMilliseconds(250));

        estimateCanFinish.SetResult();
        await scan;
    }

    [Fact]
    public async Task ScanAsync_WithComputeHash_PassesAbsolutePathToHasher()
    {
        var entries = new[] { MakeEntry("sub/a.txt", 1, FixedTime) };
        var (service, _, hasher) = Build(entries);

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl", ComputeHash: true));

        Assert.Equal(@"C:\left\sub\a.txt", Assert.Single(hasher.RequestedPaths));
    }

    [Fact]
    public async Task ScanAsync_HashOutcomeUnstable_PropagatesStatus()
    {
        var entries = new[] { MakeEntry("a.txt", 1, FixedTime) };
        var hasher = new FakeHashCalculator(_ => new HashOutcome("FAKE", null, FileStatus.Unstable));
        var (service, writer, _) = Build(entries, hasher);

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl", ComputeHash: true));

        var entry = Assert.Single(writer.WrittenEntries);
        Assert.Equal(FileStatus.Unstable, entry.Status);
        Assert.Null(entry.Checksum);
    }

    [Fact]
    public async Task ScanAsync_HashCalculatorThrows_WritesErrorEntryAndContinues()
    {
        var entries = new[]
        {
            MakeEntry("good.txt", 1, FixedTime),
            MakeEntry("bad.txt", 1, FixedTime),
            MakeEntry("also-good.txt", 1, FixedTime)
        };
        var hasher = new FakeHashCalculator(path =>
        {
            if (path.EndsWith("bad.txt"))
                throw new IOException("simulated read failure");
            return new HashOutcome("FAKE", "ok", FileStatus.Ok);
        });
        var (service, writer, _) = Build(entries, hasher);

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl", ComputeHash: true));

        Assert.Equal(2, writer.WrittenEntries.Count);
        var error = Assert.Single(writer.WrittenErrors);
        Assert.Equal("bad.txt", error.RelativePath.Value);
        Assert.Equal("simulated read failure", error.Error);
        Assert.Equal(2, writer.WrittenFooter!.TotalFiles);
        Assert.Equal(1, writer.WrittenFooter.TotalErrors);
    }

    [Fact]
    public async Task ScanAsync_ReaderError_WritesErrorEntryAndContinues()
    {
        var entries = new[]
        {
            MakeEntry("good.txt", 1, FixedTime),
            new FileSystemEntry(RelativeFilePath.Parse("blocked"), "", 0, default, "access denied")
        };
        var (service, writer, _) = Build(entries);

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl"));

        Assert.Single(writer.WrittenEntries);
        var error = Assert.Single(writer.WrittenErrors);
        Assert.Equal("blocked", error.RelativePath.Value);
        Assert.Equal("access denied", error.Error);
        Assert.Equal(1, writer.WrittenFooter!.TotalFiles);
        Assert.Equal(1, writer.WrittenFooter.TotalErrors);
    }

    [Fact]
    public async Task ScanAsync_CancellationRequested_Stops()
    {
        var entries = new[]
        {
            MakeEntry("a.txt", 1, FixedTime),
            MakeEntry("b.txt", 1, FixedTime),
            MakeEntry("c.txt", 1, FixedTime)
        };
        var (service, _, _) = Build(entries);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl"), cts.Token));
    }
}
