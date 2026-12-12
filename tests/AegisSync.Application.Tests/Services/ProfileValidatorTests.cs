namespace AegisSync.Application.Tests;

// Checks invalid definitions and required managed endpoint bindings.
public class ProfileValidatorTests
{
    private static SyncProfile Build(params FolderPair[] pairs) => new()
    {
        Id = "p1",
        Name = "Test",
        FolderPairs = pairs
    };

    [Fact]
    public void Validate_AlternateEndpointAssignment_IsRejected()
    {
        var profile = Build(new FolderPair
        {
            Id = "swapped",
            LeftPath = @"C:\Left",
            RightPath = @"D:\Right",
            LeftEndpointId = ManagedEndpointRoles.DestinationId,
            RightEndpointId = ManagedEndpointRoles.SourceId
        });

        Assert.Contains(ProfileValidator.Validate(profile),
            result => result is { Code: "PROFILE_PAIR_ENDPOINTS_UNSUPPORTED", Severity: PreflightSeverity.Error });
    }

    [Fact]
    public void Validate_EmptyProfile_Warns()
    {
        var profile = Build();
        var results = ProfileValidator.Validate(profile);
        Assert.Contains(results, r => r.Code == "PROFILE_NO_PAIRS"
            && r.Severity == PreflightSeverity.Warning);
    }

    [Fact]
    public void Validate_NoId_Errors()
    {
        var profile = new SyncProfile { Id = "", Name = "x" };
        var results = ProfileValidator.Validate(profile);
        Assert.Contains(results, r => r.Code == "PROFILE_NO_ID"
            && r.Severity == PreflightSeverity.Error);
    }

    [Fact]
    public void Validate_DuplicatePairIds_Errors()
    {
        var profile = Build(
            new FolderPair { Id = "dup", LeftPath = @"C:\L1", RightPath = @"C:\R1" },
            new FolderPair { Id = "dup", LeftPath = @"C:\L2", RightPath = @"C:\R2" });
        var results = ProfileValidator.Validate(profile);
        Assert.Contains(results, r => r.Code == "PROFILE_DUPLICATE_PAIR_ID"
            && r.Severity == PreflightSeverity.Error);
    }

    [Fact]
    public void Validate_LeftInsideRight_Errors()
    {
        var profile = Build(new FolderPair
        {
            Id = "p",
            LeftPath = @"C:\outer\inner",
            RightPath = @"C:\outer"
        });
        var results = ProfileValidator.Validate(profile);
        Assert.Contains(results, r => r.Code == "PROFILE_PAIR_LEFT_INSIDE_RIGHT"
            && r.Severity == PreflightSeverity.Error);
    }

    [Fact]
    public void Validate_RightInsideLeft_Errors()
    {
        var profile = Build(new FolderPair
        {
            Id = "p",
            LeftPath = @"C:\outer",
            RightPath = @"C:\outer\inner"
        });
        var results = ProfileValidator.Validate(profile);
        Assert.Contains(results, r => r.Code == "PROFILE_PAIR_RIGHT_INSIDE_LEFT"
            && r.Severity == PreflightSeverity.Error);
    }

    [Fact]
    public void Validate_IdenticalLeftRight_Errors()
    {
        var profile = Build(new FolderPair
        {
            Id = "p",
            LeftPath = @"C:\same",
            RightPath = @"C:\same"
        });
        var results = ProfileValidator.Validate(profile);
        Assert.Contains(results, r => r.Code == "PROFILE_PAIR_SAME_PATHS"
            && r.Severity == PreflightSeverity.Error);
    }

    [Fact]
    public void Validate_SiblingPaths_NoNestingError()
    {
        var profile = Build(new FolderPair
        {
            Id = "p",
            LeftPath = @"C:\outer\a",
            RightPath = @"C:\outer\b"
        });
        var results = ProfileValidator.Validate(profile);
        Assert.DoesNotContain(results, r => r.Code.StartsWith("PROFILE_PAIR_") && r.Severity == PreflightSeverity.Error);
    }

    [Fact]
    public void Validate_PathSimilarPrefixButDifferentFolder_NoNestingError()
    {
        // C:\outer-extra is not nested inside C:\outer just because it shares a prefix.
        var profile = Build(new FolderPair
        {
            Id = "p",
            LeftPath = @"C:\outer-extra",
            RightPath = @"C:\outer"
        });
        var results = ProfileValidator.Validate(profile);
        Assert.DoesNotContain(results, r =>
            r.Code is "PROFILE_PAIR_LEFT_INSIDE_RIGHT" or "PROFILE_PAIR_RIGHT_INSIDE_LEFT");
    }
}
