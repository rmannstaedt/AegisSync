namespace AegisSync.Application.Tests;

// Ensures fast and checksum are the only supported comparison modes.
public class NoFilesizeOnlyModeTests
{
    [Fact]
    public void CompareMode_HasOnlyFastAndChecksum()
    {
        // BR-COMPARE-002: there is no filesize-only mode and no shortcut to one.
        var names = Enum.GetNames<CompareMode>();
        Assert.Equal(2, names.Length);
        Assert.Contains("Fast", names);
        Assert.Contains("Checksum", names);
    }

    [Fact]
    public void CompareMode_DoesNotContainFilesizeOnlyVariant()
    {
        var names = Enum.GetNames<CompareMode>();
        foreach (var name in names)
        {
            Assert.DoesNotContain("Size", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Length", name, StringComparison.OrdinalIgnoreCase);
        }
    }
}
