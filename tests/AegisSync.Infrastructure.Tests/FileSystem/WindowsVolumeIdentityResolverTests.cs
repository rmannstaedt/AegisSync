namespace AegisSync.Infrastructure.Tests;

// Verifies windows volume identity resolver behavior against its callers' expectations.
public sealed class WindowsVolumeIdentityResolverTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolveStorageLocation_RemovalDuringLookupUsesTheSurvivingPhysicalAncestor(bool removeParent)
    {
        using var temp = new TempDirectory();
        var resolver = new WindowsVolumeIdentityResolver();
        var parent = Path.Combine(temp.Root, "extra");
        var child = Directory.CreateDirectory(Path.Combine(parent, "nested")).FullName;
        var expected = resolver.ResolveStorageLocation(child);
        var removed = new List<string>();

        var actual = resolver.ResolveStorageLocation(child, directory =>
        {
            if (directory == child || (removeParent && directory == parent))
            {
                Directory.Delete(directory);
                removed.Add(directory);
                return null;
            }
            return resolver.ResolveStorageLocation(directory).CanonicalPath;
        });

        Assert.Equal(removeParent ? [child, parent] : new[] { child }, removed);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ResolveStorageLocation_DoesNotAssumeAnUnreadableDirectoryWasRemoved()
    {
        using var temp = new TempDirectory();
        var resolver = new WindowsVolumeIdentityResolver();

        Assert.Throws<IOException>(() => resolver.ResolveStorageLocation(temp.Root, _ => null));
    }

    [Fact]
    public void VolumeLookupPreservesNetworkOutageAndSharingViolation()
    {
        using var temp = new TempDirectory();
        var resolver = new WindowsVolumeIdentityResolver();
        IOException Failure(int code) => new("Directory handle unavailable.", new System.ComponentModel.Win32Exception(code));
        Assert.Throws<FileStorageUnavailableException>(() => resolver.ResolveStorageLocation(temp.Root, _ => throw Failure(64)));
        var locked = Assert.Throws<IOException>(() => resolver.ResolveStorageLocation(temp.Root, _ => throw Failure(32)));
        Assert.True(((IFileLockInspector)new SystemFileSystem()).IsFileLocked(locked));
    }

    [Fact]
    public void ResolveLaneKey_UncPathUsesShareRootFallback()
    {
        var resolver = new WindowsVolumeIdentityResolver();

        var lane = resolver.ResolveLaneKey(@"\\server\share\folder\file.bin");

        Assert.Equal(@"unc:\\server\share", lane);
    }

    [Fact]
    public void ResolveLaneKey_RelativePathUsesConservativePathFallback()
    {
        var resolver = new WindowsVolumeIdentityResolver();

        var lane = resolver.ResolveLaneKey(@"relative\folder\file.bin");

        Assert.Equal(@"path:relative\folder\file.bin", lane);
    }
}
