namespace AegisSync.Application.Tests;

// Checks checksum comparison, including missing hashes, unstable files and inconsistent evidence.
public class ChecksumComparerTests
{
    private static readonly DateTimeOffset T1 = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static ManifestFileEntry Entry(string path, long size, string? checksum,
        FileStatus status = FileStatus.Ok) =>
        new()
        {
            RelativePath = RelativeFilePath.Parse(path),
            SizeBytes = size,
            LastModifiedUtc = T1,
            Checksum = checksum,
            ChecksumAlgorithm = checksum is null ? null : "SHA-256",
            Status = status
        };

    [Fact]
    public void Compare_SameChecksumSameSize_IsSame()
    {
        var left = new[] { Entry("a.txt", 10, "abc") };
        var right = new[] { Entry("a.txt", 10, "abc") };

        var diff = new ChecksumComparer().Compare(left, right);
        Assert.Equal(DiffKind.Same, Assert.Single(diff.Entries).Kind);
    }

    [Fact]
    public void Compare_OnlyModifiedTimeDiffers_UsesContent()
    {
        var left = Entry("a.txt", 10, "abc");
        var differentTime = left with { LastModifiedUtc = T1.AddHours(1) };
        var comparer = new ChecksumComparer();

        Assert.Equal(DiffKind.Same, Assert.Single(comparer.Compare([left], [differentTime]).Entries).Kind);
        Assert.Equal(DiffKind.Different, Assert.Single(comparer.Compare([left],
            [differentTime with { Checksum = "def" }]).Entries).Kind);
        Assert.Throws<InvalidOperationException>(() => comparer.Compare([left], [differentTime with { Checksum = null }]));
    }

    [Fact]
    public void Compare_DifferentChecksumSameSize_IsDifferent()
    {
        var left = new[] { Entry("a.txt", 10, "aaa") };
        var right = new[] { Entry("a.txt", 10, "bbb") };

        var diff = new ChecksumComparer().Compare(left, right);
        Assert.Equal(DiffKind.Different, Assert.Single(diff.Entries).Kind);
    }

    [Fact]
    public void Compare_DifferentChecksumDifferentSize_IsDifferent()
    {
        var left = new[] { Entry("a.txt", 10, "aaa") };
        var right = new[] { Entry("a.txt", 20, "bbb") };

        var diff = new ChecksumComparer().Compare(left, right);
        Assert.Equal(DiffKind.Different, Assert.Single(diff.Entries).Kind);
    }

    [Fact]
    public void Compare_IdenticalChecksumDifferentSize_ThrowsSafetyError()
    {
        // Either a hash collision, manifest corruption, or tampering — treat as a hard error.
        var left = new[] { Entry("a.txt", 10, "abc") };
        var right = new[] { Entry("a.txt", 11, "abc") };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            new ChecksumComparer().Compare(left, right));
        Assert.Contains("identical checksums", ex.Message);
    }

    [Fact]
    public void Compare_ChecksumCaseInsensitiveMatch_IsSame()
    {
        // SHA-256 hex is case-insensitive equality.
        var left = new[] { Entry("a.txt", 10, "ABCDEF") };
        var right = new[] { Entry("a.txt", 10, "abcdef") };

        var diff = new ChecksumComparer().Compare(left, right);
        Assert.Equal(DiffKind.Same, Assert.Single(diff.Entries).Kind);
    }

    [Fact]
    public void Compare_MissingChecksum_Throws()
    {
        var left = new[] { Entry("a.txt", 10, null) };
        var right = new[] { Entry("a.txt", 10, "abc") };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            new ChecksumComparer().Compare(left, right));
        Assert.Contains("requires both sides to have checksums", ex.Message);
    }

    [Fact]
    public void Compare_UnstableSide_IsUnstableEvenIfChecksumMatches()
    {
        var left = new[] { Entry("a.txt", 10, "abc", FileStatus.Unstable) };
        var right = new[] { Entry("a.txt", 10, "abc") };

        var diff = new ChecksumComparer().Compare(left, right);
        Assert.Equal(DiffKind.Unstable, Assert.Single(diff.Entries).Kind);
    }

    [Fact]
    public void Compare_OnlyInLeft_DoesNotInspectChecksumOfMissingSide()
    {
        // Missing-side checksum check should only fire when both sides are present.
        var left = new[] { Entry("a.txt", 10, null) }; // null checksum is allowed when nothing to pair against
        var diff = new ChecksumComparer().Compare(left, []);

        Assert.Equal(DiffKind.OnlyInLeft, Assert.Single(diff.Entries).Kind);
    }

    [Fact]
    public void Compare_ReportsCompareMode_AsChecksum()
    {
        var diff = new ChecksumComparer().Compare([], []);
        Assert.Equal(CompareMode.Checksum, diff.CompareMode);
    }

    [Fact]
    public void Compare_CaseOnlyCollision_DoesNotRequireChecksumForConflictedEntries()
    {
        var left = new[]
        {
            Entry("photos/Photo.jpg", 10, null),
            Entry("photos/photo.jpg", 11, null)
        };

        var diff = new ChecksumComparer().Compare(left, []);

        Assert.Equal(2, diff.CountBy(DiffKind.NameConflict));
        Assert.All(diff.Entries, e => Assert.Equal(DiffKind.NameConflict, e.Kind));
    }
}
