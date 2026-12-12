namespace AegisSync.Application.Tests;

// Checks that test doubles return their configured inputs and record the expected interactions.
public class FakePortTests
{
    [Fact]
    public async Task FakeFileSystemReader_ReturnsConfiguredEntries()
    {
        var ts = new DateTimeOffset(2025, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var expected = new FileSystemEntry(
            RelativeFilePath.Parse("a/b.txt"),
            @"C:\root\a\b.txt",
            1024,
            ts);
        var reader = new FakeFileSystemReader([expected]);

        var results = new List<FileSystemEntry>();
        await foreach (var entry in reader.EnumerateAsync(@"C:\root"))
            results.Add(entry);

        Assert.Single(results);
        Assert.Equal(expected, results[0]);
    }

    [Fact]
    public async Task FakeFileSystemReader_RespectsEmptyList()
    {
        var reader = new FakeFileSystemReader([]);
        var results = new List<FileSystemEntry>();
        await foreach (var entry in reader.EnumerateAsync(@"C:\root"))
            results.Add(entry);
        Assert.Empty(results);
    }

    [Fact]
    public async Task FakeHashCalculator_ReturnsConfiguredHash()
    {
        var calc = new FakeHashCalculator("deadbeef");
        var outcome = await calc.ComputeAsync(@"C:\file.txt");
        Assert.Equal("deadbeef", outcome.Hash);
        Assert.Equal(FileStatus.Ok, outcome.Status);
    }

    [Fact]
    public void FakeHashCalculator_HasNonEmptyAlgorithmName()
    {
        var calc = new FakeHashCalculator();
        Assert.NotEmpty(calc.AlgorithmName);
    }

    [Fact]
    public async Task FakeHashCalculator_FactoryReceivesPath()
    {
        var calc = new FakeHashCalculator(path => new HashOutcome("FAKE", path, FileStatus.Ok));
        var outcome = await calc.ComputeAsync(@"C:\target.bin");
        Assert.Equal(@"C:\target.bin", outcome.Hash);
        Assert.Equal(@"C:\target.bin", Assert.Single(calc.RequestedPaths));
    }

    [Fact]
    public void FakeClock_ReturnsConfiguredTime()
    {
        var time = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeClock(time);
        Assert.Equal(time, clock.UtcNow);
    }

    [Fact]
    public async Task FakeManifestWriter_CapturesAllWrittenRecords()
    {
        var writer = new FakeManifestWriter();
        var header = new ManifestHeader { RunId = "run-1", FolderPairId = "pair-1", RootPath = @"C:\left" };
        var fileEntry = new ManifestFileEntry
        {
            RelativePath = RelativeFilePath.Parse("docs/readme.txt"),
            SizeBytes = 512,
            LastModifiedUtc = DateTimeOffset.UtcNow
        };
        var errorEntry = new ManifestErrorEntry
        {
            RelativePath = RelativeFilePath.Parse("locked/file.db"),
            Error = "Access denied."
        };
        var footer = new ManifestFooter { TotalFiles = 1, TotalErrors = 1 };

        await using var session = writer.Open("output.jsonl");
        await session.WriteHeaderAsync(header);
        await session.WriteFileEntryAsync(fileEntry);
        await session.WriteErrorEntryAsync(errorEntry);
        await session.WriteFooterAsync(footer);

        Assert.Equal(header, writer.WrittenHeader);
        Assert.Single(writer.WrittenEntries);
        Assert.Equal(fileEntry, writer.WrittenEntries[0]);
        Assert.Single(writer.WrittenErrors);
        Assert.Equal(errorEntry, writer.WrittenErrors[0]);
        Assert.Equal(footer, writer.WrittenFooter);
    }

    [Fact]
    public async Task FakeManifestReader_ReturnsConfiguredDocument()
    {
        var header = new ManifestHeader { RunId = "run-1", FolderPairId = "pair-1", RootPath = @"C:\left" };
        var doc = new ManifestDocument(header, [], [], new ManifestFooter());
        var reader = new FakeManifestReader(doc);

        var result = await reader.ReadAsync("source.jsonl");

        Assert.Equal(header, result.Header);
        Assert.Empty(result.Entries);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void ScanContext_None_HasEmptyJobId()
    {
        var ctx = ScanContext.None;
        Assert.Equal(string.Empty, ctx.JobId);
        Assert.Equal(CancellationToken.None, ctx.CancellationToken);
    }
}
