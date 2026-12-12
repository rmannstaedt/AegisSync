namespace AegisSync.Application.Tests;

// Checks normalization of drive roots and rejection of ambiguous directory input.
public class DirectoryPathInputTests
{
    [Theory]
    [InlineData("D:", @"D:\")]
    [InlineData("d:", @"d:\")]
    [InlineData("C:", @"C:\")]
    [InlineData("Z:", @"Z:\")]
    public void Normalize_BareDriveLetter_RewritesToDriveRoot(string input, string expected)
    {
        // The reported bug: "scan D:" used to walk the per-drive current directory.
        // The fix rewrites "D:" to the drive root before the rest of the system sees it.
        Assert.Equal(expected, DirectoryPathInput.Normalize(input));
    }

    [Theory]
    [InlineData("D:foo")]
    [InlineData(@"D:photos\sub")]
    [InlineData("c:relative")]
    [InlineData("d:noseparator")]
    public void Normalize_DriveRelativePath_Throws(string input)
    {
        var ex = Assert.Throws<ArgumentException>(() => DirectoryPathInput.Normalize(input));
        Assert.Contains("drive-relative", ex.Message);
    }

    [Theory]
    [InlineData(@"D:\")]
    [InlineData("D:/")]
    [InlineData(@"D:\Photos")]
    [InlineData("D:/Photos")]
    [InlineData(@"\\AEGIS\share\photos")]
    [InlineData("Photos")]
    [InlineData(@"sub\photos")]
    public void Normalize_RootedOrCurrentDirRelative_ReturnsTrimmed(string input)
    {
        Assert.Equal(input.Trim(), DirectoryPathInput.Normalize(input));
    }

    [Fact]
    public void Normalize_NullOrEmpty_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => DirectoryPathInput.Normalize(null!));
        Assert.Throws<ArgumentException>(() => DirectoryPathInput.Normalize(""));
        Assert.Throws<ArgumentException>(() => DirectoryPathInput.Normalize("   "));
    }

    [Fact]
    public void Normalize_TrimsWhitespace()
    {
        Assert.Equal(@"D:\Photos", DirectoryPathInput.Normalize(@"  D:\Photos  "));
    }
}
