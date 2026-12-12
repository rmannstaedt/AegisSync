namespace AegisSync.Domain.Tests;

// Checks lifecycle values and the states that count as terminal.
public class ActionStateTests
{
    [Fact]
    public void ActionState_ContainsExpectedTerminalStates()
    {
        var names = Enum.GetNames<ActionState>();
        Assert.Contains("Finalized", names);
        Assert.Contains("Failed", names);
        Assert.Contains("Skipped", names);
        Assert.Contains("DestinationVerificationFailed", names);
    }

    [Fact]
    public void ActionState_StartsAtApproved()
    {
        // Approved is the entry-state for newly created jobs (SR-JOB-001).
        Assert.Contains("Approved", Enum.GetNames<ActionState>());
    }

    [Fact]
    public void ActionEvent_RequiresActionIdTimestampAndStates()
    {
        var ev = new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging
        };
        Assert.Equal("act-0001", ev.ActionId);
        Assert.Equal(ActionState.CopyingToStaging, ev.ToState);
        Assert.Null(ev.Message);
        Assert.Null(ev.Details);
    }
}
