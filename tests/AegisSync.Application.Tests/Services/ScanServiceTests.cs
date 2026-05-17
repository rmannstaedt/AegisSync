namespace AegisSync.Application.Tests;

public class ScanServiceTests
{
    private static readonly DateTimeOffset FixedTime =
        new(2025, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static (ScanService Service, FakeManifestWriter Writer) Build(
        IReadOnlyList<FileSystemEntry>? entries = null,
        DateTimeOffset? now = null)
    {
        var writer = new FakeManifestWriter();
        return (new ScanService(
            new FakeFileSystemReader(entries ?? []),
            writer,
            new FakeClock(now ?? FixedTime)), writer);
    }

    [Fact]
    public async Task ScanAsync_WritesHeaderWithCorrectFields()
    {
        var (service, writer) = Build();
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
        var (service, writer) = Build();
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
            new FileSystemEntry(RelativeFilePath.Parse("a.txt"), 10, FixedTime),
            new FileSystemEntry(RelativeFilePath.Parse("b/c.txt"), 20, FixedTime)
        };
        var (service, writer) = Build(entries);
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
            new FileSystemEntry(RelativeFilePath.Parse("a.txt"), 1, FixedTime),
            new FileSystemEntry(RelativeFilePath.Parse("b.txt"), 2, FixedTime),
            new FileSystemEntry(RelativeFilePath.Parse("c.txt"), 3, FixedTime)
        };
        var (service, writer) = Build(entries);

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl"));

        Assert.Equal(3, writer.WrittenFooter!.TotalFiles);
    }

    [Fact]
    public async Task ScanAsync_EmptyFolder_WritesZeroEntries()
    {
        var (service, writer) = Build([]);

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl"));

        Assert.Empty(writer.WrittenEntries);
        Assert.Equal(0, writer.WrittenFooter!.TotalFiles);
    }

    [Fact]
    public async Task ScanAsync_PreservesFileSizeAndTimestamp()
    {
        var ts = new DateTimeOffset(2024, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var entries = new[]
        {
            new FileSystemEntry(RelativeFilePath.Parse("file.txt"), 4096, ts)
        };
        var (service, writer) = Build(entries);

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl"));

        var entry = Assert.Single(writer.WrittenEntries);
        Assert.Equal(4096, entry.SizeBytes);
        Assert.Equal(ts, entry.LastModifiedUtc);
    }

    [Fact]
    public async Task ScanAsync_FooterCompletedAt_IsAfterOrEqualToScannedAt()
    {
        var (service, writer) = Build();

        await service.ScanAsync(new ScanRequest(@"C:\left", "manifest.jsonl"));

        // FakeClock returns a fixed time, so both timestamps are equal.
        Assert.Equal(writer.WrittenHeader!.ScannedAt, writer.WrittenFooter!.CompletedAt);
    }
}
