namespace AegisSync.Domain.Tests;

public class RelativeFilePathTests
{
    [Theory]
    [InlineData("file.txt")]
    [InlineData("folder/file.txt")]
    [InlineData("a/b/c/d.ext")]
    public void Parse_ValidPath_ReturnsSameValue(string path)
    {
        var result = RelativeFilePath.Parse(path);
        Assert.Equal(path, result.Value);
    }

    [Fact]
    public void Parse_BackslashSeparators_NormalizesToForwardSlash()
    {
        var result = RelativeFilePath.Parse(@"folder\sub\file.txt");
        Assert.Equal("folder/sub/file.txt", result.Value);
    }

    [Fact]
    public void Parse_MixedSeparators_NormalizesToForwardSlash()
    {
        var result = RelativeFilePath.Parse(@"folder/sub\file.txt");
        Assert.Equal("folder/sub/file.txt", result.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_NullOrWhitespace_Throws(string? path)
    {
        // ArgumentNullException (for null) and ArgumentException (for whitespace) are both acceptable.
        Assert.ThrowsAny<ArgumentException>(() => RelativeFilePath.Parse(path!));
    }

    [Fact]
    public void Parse_LeadingSlash_Throws()
    {
        Assert.Throws<ArgumentException>(() => RelativeFilePath.Parse("/rooted/path.txt"));
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("folder/../file.txt")]
    [InlineData("..")]
    public void Parse_TraversalSegment_Throws(string path)
    {
        Assert.Throws<ArgumentException>(() => RelativeFilePath.Parse(path));
    }

    [Theory]
    [InlineData("./file.txt")]
    [InlineData("folder/./file.txt")]
    public void Parse_CurrentDirectorySegment_Throws(string path)
    {
        Assert.Throws<ArgumentException>(() => RelativeFilePath.Parse(path));
    }

    [Fact]
    public void Parse_DoubleSlash_Throws()
    {
        Assert.Throws<ArgumentException>(() => RelativeFilePath.Parse("folder//file.txt"));
    }

    [Fact]
    public void Parse_TrailingSlash_Throws()
    {
        Assert.Throws<ArgumentException>(() => RelativeFilePath.Parse("folder/"));
    }

    [Fact]
    public void Equality_IsCaseInsensitive()
    {
        var a = RelativeFilePath.Parse("Folder/File.TXT");
        var b = RelativeFilePath.Parse("folder/file.txt");
        Assert.Equal(a, b);
        Assert.True(a == b);
    }

    [Fact]
    public void Inequality_DifferentPaths()
    {
        var a = RelativeFilePath.Parse("folder/a.txt");
        var b = RelativeFilePath.Parse("folder/b.txt");
        Assert.NotEqual(a, b);
        Assert.True(a != b);
    }

    [Fact]
    public void HashCode_IsConsistentWithCaseInsensitiveEquality()
    {
        var a = RelativeFilePath.Parse("Folder/File.TXT");
        var b = RelativeFilePath.Parse("folder/file.txt");
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void CanBeUsedAsDictionaryKey()
    {
        var dict = new Dictionary<RelativeFilePath, int>
        {
            [RelativeFilePath.Parse("folder/file.txt")] = 1
        };
        Assert.True(dict.ContainsKey(RelativeFilePath.Parse("Folder/File.TXT")));
    }

    [Fact]
    public void CompareTo_OrdersLexicographicallyCaseInsensitive()
    {
        var a = RelativeFilePath.Parse("alpha/file.txt");
        var b = RelativeFilePath.Parse("BETA/file.txt");
        Assert.True(a.CompareTo(b) < 0);
    }

    [Fact]
    public void ToString_ReturnsValue()
    {
        var path = RelativeFilePath.Parse("folder/file.txt");
        Assert.Equal(path.Value, path.ToString());
    }
}
