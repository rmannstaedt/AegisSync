namespace AegisSync.Application.Tests;

// Checks metadata comparison for identical, differing and one-sided files.
public class FastComparerTests
{
    private static readonly DateTimeOffset T1 = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T2 = new(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private static ManifestFileEntry Entry(string path, long size, DateTimeOffset mtime,
        FileStatus status = FileStatus.Ok) =>
        new()
        {
            RelativePath = RelativeFilePath.Parse(path),
            SizeBytes = size,
            LastModifiedUtc = mtime,
            Status = status
        };

    [Fact]
    public void Compare_FilesIdentical_AreSame()
    {
        var left = new[] { Entry("a.txt", 10, T1) };
        var right = new[] { Entry("a.txt", 10, T1) };

        var diff = new FastComparer().Compare(left, right);

        var entry = Assert.Single(diff.Entries);
        Assert.Equal(DiffKind.Same, entry.Kind);
    }

    [Fact]
    public void Compare_OnlyOnLeft_IsOnlyInLeft()
    {
        var left = new[] { Entry("a.txt", 10, T1) };
        var diff = new FastComparer().Compare(left, []);

        Assert.Equal(DiffKind.OnlyInLeft, Assert.Single(diff.Entries).Kind);
    }

    [Fact]
    public void Compare_OnlyOnRight_IsOnlyInRight()
    {
        var right = new[] { Entry("a.txt", 10, T1) };
        var diff = new FastComparer().Compare([], right);

        Assert.Equal(DiffKind.OnlyInRight, Assert.Single(diff.Entries).Kind);
    }

    [Fact]
    public void Compare_DifferentSize_IsDifferent()
    {
        var left = new[] { Entry("a.txt", 10, T1) };
        var right = new[] { Entry("a.txt", 20, T1) };

        var diff = new FastComparer().Compare(left, right);
        Assert.Equal(DiffKind.Different, Assert.Single(diff.Entries).Kind);
    }

    [Fact]
    public void Compare_DifferentMtime_IsDifferent()
    {
        var left = new[] { Entry("a.txt", 10, T1) };
        var right = new[] { Entry("a.txt", 10, T2) };

        var diff = new FastComparer().Compare(left, right);
        Assert.Equal(DiffKind.Different, Assert.Single(diff.Entries).Kind);
    }

    [Fact]
    public void Compare_UnstableSide_IsUnstable()
    {
        // SR-FILE-003: a side known to be unstable cannot be trusted for compare.
        var left = new[] { Entry("a.txt", 10, T1, FileStatus.Unstable) };
        var right = new[] { Entry("a.txt", 10, T1) };

        var diff = new FastComparer().Compare(left, right);
        Assert.Equal(DiffKind.Unstable, Assert.Single(diff.Entries).Kind);
    }

    [Fact]
    public void Compare_UnstableSoleSide_IsUnstableNotOnlyIn()
    {
        var left = new[] { Entry("a.txt", 10, T1, FileStatus.Unstable) };

        var diff = new FastComparer().Compare(left, []);
        Assert.Equal(DiffKind.Unstable, Assert.Single(diff.Entries).Kind);
    }

    [Fact]
    public void Compare_DoesNotConsiderChecksum()
    {
        // BR-COMPARE-001: fast compare uses path + size + mtime, never checksum.
        var left = new[]
        {
            new ManifestFileEntry
            {
                RelativePath = RelativeFilePath.Parse("a.txt"),
                SizeBytes = 10,
                LastModifiedUtc = T1,
                Checksum = new('a', 64),
                ChecksumAlgorithm = "SHA-256"
            }
        };
        var right = new[]
        {
            new ManifestFileEntry
            {
                RelativePath = RelativeFilePath.Parse("a.txt"),
                SizeBytes = 10,
                LastModifiedUtc = T1,
                Checksum = new('b', 64),
                ChecksumAlgorithm = "SHA-256"
            }
        };

        var diff = new FastComparer().Compare(left, right);
        Assert.Equal(DiffKind.Same, Assert.Single(diff.Entries).Kind);

        var sameContent = left[0] with { LastModifiedUtc = T2 };
        Assert.Equal(DiffKind.Different, Assert.Single(new FastComparer().Compare(left, [sameContent]).Entries).Kind);
        Assert.Equal(DiffKind.Different, Assert.Single(new FastComparer().Compare(left,
            [left[0] with { SizeBytes = 11 }]).Entries).Kind);
    }

    [Fact]
    public void Compare_ReportsCompareMode_AsFast()
    {
        var diff = new FastComparer().Compare([], []);
        Assert.Equal(CompareMode.Fast, diff.CompareMode);
    }

    [Fact]
    public void Compare_PathsCaseInsensitive_AreMatched()
    {
        // RelativeFilePath is case-insensitive on Windows; pairing should follow.
        var left = new[] { Entry("Folder/File.txt", 10, T1) };
        var right = new[] { Entry("folder/file.txt", 10, T1) };

        var diff = new FastComparer().Compare(left, right);
        Assert.Equal(DiffKind.Same, Assert.Single(diff.Entries).Kind);
    }

    [Fact]
    public void Compare_CaseOnlyCollision_BecomesNameConflictInsteadOfThrowing()
    {
        var left = new[]
        {
            Entry("photos/Photo.jpg", 10, T1),
            Entry("photos/photo.jpg", 11, T1),
            Entry("safe.txt", 1, T1)
        };
        var right = new[] { Entry("safe.txt", 1, T1) };

        var diff = new FastComparer().Compare(left, right);

        var conflicts = diff.Entries.Where(e => e.Kind == DiffKind.NameConflict).ToArray();
        Assert.Equal(2, conflicts.Length);
        Assert.Contains(conflicts, e => e.RelativePath.Value == "photos/Photo.jpg" && e.Left is not null);
        Assert.Contains(conflicts, e => e.RelativePath.Value == "photos/photo.jpg" && e.Left is not null);
        Assert.Contains(diff.Entries, e => e.RelativePath.Value == "safe.txt" && e.Kind == DiffKind.Same);
    }
}
