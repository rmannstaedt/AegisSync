namespace AegisSync.Infrastructure.Tests;

// Verifies file system deep verification report store behavior against its callers' expectations.
public sealed class FileSystemDeepVerificationReportStoreTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task WriteAsync_WritesDeepVerificationReports()
    {
        var store = new FileSystemDeepVerificationReportStore();
        var output = Path.Combine(_dir.Root, "deep", "run-1");

        var artifacts = await store.WriteAsync(output, "# report", """{"ok":true}""");

        Assert.Equal(Path.GetFullPath(output), artifacts.OutputFolder);
        Assert.True(File.Exists(artifacts.MarkdownReportPath));
        Assert.True(File.Exists(artifacts.JsonReportPath));
        Assert.Equal("# report", await File.ReadAllTextAsync(artifacts.MarkdownReportPath));
        Assert.Equal("""{"ok":true}""", await File.ReadAllTextAsync(artifacts.JsonReportPath));
    }
}
