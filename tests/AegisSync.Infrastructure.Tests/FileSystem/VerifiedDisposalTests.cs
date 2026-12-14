namespace AegisSync.Infrastructure.Tests;

// Exercises permanent disposal of a verified held file when the Windows shell cannot recycle it.
public sealed class VerifiedDisposalTests
{
    [Fact]
    public async Task RecycleUnavailable_OnlyTheVerifiedHeldObjectIsDeleted()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var root = new TempDirectory();
        var ct = TestContext.Current.CancellationToken;
        var held = Path.Combine(root.Root, "held.txt");
        var neighbor = Path.Combine(root.Root, "neighbor.txt");
        await File.WriteAllTextAsync(held, "approved file", ct);
        await File.WriteAllTextAsync(neighbor, "keep", ct);
        var fs = new SystemFileSystem();
        var expected = new VerifiedFile(Assert.IsType<FileObjectIdentity>(fs.TryGetFileIdentity(held)),
            Assert.IsType<FileMetadataSnapshot>(fs.TryGetMetadata(held)));

        var result = fs.DisposeHeldMirrorFile(held, expected, path =>
        {
            Assert.Equal(held, path);
            return null;
        });

        Assert.Equal(MirrorFileDisposition.PermanentlyDeleted, result);
        Assert.False(File.Exists(held));
        Assert.Equal("keep", await File.ReadAllTextAsync(neighbor, ct));
    }
}
