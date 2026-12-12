namespace AegisSync.Infrastructure.Tests;

// Verifies windows volume identity resolver behavior against its callers' expectations.
public sealed class WindowsVolumeIdentityResolverTests
{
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
