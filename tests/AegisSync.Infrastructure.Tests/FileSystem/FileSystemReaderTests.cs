using System.Text;

namespace AegisSync.Infrastructure.Tests;

// Checks actual directory enumeration with empty and populated filesystem fixtures.
public sealed class FileSystemReaderTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task EnumerateAsync_EmptyDirectory_ReturnsNoEntries()
    {
        var reader = new FileSystemReader();
        var results = await CollectAsync(reader.EnumerateAsync(_dir.Root));
        Assert.Empty(results);
    }

    [Fact]
    public async Task EnumerateAsync_SingleFile_ReturnsThatFile()
    {
        var bytes = Encoding.UTF8.GetBytes("hello");
        var expectedAbsolute = _dir.CreateFile("readme.txt", bytes);

        var reader = new FileSystemReader();
        var results = await CollectAsync(reader.EnumerateAsync(_dir.Root));

        var entry = Assert.Single(results);
        Assert.Equal("readme.txt", entry.RelativePath.Value);
        Assert.Equal(expectedAbsolute, entry.AbsolutePath);
        Assert.Equal(bytes.Length, entry.SizeBytes);
        Assert.True(entry.LastModifiedUtc > DateTimeOffset.UtcNow.AddMinutes(-5));
    }

    [Fact]
    public async Task EnumerateAsync_NestedFiles_NormalizesPathSeparators()
    {
        _dir.CreateFile(@"sub\deep\file.txt");

        var reader = new FileSystemReader();
        var results = await CollectAsync(reader.EnumerateAsync(_dir.Root));

        var entry = Assert.Single(results);
        Assert.Equal("sub/deep/file.txt", entry.RelativePath.Value);
    }

    [Fact]
    public async Task EnumerateAsync_MultipleFiles_ReturnsAll()
    {
        _dir.CreateFile("a.txt");
        _dir.CreateFile(@"sub\b.txt");
        _dir.CreateFile(@"sub\c.txt");

        var reader = new FileSystemReader();
        var results = await CollectAsync(reader.EnumerateAsync(_dir.Root));

        Assert.Equal(3, results.Count);
        var paths = results.Select(e => e.RelativePath.Value).ToHashSet();
        Assert.Contains("a.txt", paths);
        Assert.Contains("sub/b.txt", paths);
        Assert.Contains("sub/c.txt", paths);
    }

    [Fact]
    public async Task EnumerateAsync_CancellationRequested_Stops()
    {
        _dir.CreateFile("a.txt");
        _dir.CreateFile("b.txt");
        _dir.CreateFile("c.txt");

        using var cts = new CancellationTokenSource();
        var reader = new FileSystemReader();
        var count = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in reader.EnumerateAsync(_dir.Root, cts.Token))
            {
                count++;
                cts.Cancel();
            }
        });

        Assert.Equal(1, count);
    }

    private static async Task<List<FileSystemEntry>> CollectAsync(IAsyncEnumerable<FileSystemEntry> source)
    {
        var list = new List<FileSystemEntry>();
        await foreach (var item in source)
            list.Add(item);
        return list;
    }
}
