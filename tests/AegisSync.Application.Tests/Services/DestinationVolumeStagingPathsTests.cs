namespace AegisSync.Application.Tests.Services;

// Checks that a configured staging root must share the destination volume.
public sealed class DestinationVolumeStagingPathsTests
{
    [Fact]
    public void ResolveStagingRoot_ConfiguredRootOnSameVolume_ReturnsConfiguredRoot()
    {
        var root = DestinationVolumeStagingPaths.ResolveStagingRoot(
            @"C:\Destination\file.bin",
            @"C:\WritableStaging");

        Assert.Equal(@"C:\WritableStaging", root);
    }

    [Fact]
    public void ResolveStagingRoot_ConfiguredRootOnDifferentVolume_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            DestinationVolumeStagingPaths.ResolveStagingRoot(
                @"C:\Destination\file.bin",
                @"D:\WritableStaging"));

        Assert.Contains("same volume", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
