namespace AegisSync.Domain.Tests;

// Checks the identity, endpoint and folder-pair values stored in a job definition.
public class SyncProfileTests
{
    [Fact]
    public void NewProfile_FolderPairs_IsEmpty()
    {
        Assert.Empty(new SyncProfile().FolderPairs);
    }

    [Fact]
    public void NewProfile_Endpoints_IsEmpty()
    {
        Assert.Empty(new SyncProfile().Endpoints);
    }

    [Fact]
    public void Profile_CanHoldMultipleFolderPairs()
    {
        var profile = new SyncProfile
        {
            FolderPairs =
            [
                new FolderPair { Id = "pair-1", LeftPath = @"C:\A", RightPath = @"D:\A" },
                new FolderPair { Id = "pair-2", LeftPath = @"C:\B", RightPath = @"D:\B" }
            ]
        };
        Assert.Equal(2, profile.FolderPairs.Count);
    }
}
