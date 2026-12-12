namespace AegisSync.Domain.Tests;

// Checks plan and action defaults that affect the current artifact contract.
public class SyncPlanTests
{
    [Fact]
    public void NewPlan_DefaultSchemaVersion_IsOne()
    {
        Assert.Equal(SyncPlan.CurrentSchemaVersion, new SyncPlan().SchemaVersion);
    }

    [Fact]
    public void NewPlan_DefaultSyncMode_IsVerifyOnly()
    {
        // VerifyOnly is the safest default — no copies, no destructive operations.
        Assert.Equal(SyncMode.VerifyOnly, new SyncPlan().SyncMode);
    }

    [Fact]
    public void NewPlan_DefaultCompareMode_IsFast()
    {
        Assert.Equal(CompareMode.Fast, new SyncPlan().CompareMode);
    }

    [Fact]
    public void NewPlan_Actions_IsEmpty()
    {
        Assert.Empty(new SyncPlan().Actions);
    }

    [Fact]
    public void SyncAction_RequiresIdPathTypeAndReason()
    {
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("a.txt"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight
        };
        Assert.Equal("act-0001", action.ActionId);
        Assert.Equal("a.txt", action.RelativePath.Value);
        Assert.Equal(SyncActionType.CopyNew, action.Type);
        Assert.Equal(ActionReason.MissingRight, action.Reason);
    }

    [Fact]
    public void SyncAction_OptionalExpectedFields_DefaultToNull()
    {
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("a.txt"),
            Type = SyncActionType.Report,
            Reason = ActionReason.Same
        };
        Assert.Null(action.ExpectedSizeBytes);
        Assert.Null(action.ExpectedLastModifiedUtc);
        Assert.Null(action.ExpectedChecksum);
        Assert.Null(action.ExpectedChecksumAlgorithm);
        Assert.Null(action.Message);
    }

    [Fact]
    public void SyncActionType_HasNoDeleteValue()
    {
        // BR-DELETE-001: deletion is never the default; it must not exist as a
        // first-class action type in the standard plan vocabulary.
        var names = Enum.GetNames<SyncActionType>();
        Assert.DoesNotContain("Delete", names);
    }

    [Fact]
    public void ActionReason_ContainsAllDiffOutcomes()
    {
        var names = Enum.GetNames<ActionReason>();
        Assert.Contains("Same", names);
        Assert.Contains("MissingRight", names);
        Assert.Contains("MissingLeft", names);
        Assert.Contains("NewerLeft", names);
        Assert.Contains("NewerRight", names);
        Assert.Contains("SyncConflict", names);
        Assert.Contains("SizeDiffers", names);
        Assert.Contains("HashDiffers", names);
        Assert.Contains("Unstable", names);
        Assert.Contains("NameConflict", names);
    }
}
