using System.Security.Cryptography;
using System.Text;

namespace AegisSync.Infrastructure.Tests;

public sealed class SystemFileSystemTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly SystemFileSystem _fs = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Exists_TrueForRealFile()
    {
        var path = _dir.CreateFile("a.txt", "hello");
        Assert.True(_fs.FileExists(path));
        Assert.False(_fs.FileExists(path + ".ghost"));
    }

    [Fact]
    public void TryGetMetadata_ReturnsSizeAndMtime()
    {
        var path = _dir.CreateFile("a.txt", "hello");
        var meta = _fs.TryGetMetadata(path);
        Assert.NotNull(meta);
        Assert.Equal(5, meta!.SizeBytes);
    }

    [Fact]
    public async Task CopyWithHashAsync_StableSource_ReturnsExpectedHash()
    {
        var bytes = Encoding.UTF8.GetBytes("hello-world");
        var src = _dir.CreateFile("src.bin", bytes);
        var dest = Path.Combine(_dir.Root, "dest.bin");

        var outcome = await _fs.CopyWithHashAsync(src, dest);

        Assert.Equal(FileStatus.Ok, outcome.Status);
        Assert.Equal(bytes.Length, outcome.SizeBytes);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            outcome.Hash);
        Assert.True(File.Exists(dest));
        Assert.Equal(bytes, File.ReadAllBytes(dest));
    }

    [Fact]
    public void Move_RenamesAtomicallyAndOverwriteFlagControlsConflict()
    {
        var src = _dir.CreateFile("src.txt", "a");
        var dest = Path.Combine(_dir.Root, "dest.txt");

        _fs.Move(src, dest, overwrite: false);
        Assert.True(File.Exists(dest));
        Assert.False(File.Exists(src));

        // Second move into existing destination without overwrite must fail.
        var src2 = _dir.CreateFile("src2.txt", "b");
        Assert.Throws<IOException>(() => _fs.Move(src2, dest, overwrite: false));

        // With overwrite=true, succeeds.
        var src3 = _dir.CreateFile("src3.txt", "c");
        _fs.Move(src3, dest, overwrite: true);
        Assert.Equal("c", File.ReadAllText(dest));
    }
}
