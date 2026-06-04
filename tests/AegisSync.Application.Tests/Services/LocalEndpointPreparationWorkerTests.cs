namespace AegisSync.Application.Tests;

public sealed class LocalEndpointPreparationWorkerTests
{
    private static readonly DateTimeOffset FixedTime =
        new(2026, 6, 4, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PrepareAsync_ProducesSameManifestEntriesAsDirectScanService()
    {
        var entries = new[]
        {
            MakeEntry("a.txt", 10),
            MakeEntry("b/c.txt", 20)
        };
        var directWriter = new FakeManifestWriter();
        var endpointWriter = new FakeManifestWriter();
        var directScan = BuildScan(entries, directWriter);
        var endpointScan = BuildScan(entries, endpointWriter);
        var worker = new LocalEndpointPreparationWorker(endpointScan, new FakeClock(FixedTime));

        var directSummary = await directScan.ScanAsync(new ScanRequest(
            RootPath: @"C:\left",
            OutputPath: "direct.manifest.jsonl",
            FolderPairId: "pair-1",
            RunId: "op-prep-1",
            ComputeHash: true));
        var endpointResult = await worker.PrepareAsync(
            Request(),
            "endpoint.manifest.jsonl");

        Assert.Equal(directSummary.FileCount, endpointResult.FileCount);
        Assert.Equal(directSummary.TotalBytes, endpointResult.TotalBytes);
        Assert.Equal(
            directWriter.WrittenEntries.Select(e => (e.RelativePath.Value, e.SizeBytes, e.Checksum)).ToArray(),
            endpointWriter.WrittenEntries.Select(e => (e.RelativePath.Value, e.SizeBytes, e.Checksum)).ToArray());
        Assert.Equal(["a.txt", "b/c.txt"], endpointWriter.WrittenEntries.Select(e => e.RelativePath.Value).ToArray());
        Assert.Equal("endpoint.manifest.jsonl", endpointResult.ManifestPath);
        Assert.Equal("firebird", endpointResult.EndpointId.Value);
    }

    [Fact]
    public async Task PrepareAsync_ReportsEndpointProgress()
    {
        var entries = new[] { MakeEntry("large.bin", 1024) };
        var writer = new FakeManifestWriter();
        var hasher = new FakeHashCalculator(_ => new HashOutcome("FAKE", "hash", FileStatus.Ok))
        {
            OnCompute = (_, progress) => progress?.Report(new HashProgress(512, 1024))
        };
        var worker = new LocalEndpointPreparationWorker(
            BuildScan(entries, writer, hasher),
            new FakeClock(FixedTime));
        var reports = new List<EndpointPreparationProgress>();

        await worker.PrepareAsync(
            Request(),
            "endpoint.manifest.jsonl",
            new CaptureProgress<EndpointPreparationProgress>(reports.Add));

        Assert.Contains(reports, p =>
            p.Status == EndpointOperationStatus.Running &&
            p.BytesHashed == 512 &&
            p.FilesDiscovered == 1);
        Assert.Contains(reports, p =>
            p.Status == EndpointOperationStatus.Succeeded &&
            p.FilesHashed == 1 &&
            p.BytesHashed == 1024);
    }

    [Fact]
    public async Task PrepareAsync_PassesCancellationToScanService()
    {
        var worker = new LocalEndpointPreparationWorker(
            BuildScan([MakeEntry("a.txt", 1)], new FakeManifestWriter()),
            new FakeClock(FixedTime));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            worker.PrepareAsync(Request(), "endpoint.manifest.jsonl", cancellationToken: cts.Token));
    }

    [Fact]
    public async Task PrepareAsync_WhenMissingRootIsAllowed_WritesEmptyManifestWithoutScanErrors()
    {
        var writer = new FakeManifestWriter();
        var fs = new FakeFileSystem();
        var worker = new LocalEndpointPreparationWorker(
            BuildScan([new FileSystemEntry(
                RelativeFilePath.Parse("_root"),
                @"H:\missing",
                0,
                default,
                "Could not find root.")], writer),
            new FakeClock(FixedTime),
            fs);

        var result = await worker.PrepareAsync(
            Request() with
            {
                Side = EndpointSide.Right,
                RootPath = @"H:\missing",
                AllowMissingAsEmpty = true
            },
            "missing-right.manifest.jsonl");

        Assert.Equal(0, result.FileCount);
        Assert.Equal(0, result.ErrorCount);
        Assert.Equal(0, result.TotalBytes);
        Assert.Empty(writer.WrittenEntries);
        Assert.Empty(writer.WrittenErrors);
        Assert.Equal(0, writer.WrittenFooter!.TotalFiles);
        Assert.Equal(0, writer.WrittenFooter.TotalErrors);
    }

    private static ScanService BuildScan(
        IReadOnlyList<FileSystemEntry> entries,
        FakeManifestWriter writer,
        FakeHashCalculator? hasher = null) =>
        new(
            new FakeFileSystemReader(entries),
            hasher ?? new FakeHashCalculator(_ => new HashOutcome("FAKE", "hash", FileStatus.Ok)),
            writer,
            new FakeClock(FixedTime));

    private static EndpointPreparationRequest Request() => new(
        EndpointOperationId.Parse("op-prep-1"),
        EndpointIdentity.Parse("firebird"),
        EndpointSide.Left,
        FolderPairId: "pair-1",
        RootPath: @"C:\left",
        Hash: true,
        AllowMissingAsEmpty: false);

    private static FileSystemEntry MakeEntry(string relative, long size) =>
        new(
            RelativeFilePath.Parse(relative),
            @"C:\left\" + relative.Replace('/', '\\'),
            size,
            FixedTime);

    private sealed class CaptureProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
