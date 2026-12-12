namespace AegisSync.Application.Tests;

// Checks case-only name collision groups across distinct and repeated paths.
public class ManifestValidatorTests
{
    [Fact]
    public void FindCaseOnlyCollisions_EmptyInput_ReturnsEmpty()
    {
        Assert.Empty(ManifestValidator.FindCaseOnlyCollisions([]));
    }

    [Fact]
    public void FindCaseOnlyCollisions_NoDuplicates_ReturnsEmpty()
    {
        var entries = new[]
        {
            MakeEntry("folder/alpha.txt"),
            MakeEntry("folder/beta.txt"),
            MakeEntry("other/gamma.txt")
        };
        Assert.Empty(ManifestValidator.FindCaseOnlyCollisions(entries));
    }

    [Fact]
    public void FindCaseOnlyCollisions_CaseOnlyDifference_ReportsCollision()
    {
        var entries = new[]
        {
            MakeEntry("folder/File.txt"),
            MakeEntry("folder/file.txt")
        };

        var collisions = ManifestValidator.FindCaseOnlyCollisions(entries);

        var collision = Assert.Single(collisions);
        Assert.Equal(2, collision.CollidingPaths.Count);
    }

    [Fact]
    public void FindCaseOnlyCollisions_FullUpperCaseVsLowerCase_ReportsCollision()
    {
        var entries = new[]
        {
            MakeEntry("FOLDER/FILE.TXT"),
            MakeEntry("folder/file.txt")
        };

        var collisions = ManifestValidator.FindCaseOnlyCollisions(entries);

        Assert.Single(collisions);
    }

    [Fact]
    public void FindCaseOnlyCollisions_IdenticalPaths_ReturnsEmpty()
    {
        // Two entries with exactly the same path value are not a case-only collision.
        var entries = new[]
        {
            MakeEntry("folder/file.txt"),
            MakeEntry("folder/file.txt")
        };
        Assert.Empty(ManifestValidator.FindCaseOnlyCollisions(entries));
    }

    [Fact]
    public void FindCaseOnlyCollisions_TwoSeparateCollisionGroups_ReturnsBoth()
    {
        var entries = new[]
        {
            MakeEntry("a/File.txt"),
            MakeEntry("a/file.txt"),
            MakeEntry("b/Photo.jpg"),
            MakeEntry("b/photo.jpg")
        };

        var collisions = ManifestValidator.FindCaseOnlyCollisions(entries);

        Assert.Equal(2, collisions.Count);
    }

    [Fact]
    public void FindCaseOnlyCollisions_ThreeVariants_GroupedInOneCollision()
    {
        // Three case variants of the same path must be reported as one collision group.
        var entries = new[]
        {
            MakeEntry("a/File.txt"),
            MakeEntry("a/file.txt"),
            MakeEntry("a/FILE.TXT")
        };

        var collisions = ManifestValidator.FindCaseOnlyCollisions(entries);

        var collision = Assert.Single(collisions);
        Assert.Equal(3, collision.CollidingPaths.Count);
    }

    private static ManifestFileEntry MakeEntry(string path) => new()
    {
        RelativePath = RelativeFilePath.Parse(path),
        SizeBytes = 0,
        LastModifiedUtc = DateTimeOffset.UtcNow
    };
}
