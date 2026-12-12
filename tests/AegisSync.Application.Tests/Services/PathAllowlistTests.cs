namespace AegisSync.Application.Tests;

// Checks containment boundaries between allowed roots and unrelated paths.
public class PathAllowlistTests
{
    [Fact]
    public void IsAllowed_PathUnderRoot_True()
    {
        var allow = new PathAllowlist([@"C:\Dest"]);
        Assert.True(allow.IsAllowed(@"C:\Dest\sub\file.bin"));
    }

    [Fact]
    public void IsAllowed_PathOutsideAllRoots_False()
    {
        var allow = new PathAllowlist([@"C:\Dest"]);
        Assert.False(allow.IsAllowed(@"D:\Other\file.bin"));
        Assert.False(allow.IsAllowed(@"C:\Else\file.bin"));
    }

    [Fact]
    public void IsAllowed_ExactRoot_True()
    {
        var allow = new PathAllowlist([@"C:\Dest"]);
        Assert.True(allow.IsAllowed(@"C:\Dest"));
    }

    [Fact]
    public void IsAllowed_PrefixButNotDirectoryBoundary_False()
    {
        // C:\Dest-extra is not inside C:\Dest.
        var allow = new PathAllowlist([@"C:\Dest"]);
        Assert.False(allow.IsAllowed(@"C:\Dest-extra\file.bin"));
    }

    [Fact]
    public void IsAllowed_EmptyAllowlist_AlwaysFalse()
    {
        var allow = new PathAllowlist([]);
        Assert.False(allow.IsAllowed(@"C:\anything"));
    }

    [Fact]
    public void IsAllowed_CaseInsensitive()
    {
        var allow = new PathAllowlist([@"C:\Dest"]);
        Assert.True(allow.IsAllowed(@"c:\DEST\file.bin"));
    }

    [Fact]
    public void IsAllowed_MultipleRoots()
    {
        var allow = new PathAllowlist([@"C:\A", @"D:\B"]);
        Assert.True(allow.IsAllowed(@"C:\A\x"));
        Assert.True(allow.IsAllowed(@"D:\B\y"));
        Assert.False(allow.IsAllowed(@"E:\C\z"));
    }

    [Fact]
    public void IsAllowed_RootWithTrailingSlash_NormalizedSame()
    {
        var allow = new PathAllowlist([@"C:\Dest\"]);
        Assert.True(allow.IsAllowed(@"C:\Dest\file.bin"));
    }

    [Fact]
    public void IsAllowed_PathThatEscapesWithParentSegment_False()
    {
        var allow = new PathAllowlist([@"C:\Dest"]);
        Assert.False(allow.IsAllowed(@"C:\Dest\..\Outside\file.bin"));
    }

    [Fact]
    public void UnrestrictedPolicy_AllowsSafeAbsolutePaths()
    {
        Assert.False(UnrestrictedEndpointPathPolicy.Instance.RestrictedModeEnabled);
        Assert.True(UnrestrictedEndpointPathPolicy.Instance.IsAllowed(@"D:\AnyDisk\file.bin"));
    }

    [Fact]
    public void UnrestrictedPolicy_RejectsDriveRelativePaths()
    {
        Assert.False(UnrestrictedEndpointPathPolicy.Instance.IsAllowed(@"D:relative\file.bin"));
    }
}
