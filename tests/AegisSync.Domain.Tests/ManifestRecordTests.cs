namespace AegisSync.Domain.Tests;

// Checks the defaults and metadata carried in file discovery records.
public class ManifestRecordTests
{
    [Fact]
    public void ManifestFileEntry_DefaultStatus_IsOk()
    {
        var entry = new ManifestFileEntry
        {
            RelativePath = RelativeFilePath.Parse("file.txt"),
            SizeBytes = 1024,
            LastModifiedUtc = DateTimeOffset.UtcNow
        };
        Assert.Equal(FileStatus.Ok, entry.Status);
    }

    [Fact]
    public void ManifestFileEntry_Checksum_IsNullByDefault()
    {
        var entry = new ManifestFileEntry
        {
            RelativePath = RelativeFilePath.Parse("file.txt"),
            SizeBytes = 0,
            LastModifiedUtc = DateTimeOffset.UtcNow
        };
        Assert.Null(entry.Checksum);
        Assert.Null(entry.ChecksumAlgorithm);
    }

    [Fact]
    public void ManifestHeader_DefaultSchemaVersion_IsOne()
    {
        Assert.Equal("1", new ManifestHeader().SchemaVersion);
    }

    [Fact]
    public void ManifestErrorEntry_RequiresRelativePath()
    {
        var entry = new ManifestErrorEntry
        {
            RelativePath = RelativeFilePath.Parse("bad/file.txt"),
            Error = "Access denied."
        };
        Assert.Equal("bad/file.txt", entry.RelativePath.Value);
    }

    [Fact]
    public void ManifestFooter_DefaultCounts_AreZero()
    {
        var footer = new ManifestFooter();
        Assert.Equal(0, footer.TotalFiles);
        Assert.Equal(0, footer.TotalErrors);
    }
}
