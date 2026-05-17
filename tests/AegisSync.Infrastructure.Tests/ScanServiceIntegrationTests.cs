namespace AegisSync.Infrastructure.Tests;

public sealed class ScanServiceIntegrationTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private ScanService BuildService() =>
        new(new FileSystemReader(), new JsonlManifestWriter(), new SystemClock());

    // Files go in Root\files\ — the manifest is written to Root\manifest.jsonl so
    // the scanner never picks up its own output file.
    private string FilesRoot => System.IO.Path.Combine(_dir.Root, "files");

    [Fact]
    public async Task ScanAsync_RealDirectory_ProducesReadableManifest()
    {
        _dir.CreateFile(@"files\alpha.txt", "hello");
        _dir.CreateFile(@"files\sub\beta.txt", "world");
        var outPath = _dir.ManifestPath();

        await BuildService().ScanAsync(new ScanRequest(
            RootPath: FilesRoot,
            OutputPath: outPath,
            FolderPairId: "pair-1"));

        var doc = await new JsonlManifestReader().ReadAsync(outPath);
        Assert.NotEmpty(doc.Header.RunId);
        Assert.Equal(FilesRoot, doc.Header.RootPath);
        Assert.Equal(2, doc.Entries.Count);
        Assert.Equal(2, doc.Footer.TotalFiles);
    }

    [Fact]
    public async Task ScanAsync_ManifestRoundTrip_EntriesMatchFiles()
    {
        var content = System.Text.Encoding.UTF8.GetBytes("test content");
        _dir.CreateFile(@"files\file.txt", content);
        var outPath = _dir.ManifestPath();

        await BuildService().ScanAsync(new ScanRequest(FilesRoot, outPath));

        var doc = await new JsonlManifestReader().ReadAsync(outPath);
        var entry = Assert.Single(doc.Entries);
        Assert.Equal("file.txt", entry.RelativePath.Value);
        Assert.Equal(content.Length, entry.SizeBytes);
        Assert.Equal(FileStatus.Ok, entry.Status);
    }

    [Fact]
    public async Task ScanAsync_EmptyDirectory_WritesValidManifest()
    {
        Directory.CreateDirectory(FilesRoot);
        var outPath = _dir.ManifestPath();

        await BuildService().ScanAsync(new ScanRequest(FilesRoot, outPath));

        var doc = await new JsonlManifestReader().ReadAsync(outPath);
        Assert.Empty(doc.Entries);
        Assert.Equal(0, doc.Footer.TotalFiles);
    }

    [Fact]
    public async Task ScanAsync_ProvideRunId_AppearsInManifest()
    {
        Directory.CreateDirectory(FilesRoot);
        var outPath = _dir.ManifestPath();

        await BuildService().ScanAsync(new ScanRequest(
            RootPath: FilesRoot,
            OutputPath: outPath,
            RunId: "fixed-run-id"));

        var doc = await new JsonlManifestReader().ReadAsync(outPath);
        Assert.Equal("fixed-run-id", doc.Header.RunId);
    }
}
