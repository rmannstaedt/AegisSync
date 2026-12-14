namespace AegisSync.Domain.Tests;

// Checks the synchronization and verification defaults used by new folder pairs.
public class FolderPairDefaultsTests
{
    [Fact]
    public void NewFolderPair_IsEnabledByDefault()
    {
        Assert.True(new FolderPair().IsEnabled);
    }

    [Fact]
    public void NewFolderPair_DefaultSyncMode_IsVerifyOnly()
    {
        // Safe default before a direction is explicitly chosen.
        Assert.Equal(SyncMode.VerifyOnly, new FolderPair().SyncMode);
    }

    [Fact]
    public void UnconfiguredFolderPair_DefaultDeletePolicy_IsIgnore()
    {
        // BR-DELETE-001: deletion is never the default.
        var pair = new FolderPair();
        Assert.Equal(DeletePolicy.Ignore, pair.DeletePolicy);
        Assert.NotEqual(DeletePolicy.Delete, pair.DeletePolicy);
        Assert.NotEqual(DeletePolicy.Quarantine, pair.DeletePolicy);
    }

    [Fact]
    public void NewFolderPair_DefaultVerificationMode_IsModifiedAndNewFilesOnly()
    {
        // SR-VERIFY-002: default verification must cover modified/new files.
        Assert.Equal(VerificationMode.ModifiedAndNewFilesOnly, new FolderPair().VerificationMode);
    }

    [Fact]
    public void NewFolderPair_DefaultVerificationMode_IsNotNone()
    {
        // SR-VERIFY-005: no-verification mode must not be the default.
        Assert.NotEqual(VerificationMode.None, new FolderPair().VerificationMode);
    }

    [Fact]
    public void NewFolderPair_DefaultCompareMode_IsFast()
    {
        Assert.Equal(CompareMode.Fast, new FolderPair().CompareMode);
    }

    [Fact]
    public void NewFolderPair_DefaultConflictPolicy_IsLeaveUnresolved()
    {
        // BR-TWOWAY-003: conflicts are not silently resolved.
        Assert.Equal(ConflictPolicy.LeaveUnresolved, new FolderPair().ConflictPolicy);
    }

    [Fact]
    public void NewFolderPair_EndpointIds_AreNullByDefault()
    {
        // null endpoint ID means local machine.
        var pair = new FolderPair();
        Assert.Null(pair.LeftEndpointId);
        Assert.Null(pair.RightEndpointId);
    }
}
